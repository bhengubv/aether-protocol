// SPDX-License-Identifier: MIT

using Aether.Shared.Cache;
using Aether.Shared.Services;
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
/// Aether asks AetherNetService to hold a call, microphone and all, while it is on the screen (<see cref="ICallHold"/>):
/// as a call it places starts calling, as a call connects, as a group call is joined, before an answer reaches the
/// service, and again each time Aether comes back on the screen during a call.
/// </summary>
/// <remarks>
/// PixieDust, 2026-12-12: AetherNetService held the call by itself, Android refused that hold the microphone, and the other
/// phone heard nothing for the 17 seconds Aether was on the home screen. A call on 10 December was silent for 19 minutes.
/// </remarks>
public sealed class CallHoldTests : IDisposable
{
    private readonly Bunit.TestContext _ctx = new();
    private readonly List<string> _journal = [];
    private readonly FakeLine _line;
    private readonly FakeHold _hold;

    public CallHoldTests()
    {
        _line = new FakeLine(_journal);
        _hold = new FakeHold(_journal);
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<IServiceCall>(_line);
        _ctx.Services.AddSingleton<ICallHold>(_hold);
        _ctx.Services.AddSingleton<ServiceMenu>();
        _ctx.Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        _ctx.Services.AddFluxor(options => options.ScanAssemblies(typeof(CallsState).Assembly));
        _ctx.Services.GetRequiredService<IStore>().InitializeAsync().GetAwaiter().GetResult();
        _ctx.RenderComponent<ServicePushes>();
    }

    public void Dispose() => _ctx.Dispose();

    private IDispatcher Dispatcher => _ctx.Services.GetRequiredService<IDispatcher>();

    [Fact]
    public void Answering_holds_the_call_before_the_answer_reaches_the_service()
    {
        _line.Push(NodeOp.EventCall, Ringing);
        Assert.Equal(0, _hold.Asked);

        Dispatcher.Dispatch(new AnswerCallAction());

        WaitFor(() => Journal().Contains(nameof(NodeOp.CallAnswer)));
        var said = Journal();
        Assert.Equal(1, _hold.Asked);
        Assert.True(said.IndexOf(FakeHold.Said) < said.IndexOf(nameof(NodeOp.CallAnswer)),
            $"the answer reached the service before the call was held: {string.Join(", ", said)}");
    }

    [Fact]
    public void A_ringing_call_is_not_held_until_it_is_answered()
    {
        _line.Push(NodeOp.EventCall, Ringing);
        _hold.ComeBack();

        Assert.Equal(0, _hold.Asked);
    }

    [Fact]
    public void A_call_this_phone_places_is_held_once_the_service_says_it_is_calling()
    {
        _line.Held = Calling;

        Dispatcher.Dispatch(new PlaceCallAction(Them));

        WaitFor(() => _hold.Asked == 1);
        var said = Journal();
        Assert.True(said.IndexOf(nameof(NodeOp.CallCall)) < said.IndexOf(FakeHold.Said),
            $"the call was held before the service was asked to place it: {string.Join(", ", said)}");
    }

    [Fact]
    public void A_connected_call_is_held_once_however_often_it_is_told()
    {
        _line.Push(NodeOp.EventCall, Connected(muted: false));
        _line.Push(NodeOp.EventCall, Connected(muted: true));
        _line.Push(NodeOp.EventCall, Connected(muted: false));

        Assert.Equal(1, _hold.Asked);
    }

    [Fact]
    public void Back_on_the_screen_during_a_call_the_call_is_held_again()
    {
        _line.Push(NodeOp.EventCall, Connected(muted: false));
        Assert.Equal(1, _hold.Asked);

        _hold.ComeBack();

        Assert.Equal(2, _hold.Asked);
    }

    [Fact]
    public void Back_on_the_screen_with_no_call_nothing_is_held()
    {
        _hold.ComeBack();
        Assert.Equal(0, _hold.Asked);

        // And once a call is over.
        _line.Push(NodeOp.EventCall, Connected(muted: false));
        _line.Push(NodeOp.EventCall, NoCall);
        _hold.ComeBack();

        Assert.Equal(1, _hold.Asked);
    }

    [Fact]
    public void A_hold_the_phone_refused_is_asked_for_again_at_the_next_word_about_the_call()
    {
        _hold.Takes = false;
        _line.Push(NodeOp.EventCall, Connected(muted: false));
        Assert.Equal(1, _hold.Asked);

        _hold.Takes = true;
        _line.Push(NodeOp.EventCall, Connected(muted: true));
        Assert.Equal(2, _hold.Asked);

        _line.Push(NodeOp.EventCall, Connected(muted: false));
        Assert.Equal(2, _hold.Asked);
    }

    [Fact]
    public void A_group_call_joined_is_held_once_and_again_back_on_the_screen()
    {
        _line.Push(NodeOp.EventGroupCall, Group(joined: true, "AAAAA-11111"));
        _line.Push(NodeOp.EventGroupCall, Group(joined: true, "AAAAA-11111", "BBBBB-22222"));
        Assert.Equal(1, _hold.Asked);

        _hold.ComeBack();
        Assert.Equal(2, _hold.Asked);

        // Left: nothing to hold.
        _line.Push(NodeOp.EventGroupCall, Group(joined: false));
        _hold.ComeBack();
        Assert.Equal(2, _hold.Asked);
    }

    [Fact]
    public void A_group_call_ringing_is_not_held_until_it_is_joined()
    {
        _line.Push(NodeOp.EventGroupCall, """{"isRinging":true,"groupId":"g1"}"""u8.ToArray());
        _hold.ComeBack();

        Assert.Equal(0, _hold.Asked);
    }

    private const string Them = "ASQWA-N74C7";

    private static readonly byte[] Ringing = Said(
        """{"peerTag":"ASQWA-N74C7","current":{"id":"11111111-1111-1111-1111-111111111111","callerUhid":"ASQWA-N74C7","calleeUhid":"JRQZ1-J0XF0","state":2,"codec":"opus","sampleRateHz":16000,"frameDurationMs":40,"createdAt":"2026-12-12T13:31:16Z"}}""");

    private static readonly byte[] Calling = Said(
        """{"peerTag":"ASQWA-N74C7","current":{"id":"22222222-2222-2222-2222-222222222222","callerUhid":"JRQZ1-J0XF0","calleeUhid":"ASQWA-N74C7","state":1,"frameDurationMs":40,"createdAt":"2026-12-12T13:31:16Z"}}""");

    private static readonly byte[] NoCall = Said("""{"canCall":true}""");

    private static byte[] Connected(bool muted) => Said(
        $$$"""{"peerTag":"ASQWA-N74C7","isMuted":{{{(muted ? "true" : "false")}}},"current":{"id":"33333333-3333-3333-3333-333333333333","callerUhid":"ASQWA-N74C7","calleeUhid":"JRQZ1-J0XF0","state":3,"codec":"opus","sampleRateHz":16000,"frameDurationMs":40,"createdAt":"2026-12-12T13:31:16Z","connectedAt":"2026-12-12T13:31:20Z"}}""");

    private static byte[] Group(bool joined, params string[] people) => Said(
        $$"""{"joined":{{(joined ? "true" : "false")}},"groupId":{{(joined ? "\"g1\"" : "null")}},"participants":[{{string.Join(",", people.Select(p => $"\"{p}\""))}}]}""");

    private static byte[] Said(string json) => System.Text.Encoding.UTF8.GetBytes(json);

    private List<string> Journal()
    {
        lock (_journal) return [.. _journal];
    }

    private static void WaitFor(Func<bool> done)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!done() && DateTime.UtcNow < until) Thread.Sleep(20);
        Assert.True(done(), "not within 5 seconds");
    }

    /// <summary>The phone's hold, as a test holds it: each ask written down, taken or refused as the test says.</summary>
    private sealed class FakeHold(List<string> journal) : ICallHold
    {
        public const string Said = "hold";

        private int _asked;

        public bool Takes { get; set; } = true;

        public int Asked => Volatile.Read(ref _asked);

        public event Action? Back;

        public void ComeBack() => Back?.Invoke();

        public bool Hold()
        {
            lock (journal) journal.Add(Said);
            Interlocked.Increment(ref _asked);
            return Takes;
        }
    }

    /// <summary>AetherNetService's line, as a test holds it: what was asked, in order, and its pushes on demand.</summary>
    private sealed class FakeLine(List<string> journal) : IServiceCall
    {
        /// <summary>What the service answers when asked for the call.</summary>
        public byte[] Held { get; set; } = "{}"u8.ToArray();

        public bool IsConnected => true;

        public event Action? Connected;

        public event Action<int, byte[]>? Told;

        public void Push(NodeOp op, byte[] body) => Told?.Invoke((int)op, body);

        public Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default)
        {
            lock (journal) journal.Add(((NodeOp)code).ToString());
            return Task.FromResult(
                code == (int)NodeOp.GetCall ? Held
                : code == (int)NodeOp.StoreGetCalls ? "[]"u8.ToArray()
                : code == (int)NodeOp.StoreCountMissed ? "0"u8.ToArray()
                : []);
        }

        public byte[] Call(int code, byte[]? args = null) => CallAsync(code, args).GetAwaiter().GetResult();

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            _ = Connected;
            return Task.CompletedTask;
        }
    }
}
