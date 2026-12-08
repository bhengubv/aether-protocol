// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Text;
using AetherNet.Identity;
using AetherNetNodeService;
using AetherNetNodeService.Host;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// ServicesCore keeps the services it made in a static, and so does the menu it hands them to: one phone at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace AetherNetService.Tests;

/// <summary>
/// One phone, built the way AetherNetService builds itself on a computer (WindowsNode.AddServices and Start): the
/// node's own list — its identity, its radio mesh, NodeCore — then the services' list on top of the started node
/// (ServicesCore), which is what Aether's pages are answered from.
/// </summary>
/// <remarks>
/// Nothing is stood in for but the radio's transport. The radio mesh is the real <see cref="RadioMesh"/>, built by the
/// node's list as WindowsRadioMesh is, so it is handed the node's own circle directory and radio switches; its one
/// radio, a <see cref="WireRadio"/>, carries bytes to whichever phone it is joined to and keeps every frame it put on
/// the air.
/// </remarks>
internal sealed class Phone : IAsyncDisposable
{
    private readonly ServiceProvider _node;

    private Phone(string dir, ServiceProvider node, AetherNodeService client, IServiceProvider services,
        ConcurrentQueue<string> said)
    {
        Dir = dir;
        Said = said;
        _node = node;
        Node = client;
        Services = services;
    }

    /// <summary>Where this phone keeps everything; starting a phone again from it is a restart.</summary>
    public string Dir { get; }

    /// <summary>Every line the phone's node and services logged, for a failing test to say what happened.</summary>
    public ConcurrentQueue<string> Said { get; }

    /// <summary>The node's own list.</summary>
    public IServiceProvider NodeServices => _node;

    /// <summary>The services' list: what Aether's pages are answered from.</summary>
    public IServiceProvider Services { get; }

    /// <summary>What an app bound to AetherNetService talks to.</summary>
    public AetherNodeService Node { get; }

    /// <summary>The phone's one radio.</summary>
    public WireRadio Air => ((TestRadioMesh)_node.GetRequiredService<IRadioMesh>()).Wire;

    /// <summary>This phone's AetherTag.</summary>
    public string Tag => _node.GetRequiredService<IIdentityService>().AetherTag;

    public AetherNetTag Address => AetherNetTag.Parse(Tag);

    public T Service<T>() where T : notnull => Services.GetRequiredService<T>();

    public static Phone Start(string dir)
    {
        Directory.CreateDirectory(dir);

        var services = new ServiceCollection();
        var said = new ConcurrentQueue<string>();
        services.AddLogging(log => log.SetMinimumLevel(LogLevel.Debug).AddProvider(new Lines(said)));
        // The key in a file vault, as the services keep their secrets on every system but Android, so a phone started
        // again from the same folder is the same phone.
        services.AddSingleton<INodeIdentityStore>(new VaultNodeIdentityStore(new FileSecretVault(Path.Combine(dir, "identity"))));
        services.AddSingleton<IRadioMesh>(sp => new TestRadioMesh(
            sp.GetRequiredService<IIdentityService>(),
            sp.GetRequiredService<ILoggerFactory>(),
            sp.GetRequiredService<CircleDirectory>(),
            sp.GetService<IRadioSwitches>()));
        NodeCore.Add(services, dir, static () => [], internetRadio: null);

        var node = services.BuildServiceProvider();
        var client = NodeCore.Start(node);
        var app = ServicesCore.Start(node, client, dir);
        return new Phone(dir, node, client, app, said);
    }

    /// <summary>Two phones in range of each other.</summary>
    public static void Meet(Phone a, Phone b) => WireRadio.Join(a.Air, b.Air);

    /// <summary>Two phones out of range again.</summary>
    public static void Part(Phone a, Phone b) => WireRadio.Part(a.Air, b.Air);

    public async ValueTask DisposeAsync()
    {
        if (Services is IAsyncDisposable services) await services.DisposeAsync();
        await _node.DisposeAsync();
    }
}

/// <summary>The real radio mesh with one radio, a <see cref="WireRadio"/>, as WindowsRadioMesh has its several.</summary>
internal sealed class TestRadioMesh : RadioMesh
{
    public TestRadioMesh(IIdentityService me, ILoggerFactory logs, CircleDirectory circle, IRadioSwitches? switches)
        : base(me, logs.CreateLogger<TestRadioMesh>(), circle, switches)
    {
        Wire = new WireRadio(me.AetherTag);
        Register(Wire);
    }

    public WireRadio Wire { get; }
}

/// <summary>
/// A radio between two phones. What one puts on the air the other hears, in order and on another thread, as a real
/// radio delivers; and every frame put on the air is kept. Peers are named by tag, as the network both phones are on
/// names them.
/// </summary>
internal sealed class WireRadio : IRadio
{
    private readonly object _gate = new();
    private Task _hearing = Task.CompletedTask;
    private WireRadio? _other;

    public WireRadio(string address) => Address = address;

    public string Address { get; }

    /// <summary>Every frame this radio put on the air, in order.</summary>
    public ConcurrentQueue<byte[]> OnTheAir { get; } = new();

    public string Name => "Wire";
    public bool IsAvailable => true;
    public long MaxBandwidthBps => 50_000_000;
    public bool IsLinked => _other is not null;
    public string? PeerTag => _other?.Address;

    public event Action<string>? PeerLinked;
    public event Action<string, byte[]>? DataReceived;
    public event Action<string>? Status;

    public void Link() { }

    public void Stop() { }

    public Task<bool> SendAsync(byte[] data) => Put(data);

    public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane)
        => _other is { } other && other.Address == peerAddress ? Put(data) : Task.FromResult(false);

    private Task<bool> Put(byte[] data)
    {
        if (_other is not { } other) return Task.FromResult(false);
        OnTheAir.Enqueue(data);
        other.Hear(Address, data);
        return Task.FromResult(true);
    }

    private void Hear(string from, byte[] data)
    {
        lock (_gate)
        {
            _hearing = _hearing.ContinueWith(_ => DataReceived?.Invoke(from, data), TaskScheduler.Default);
        }
    }

    public static void Join(WireRadio a, WireRadio b)
    {
        a._other = b;
        b._other = a;
        a.PeerLinked?.Invoke(b.Address);
        b.PeerLinked?.Invoke(a.Address);
    }

    public static void Part(WireRadio a, WireRadio b)
    {
        a._other = null;
        b._other = null;
        a.Status?.Invoke("out of range");
        b.Status?.Invoke("out of range");
    }
}

/// <summary>What an app bound to the node hears.</summary>
internal sealed class Inbox : IAetherNodeEvents
{
    public ConcurrentQueue<InboundMessage> Messages { get; } = new();

    public bool Has(string text) => Messages.Any(m => Encoding.UTF8.GetString(m.Payload.Span) == text);

    public void OnInbound(InboundMessage message) => Messages.Enqueue(message);

    public void OnLinkChanged(NodeLinkStatus status) { }

    public void OnGrantChanged(GrantState state) { }
}

/// <summary>A folder for each phone in a test, gone when the test is.</summary>
internal sealed class TempRoot : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "aethernetservice-tests", Guid.NewGuid().ToString("N"));

    public string For(string phone) => Path.Combine(Root, phone);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A store still closing; the OS's temp sweep takes it.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class Wait
{
    /// <summary>True as soon as <paramref name="done"/> is; false if it still is not after <paramref name="seconds"/>.</summary>
    public static async Task<bool> UntilAsync(Func<bool> done, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(50);
        return done();
    }
}

/// <summary>A phone's log, kept as lines.</summary>
internal sealed class Lines(ConcurrentQueue<string> said) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Line(said, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    public void Dispose()
    {
    }

    private sealed class Line(ConcurrentQueue<string> said, string who) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Debug;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => said.Enqueue($"{who}: {formatter(state, exception)}{(exception is null ? "" : $" [{exception.GetType().Name}: {exception.Message}]")}");
    }
}
