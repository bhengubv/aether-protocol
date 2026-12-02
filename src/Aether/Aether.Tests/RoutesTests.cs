// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Text.Json;
using Aether.Shared;
using Aether.Shared.Cache;
using Aether.Shared.Data;
using Aether.Shared.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Aether.Tests;

/// <summary>
/// The app's root, before anything is drawn. Everything below asks AetherNetService what to show, so while it does not
/// answer the root says so — in a person's words, with the way to try again.
/// </summary>
public sealed class RoutesTests : IDisposable
{
    private readonly Bunit.TestContext _ctx = new();

    public RoutesTests() => _ctx.JSInterop.Mode = JSRuntimeMode.Loose;

    public void Dispose() => _ctx.Dispose();

    /// <summary>
    /// Shown as it came, the exception put a release build's resource key on the screen — "Exception_WasThrown,
    /// Java.Lang.Exception" — when the P30 stopped AetherNetService for memory as Aether reached it (2026-10-24).
    /// </summary>
    [Fact]
    public void When_AetherNetService_does_not_answer_the_person_is_told_in_plain_words()
    {
        var line = new SilentLine("Exception_WasThrown, Java.Lang.Exception");
        var menu = new ServiceMenu(line);
        _ctx.Services.AddSingleton<IServiceCall>(line);
        _ctx.Services.AddSingleton(menu);
        _ctx.Services.AddSingleton(new WarmUpService(menu));
        _ctx.Services.AddSingleton(new AetherStore(menu));

        var cut = _ctx.RenderComponent<Routes>();

        cut.WaitForAssertion(() => Assert.Equal(Routes.Unreached, cut.Find("p").TextContent));
        Assert.DoesNotContain("Exception_WasThrown", cut.Markup);
        Assert.Equal("Try again", cut.Find("button").TextContent);
    }

    /// <summary>
    /// The app reaches AetherNetService as it starts, and the line says it is answering once — on a phone, before this
    /// screen is there to hear it. Aether opened twice on PixieDust (2026-12-02) and never asked for everything.
    /// </summary>
    [Fact]
    public void Reached_before_the_screen_listened_AetherNetService_is_still_asked_for_everything()
    {
        var line = new AnsweringLine(connected: true);
        var settings = Use(line);

        var cut = _ctx.RenderComponent<Routes>();

        cut.WaitForAssertion(() => Assert.Equal("Everything", Assert.Single(settings.Asked)));
        Assert.Equal("yes", line.Settings[SetupKeys.AskedForEverything]);
    }

    [Fact]
    public void Reached_by_the_screen_itself_AetherNetService_is_asked_for_everything_once()
    {
        var line = new AnsweringLine(connected: false);
        var settings = Use(line);

        var cut = _ctx.RenderComponent<Routes>();

        cut.WaitForAssertion(() => Assert.Equal("yes", line.Setting(SetupKeys.AskedForEverything)));
        Assert.Equal("Everything", Assert.Single(settings.Asked));
    }

    [Fact]
    public void Asked_once_already_it_is_not_asked_again()
    {
        var line = new AnsweringLine(connected: true);
        line.Settings[SetupKeys.AskedForEverything] = "yes";
        var settings = Use(line);

        var cut = _ctx.RenderComponent<Routes>();

        cut.WaitForAssertion(() => Assert.Contains(SetupKeys.AskedForEverything, line.Read));
        Assert.Empty(settings.Asked);
    }

    /// <summary>One from before 1.6 has no screen to ask with: nothing is marked, so the next time it is asked again.</summary>
    [Fact]
    public void An_AetherNetService_that_could_not_ask_is_not_marked_as_asked()
    {
        var line = new AnsweringLine(connected: true);
        var settings = Use(line);
        settings.Asks = false;

        var cut = _ctx.RenderComponent<Routes>();

        cut.WaitForAssertion(() => Assert.Equal("Everything", Assert.Single(settings.Asked)));
        Assert.Null(line.Setting(SetupKeys.AskedForEverything));
    }

    private AskingSettings Use(AnsweringLine line)
    {
        var menu = new ServiceMenu(line);
        _ctx.Services.AddSingleton<IServiceCall>(line);
        _ctx.Services.AddSingleton(menu);
        _ctx.Services.AddSingleton(new WarmUpService(menu));
        _ctx.Services.AddSingleton(new AetherStore(menu));
        var settings = new AskingSettings();
        _ctx.Services.AddSingleton<global::AetherNetNodeService.Client.IAetherNetServiceSettings>(settings);
        return settings;
    }

    /// <summary>
    /// A line to an AetherNetService that answers: its settings, and a warm-up still running, so the screen stays on that
    /// rather than drawing the app. Made connected, it is the app having reached the service before this screen was made;
    /// made unconnected, it is reached when the screen asks, and says so as a phone's line does.
    /// </summary>
    private sealed class AnsweringLine(bool connected) : IServiceCall
    {
        private static readonly byte[] StillWarming =
            JsonSerializer.SerializeToUtf8Bytes(new { found = Array.Empty<object>(), isWarm = false, steps = Array.Empty<object>() }, ServiceMenu.Json);

        public ConcurrentDictionary<string, string> Settings { get; } = new();

        /// <summary>Every setting the app read, in order.</summary>
        public ConcurrentQueue<string> Read { get; } = new();

        public string? Setting(string key) => Settings.TryGetValue(key, out var value) ? value : null;

        public bool IsConnected { get; private set; } = connected;

        public event Action? Connected;

        public event Action<int, byte[]>? Told { add { } remove { } }

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            if (!IsConnected)
            {
                IsConnected = true;
                Connected?.Invoke();
            }

            return Task.CompletedTask;
        }

        public byte[] Call(int code, byte[]? args = null) => Answer((global::AetherNetNodeService.Ipc.NodeOp)code, args);

        public Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Call(code, args));

        private byte[] Answer(global::AetherNetNodeService.Ipc.NodeOp op, byte[]? args)
        {
            switch (op)
            {
                case global::AetherNetNodeService.Ipc.NodeOp.StoreGetSetting:
                {
                    var key = Arg(args, "key");
                    Read.Enqueue(key);
                    return Setting(key) is { } value ? JsonSerializer.SerializeToUtf8Bytes(value, ServiceMenu.Json) : [];
                }

                case global::AetherNetNodeService.Ipc.NodeOp.StoreSetSetting:
                    Settings[Arg(args, "key")] = Arg(args, "value");
                    return [];

                case global::AetherNetNodeService.Ipc.NodeOp.GetWarmUp:
                    return StillWarming;

                default:
                    return [];
            }
        }

        private static string Arg(byte[]? args, string name)
        {
            using var json = JsonDocument.Parse(args ?? throw new ArgumentNullException(nameof(args)));
            return json.RootElement.GetProperty(name).GetString()!;
        }
    }

    /// <summary>AetherNetService's settings as the app reaches them, remembering every ask.</summary>
    private sealed class AskingSettings : global::AetherNetNodeService.Client.IAetherNetServiceSettings
    {
        /// <summary>Whether this AetherNetService has a screen to ask with; one from before 1.6 has not.</summary>
        public bool Asks { get; set; } = true;

        public ConcurrentQueue<string> Asked { get; } = new();

        public string PermissionName => "nearby devices";

        public bool Ask(string what)
        {
            Asked.Enqueue(what);
            return Asks;
        }

        public bool Open() => true;
    }

    /// <summary>A line to AetherNetService that never gets an answer.</summary>
    private sealed class SilentLine(string why) : IServiceCall
    {
        public bool IsConnected => false;

        public event Action? Connected { add { } remove { } }

        public event Action<int, byte[]>? Told { add { } remove { } }

        public Task ConnectAsync(CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException(why));

        public Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default) =>
            Task.FromException<byte[]>(new InvalidOperationException(why));

        public byte[] Call(int code, byte[]? args = null) => throw new InvalidOperationException(why);
    }
}
