// SPDX-License-Identifier: MIT

using Aether.Shared.Cache;
using Aether.Shared.Layout;
using Aether.Shared.State;
using Aether.Shared.State.Calls;
using AetherNetNodeService.Ipc;
using Bunit;
using Fluxor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aether.Tests;

/// <summary>
/// The call as the screens hold it: a Fluxor feature state that AetherNetService's own words fill.
/// </summary>
/// <remarks>
/// AngelDust, 2026-12-10: the service rang for an incoming call and Aether's screen never showed it, and Call and Video call
/// stayed greyed out over a link that was up. What the service pushes has to reach what the screens draw, and what a
/// person taps has to reach the service.
/// </remarks>
public sealed class CallsStateTests : IDisposable
{
    private const string Them = "ASQWA-N74C7";

    private readonly Bunit.TestContext _ctx = new();
    private readonly FakeLine _line = new();

    public CallsStateTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<IServiceCall>(_line);
        _ctx.Services.AddSingleton<Aether.Shared.Cache.ServiceMenu>();
        _ctx.Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        _ctx.Services.AddFluxor(options => options.ScanAssemblies(typeof(CallsState).Assembly));
        _ctx.Services.GetRequiredService<IStore>().InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _ctx.Dispose();

    [Fact]
    public void A_ringing_call_the_service_pushes_shows_answer_and_decline()
    {
        _ctx.RenderComponent<ServicePushes>();
        var overlay = _ctx.RenderComponent<CallOverlay>();

        _line.Push(NodeOp.EventCall, Ringing);

        overlay.WaitForAssertion(() =>
        {
            Assert.Single(overlay.FindAll("button.answer"));
            Assert.Single(overlay.FindAll("button.decline"));
        });
        Assert.True(_ctx.Services.GetRequiredService<IState<CallsState>>().Value.Known);
    }

    /// <summary>
    /// A video call says so while it rings, before anyone answers: answering it turns this phone's camera on. AngelDust,
    /// 2026-12-12: a video call rang as "is calling", like any other.
    /// </summary>
    [Fact]
    public void A_ringing_video_call_says_it_is_a_video_call()
    {
        _ctx.RenderComponent<ServicePushes>();
        var overlay = _ctx.RenderComponent<CallOverlay>();

        _line.Push(NodeOp.EventCall, RingingVideo);

        overlay.WaitForAssertion(() => Assert.Equal("is video calling", overlay.Find(".call-state").TextContent.Trim()));
    }

    [Fact]
    public void A_ringing_voice_call_says_only_that_it_is_calling()
    {
        _ctx.RenderComponent<ServicePushes>();
        var overlay = _ctx.RenderComponent<CallOverlay>();

        _line.Push(NodeOp.EventCall, Ringing);

        overlay.WaitForAssertion(() => Assert.Equal("is calling", overlay.Find(".call-state").TextContent.Trim()));
    }

    [Fact]
    public void Answer_is_taken_to_the_service_and_the_call_read_back()
    {
        _ctx.RenderComponent<ServicePushes>();
        var overlay = _ctx.RenderComponent<CallOverlay>();
        _line.Push(NodeOp.EventCall, Ringing);
        overlay.WaitForAssertion(() => Assert.Single(overlay.FindAll("button.answer")));

        overlay.Find("button.answer").Click();

        overlay.WaitForAssertion(() => Assert.Equal([NodeOp.CallAnswer, NodeOp.GetCall], CallOps(_line.AskedSince(NodeOp.CallAnswer))));
    }

    [Fact]
    public void Hang_up_on_a_connected_call_is_taken_to_the_service()
    {
        _ctx.RenderComponent<ServicePushes>();
        var overlay = _ctx.RenderComponent<CallOverlay>();
        _line.Push(NodeOp.EventCall, Connected);
        overlay.WaitForAssertion(() => Assert.Contains(overlay.FindAll("button"), b => b.TextContent.Trim() == "Hang up"));

        // Past the moment after connecting when a tap is taken as the one that answered.
        Thread.Sleep(TimeSpan.FromSeconds(1));
        overlay.FindAll("button").Single(b => b.TextContent.Trim() == "Hang up").Click();

        overlay.WaitForAssertion(() => Assert.Equal([NodeOp.CallHangUp, NodeOp.GetCall], CallOps(_line.AskedSince(NodeOp.CallHangUp))));
    }

    [Fact]
    public void Reaching_the_service_reads_the_call_it_holds()
    {
        _ctx.RenderComponent<ServicePushes>();
        var overlay = _ctx.RenderComponent<CallOverlay>();
        Assert.Empty(overlay.FindAll("button.answer"));

        // The service went away and came back holding a ringing call: reaching it again reads what it holds.
        _line.Held = Ringing;
        _line.Reach();

        overlay.WaitForAssertion(() => Assert.Single(overlay.FindAll("button.answer")));
    }

    [Fact]
    public void A_push_that_says_nothing_new_changes_nothing()
    {
        _ctx.RenderComponent<ServicePushes>();
        var calls = _ctx.Services.GetRequiredService<IState<CallsState>>();
        var changes = 0;
        calls.StateChanged += (_, _) => Interlocked.Increment(ref changes);

        _line.Push(NodeOp.EventCall, Ringing);
        _line.Push(NodeOp.EventCall, Ringing);

        Assert.Equal(1, Volatile.Read(ref changes));
    }

    private static readonly byte[] Ringing = Said(
        """{"peerTag":"ASQWA-N74C7","current":{"id":"11111111-1111-1111-1111-111111111111","callerUhid":"ASQWA-N74C7","calleeUhid":"JRQZ1-J0XF0","state":2,"codec":"opus","sampleRateHz":16000,"frameDurationMs":20,"createdAt":"2026-12-10T13:31:16Z"}}""");

    private static readonly byte[] RingingVideo = Said(
        """{"peerTag":"ASQWA-N74C7","current":{"id":"44444444-4444-4444-4444-444444444444","callerUhid":"ASQWA-N74C7","calleeUhid":"JRQZ1-J0XF0","state":2,"codec":"","sampleRateHz":0,"frameDurationMs":40,"withVideo":true,"createdAt":"2026-12-12T13:31:16Z"}}""");

    private static readonly byte[] Connected = Said(
        """{"peerTag":"ASQWA-N74C7","canSendVideo":true,"current":{"id":"11111111-1111-1111-1111-111111111111","callerUhid":"ASQWA-N74C7","calleeUhid":"JRQZ1-J0XF0","state":3,"codec":"opus","sampleRateHz":16000,"frameDurationMs":20,"createdAt":"2026-12-10T13:31:16Z","connectedAt":"2026-12-10T13:31:20Z"}}""");

    private static byte[] Said(string json) => System.Text.Encoding.UTF8.GetBytes(json);

    // What was asked about the call itself: each change to a call also has the record of calls read again, for the
    // Calls list and the missed badge, and those reads are not the call's.
    private static NodeOp[] CallOps(IEnumerable<NodeOp> asked)
        => asked.Where(op => op is not (NodeOp.StoreGetCalls or NodeOp.StoreCountMissed)).ToArray();

    /// <summary>AetherNetService's line, as a test holds it: what was asked, what it holds, and its pushes on demand.</summary>
    private sealed class FakeLine : IServiceCall
    {
        private readonly object _gate = new();
        private readonly List<NodeOp> _asked = [];

        /// <summary>What the service answers when asked for the call.</summary>
        public byte[] Held { get; set; } = "{}"u8.ToArray();

        public bool IsConnected => true;

        public event Action? Connected;

        public event Action<int, byte[]>? Told;

        public void Push(NodeOp op, byte[] body) => Told?.Invoke((int)op, body);

        public void Reach() => Connected?.Invoke();

        /// <summary>What was asked from the first <paramref name="op"/> on.</summary>
        public NodeOp[] AskedSince(NodeOp op)
        {
            lock (_gate)
            {
                var from = _asked.IndexOf(op);
                return from < 0 ? [] : _asked.Skip(from).ToArray();
            }
        }

        public Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default)
        {
            lock (_gate) _asked.Add((NodeOp)code);
            return Task.FromResult(code == (int)NodeOp.GetCall ? Held : []);
        }

        public byte[] Call(int code, byte[]? args = null) => CallAsync(code, args).GetAwaiter().GetResult();

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
