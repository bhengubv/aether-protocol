// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Voice.Models;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A call is over for both people the moment either of them leaves it, as a conversation is.
/// </summary>
/// <remarks>
/// PixieDust and AngelDust, 2026-12-10: one phone hung up and the other stayed in the call, or kept ringing for a caller
/// who had already stopped. A goodbye can be lost; a phone can go without saying one. Either way the phone still in the
/// call has to know the other person has gone.
/// </remarks>
public sealed class CallEndsForBothTests
{
    [Fact]
    public async Task Hanging_up_on_one_phone_ends_the_call_on_the_other()
    {
        var p = new Pair();
        await p.ConnectAsync();

        await p.A.Calls.HangUpAsync();
        await Pair.Settle();

        Assert.Null(p.A.Calls.Current);
        Assert.Null(p.B.Calls.Current);
    }

    /// <summary>
    /// The goodbye does not wait for the microphone to wind down. Stopping it took 0.58 s on PixieDust, and the goodbye
    /// waited behind all of it (2026-12-12).
    /// </summary>
    [Fact]
    public async Task The_goodbye_leaves_before_the_microphone_has_finished_stopping()
    {
        var microphone = new SlowToStopAudio();
        var p = new Pair(microphoneOfA: microphone);
        await p.ConnectAsync();

        var hangingUp = p.A.Calls.HangUpAsync();
        await WaitUntil(() => p.B.Calls.Current is null, TimeSpan.FromSeconds(5));

        Assert.Null(p.B.Calls.Current);
        Assert.False(hangingUp.IsCompleted, "the other phone heard the goodbye only once the microphone here had stopped");

        microphone.Stopped.SetResult();
        await hangingUp;
        Assert.Null(p.A.Calls.Current);
    }

    /// <summary>
    /// The call is over before its hold on the phone goes. Aether can ask AetherNetService to hold the call just as it ends,
    /// and a hold asked for with no call on lets go; one asked for in the moment between the hold going and the call being
    /// marked over would find a call, and stay with nothing left to end it.
    /// </summary>
    [Fact]
    public async Task A_call_is_over_before_its_hold_on_the_phone_goes()
    {
        var audio = new HoldWatchingAudio();
        var p = new Pair(microphoneOfA: audio);
        audio.CallNow = () => p.A.Calls.Current;
        await p.ConnectAsync();
        Assert.True(audio.Held, "the call was never held");

        await p.A.Calls.HangUpAsync();

        Assert.True(audio.Released, "the hold was never let go");
        Assert.Null(audio.CallWhenReleased);
    }

    [Fact]
    public async Task A_phone_that_has_gone_without_a_goodbye_ends_the_call_on_the_phone_still_there()
    {
        var p = new Pair();
        p.A.Calls.GoneAfter = TimeSpan.FromMilliseconds(300);
        await p.ConnectAsync();

        // B goes out of range: no link with it, and not a sound from it.
        p.A.Radio.Unlink();

        await WaitUntil(() => p.A.Calls.Current is null, TimeSpan.FromSeconds(5));
        Assert.Null(p.A.Calls.Current);
    }

    [Fact]
    public async Task A_phone_that_is_silent_but_still_linked_is_still_here()
    {
        // Muted: a muted phone sends nothing, and has not gone anywhere.
        var p = new Pair();
        p.A.Calls.GoneAfter = TimeSpan.FromMilliseconds(300);
        p.B.Calls.GoneAfter = TimeSpan.FromMilliseconds(300);
        await p.ConnectAsync();

        await Task.Delay(TimeSpan.FromSeconds(2));

        Assert.Equal(CallState.Connected, p.A.Calls.Current?.State);
        Assert.Equal(CallState.Connected, p.B.Calls.Current?.State);
    }

    [Fact]
    public async Task A_call_that_rings_past_its_time_is_over_on_the_phone_it_rang()
    {
        var p = new Pair();
        p.B.Calls.RingHereFor = TimeSpan.FromMilliseconds(300);

        await p.A.Calls.CallAsync(p.B.Tag);
        await Pair.Settle();
        Assert.Equal(CallState.Incoming, p.B.Calls.Current?.State);

        await WaitUntil(() => p.B.Calls.Current is null, TimeSpan.FromSeconds(5));
        Assert.Null(p.B.Calls.Current);
    }

    // ── whoever shows the call buttons hears when a call becomes possible ──────

    [Fact]
    public void When_the_link_comes_up_whoever_shows_calls_hears_that_a_call_can_start()
    {
        var phone = new Phone("AAAAA-11111");
        phone.Radio.Peer = new FakeRadioMesh("BBBBB-22222");
        var told = 0;
        phone.Calls.Changed += () => told++;
        Assert.False(phone.Calls.CanCall);

        phone.Radio.Link();

        Assert.True(phone.Calls.CanCall);
        Assert.True(told > 0, "the link came up and the call buttons were never told a call could start");

        var before = told;
        phone.Radio.Link();   // the same again: nothing about calls changed, so nothing is said
        Assert.Equal(before, told);
    }

    // ── how much of the picture arrives ──────────────────────────────────────

    private static readonly DateTime Now = new(2026, 12, 11, 15, 20, 0, DateTimeKind.Utc);

    [Fact]
    public void Frames_the_link_threw_away_shrink_the_picture()
    {
        var phone = new Phone("AAAAA-11111");
        Assert.Equal((0, false), phone.Calls.WeighVideoDelivery(Now));

        phone.Radio.LinkDrops = 7;

        var (strain, _) = phone.Calls.WeighVideoDelivery(Now.AddSeconds(1));
        Assert.Equal(AetherNet.Mesh.LinkQuality.DropStrain, strain);
        Assert.Equal((0, false), phone.Calls.WeighVideoDelivery(Now.AddSeconds(2)));   // nothing new thrown away
    }

    [Fact]
    public void Frames_thrown_away_before_the_radio_shrink_the_picture_too()
    {
        var phone = new Phone("AAAAA-11111");
        phone.Calls.CountVideo(sent: 13, droppedHere: 2);

        Assert.Equal(AetherNet.Mesh.LinkQuality.DropStrain, phone.Calls.WeighVideoDelivery(Now).Strain);
    }

    /// <summary>
    /// What the other phone says arrived, against what was sent: AngelDust drew 5 of PixieDust's frames in ten seconds
    /// while PixieDust stayed at its top bitrate (2026-12-11).
    /// </summary>
    [Fact]
    public void Far_fewer_frames_arriving_than_were_sent_shrinks_the_picture()
    {
        var phone = new Phone("AAAAA-11111");
        phone.Calls.CountVideo(sent: 15);
        phone.Calls.WeighVideoDelivery(Now);            // the second their count is about

        phone.Calls.TheyGot(2, Now.AddSeconds(1));

        Assert.Equal(AetherNet.Mesh.LinkQuality.DropStrain, phone.Calls.WeighVideoDelivery(Now.AddSeconds(1)).Strain);
    }

    [Fact]
    public void A_call_whose_frames_arrive_asks_for_nothing()
    {
        var phone = new Phone("AAAAA-11111");
        phone.Calls.CountVideo(sent: 15);
        phone.Calls.WeighVideoDelivery(Now);
        phone.Calls.TheyGot(14, Now.AddSeconds(1));

        Assert.Equal((0, false), phone.Calls.WeighVideoDelivery(Now.AddSeconds(1)));
    }

    [Fact]
    public void An_old_report_says_nothing_about_the_call_now()
    {
        var phone = new Phone("AAAAA-11111");
        phone.Calls.CountVideo(sent: 15);
        phone.Calls.WeighVideoDelivery(Now);
        phone.Calls.TheyGot(0, Now);

        Assert.Equal((0, false), phone.Calls.WeighVideoDelivery(Now + CallService.ReportFor + TimeSpan.FromSeconds(1)));
    }

    /// <summary>With the camera on, frames lost mean a keyframe now: the far side can draw nothing until it has one.</summary>
    [Fact]
    public async Task With_the_camera_on_frames_lost_ask_for_a_keyframe_at_once()
    {
        var p = new Pair();
        await p.ConnectAsync();
        Assert.True(await p.A.Calls.SetVideoAsync(true));

        p.A.Radio.LinkDrops = 7;

        Assert.Equal((AetherNet.Mesh.LinkQuality.DropStrain, true), p.A.Calls.WeighVideoDelivery(DateTime.UtcNow));
    }

    /// <summary>The phone whose picture is arriving tells the other how much of it, once a second, inside the session.</summary>
    [Fact]
    public async Task The_phone_receiving_a_picture_tells_the_other_how_much_arrived()
    {
        var p = new Pair();
        await p.ConnectAsync();
        p.A.Calls.CountVideo(sent: 15);
        p.A.Calls.WeighVideoDelivery(DateTime.UtcNow);

        p.B.Calls.CountVideo(sent: 0, arrived: 3);
        p.B.Calls.WeighVideoDelivery(DateTime.UtcNow);
        await Pair.Settle();

        // A heard B's count, and finds three of fifteen far too few.
        Assert.Equal(AetherNet.Mesh.LinkQuality.DropStrain, p.A.Calls.WeighVideoDelivery(DateTime.UtcNow).Strain);
    }

    // ── each phone keeps the whole call ──────────────────────────────────────

    [Fact]
    public async Task Each_phone_writes_the_whole_call_with_who_ended_it_and_why()
    {
        var p = new Pair();
        await p.ConnectAsync();
        await p.A.Calls.HangUpAsync();
        await Pair.Settle();

        var mine = Assert.Single(p.A.Store.GetCalls());
        Assert.True(mine.Outgoing);
        Assert.True(mine.Connected);
        Assert.Equal(AetherNetNodeService.Host.Data.CallRecord.ByMe, mine.EndedBy);
        Assert.Equal("you hung up", mine.Why);

        var theirs = Assert.Single(p.B.Store.GetCalls());
        Assert.False(theirs.Outgoing);
        Assert.True(theirs.Connected);
        Assert.Equal(AetherNetNodeService.Host.Data.CallRecord.ByThem, theirs.EndedBy);
        Assert.Equal("they hung up", theirs.Why);
    }

    [Fact]
    public async Task A_call_nobody_answered_is_written_in_each_phones_own_words()
    {
        var p = new Pair();
        p.B.Calls.RingHereFor = TimeSpan.FromMilliseconds(300);
        await p.A.Calls.CallAsync(p.B.Tag);
        await WaitUntil(() => p.B.Calls.Current is null, TimeSpan.FromSeconds(5));

        // The phone that rang: its person did not pick up. "Nobody answered" said that about nobody in particular.
        var rang = Assert.Single(p.B.Store.GetCalls());
        Assert.True(rang.Missed);
        Assert.Equal(AetherNetNodeService.Host.Data.CallRecord.ByNobody, rang.EndedBy);
        Assert.Equal("you didn't answer", rang.Why);
    }

    [Fact]
    public async Task A_declined_call_is_declined_on_both_phones_and_missed_on_neither()
    {
        var p = new Pair();
        await p.A.Calls.CallAsync(p.B.Tag);
        await WaitUntil(() => p.B.Calls.Current is { State: CallState.Incoming }, TimeSpan.FromSeconds(5));
        await p.B.Calls.DeclineAsync();
        await WaitUntil(() => p.A.Calls.Current is null && p.A.Store.GetCalls().Count == 1, TimeSpan.FromSeconds(5));

        var declined = Assert.Single(p.B.Store.GetCalls());
        Assert.True(declined.Declined);
        Assert.False(declined.Missed, "a call this phone turned down was seen; it is not missed");
        Assert.Equal(0, p.B.Store.CountMissed());

        var turnedDown = Assert.Single(p.A.Store.GetCalls());
        Assert.True(turnedDown.Declined);
        Assert.Equal("they declined", turnedDown.Why);
    }

    [Fact]
    public async Task A_phone_that_left_is_written_as_having_left()
    {
        var p = new Pair();
        p.A.Calls.GoneAfter = TimeSpan.FromMilliseconds(300);
        await p.ConnectAsync();
        p.A.Radio.Unlink();
        await WaitUntil(() => p.A.Calls.Current is null, TimeSpan.FromSeconds(5));

        var call = Assert.Single(p.A.Store.GetCalls());
        Assert.Equal(AetherNetNodeService.Host.Data.CallRecord.ByThem, call.EndedBy);
        Assert.StartsWith("they left without hanging up", call.Why);
    }

    private static async Task WaitUntil(Func<bool> done, TimeSpan within)
    {
        var until = DateTime.UtcNow + within;
        while (!done() && DateTime.UtcNow < until) await Task.Delay(50);
    }

    /// <summary>One phone.</summary>
    private sealed class Phone
    {
        public FakeIdentity Me { get; }
        public FakeSignalProtocol Signal { get; } = new();
        public FakeVideoIo Video { get; } = new();
        public FakeRadioMesh Radio { get; }
        public AetherNetNodeService.Host.Data.AetherStore Store { get; } = AetherNetNodeService.Host.Data.AetherStore.InMemory();
        public CallService Calls { get; }

        public Phone(string tag, IAudioIo? audio = null)
        {
            Me = new FakeIdentity(tag);
            Radio = new FakeRadioMesh(tag) { LinkBandwidthBps = 250_000_000 };
            Radio.Radios = [new RadioInfo("Wi-Fi Direct", true)];
            Calls = new CallService(Me, Signal, audio ?? new SilentAudio(), Video, store: Store, radio: Radio);
        }

        public string Tag => Me.AetherTag;
    }

    /// <summary>Two phones linked to each other, each knowing who is at the other end of its link.</summary>
    private sealed class Pair
    {
        public Phone A { get; }
        public Phone B { get; } = new("BBBBB-22222");

        public Pair(IAudioIo? microphoneOfA = null)
        {
            A = new Phone("AAAAA-11111", microphoneOfA);
            A.Radio.Peer = B.Radio;
            B.Radio.Peer = A.Radio;
            A.Radio.Link();
            B.Radio.Link();
            A.Signal.OpenSessionWith(B.Tag);
            B.Signal.OpenSessionWith(A.Tag);
            A.Radio.IdentifyPeer(B.Tag);
            B.Radio.IdentifyPeer(A.Tag);
        }

        /// <summary>A rings B, B answers, and both settle into a connected call.</summary>
        public async Task ConnectAsync()
        {
            await A.Calls.CallAsync(B.Tag);
            await Settle();
            await B.Calls.AnswerAsync();
            await Settle();
        }

        /// <summary>Lets the asynchronous handlers run, as packets are handled on a phone.</summary>
        public static async Task Settle()
        {
            for (var i = 0; i < 15; i++) await Task.Delay(10);
        }
    }

    /// <summary>A microphone and a speaker that are there and say nothing.</summary>
    private sealed class SilentAudio : IAudioIo
    {
        public bool IsPresent => true;
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public bool IsRunning => false;
        public bool SpeakerphoneOn { get; set; }
        public bool CanSwitchSpeaker => true;

        public event Action<short[]>? FrameCaptured;

        public void StartRinging(string callerTag) { }
        public void StopRinging() { }
        public void HoldCall(string? peerTag) { }
        public void ReleaseCall() { }
        public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);
        public Task<bool> StartAsync(int s, int f, CancellationToken ct = default) => Task.FromResult(true);
        public void Play(short[] pcm) { }
        public Task StopAsync() { _ = FrameCaptured; return Task.CompletedTask; }
    }

    /// <summary>A microphone and a speaker that say nothing, and note what the call was as its hold went.</summary>
    private sealed class HoldWatchingAudio : IAudioIo
    {
        public Func<VoiceCallSession?> CallNow { get; set; } = () => null;
        public bool Held { get; private set; }
        public bool Released { get; private set; }
        public VoiceCallSession? CallWhenReleased { get; private set; }

        public bool IsPresent => true;
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public bool IsRunning => false;
        public bool SpeakerphoneOn { get; set; }
        public bool CanSwitchSpeaker => true;

        public event Action<short[]>? FrameCaptured;

        public void StartRinging(string callerTag) { }
        public void StopRinging() { }
        public void HoldCall(string? peerTag) => Held = true;

        public void ReleaseCall()
        {
            Released = true;
            CallWhenReleased = CallNow();
        }

        public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);
        public Task<bool> StartAsync(int s, int f, CancellationToken ct = default) => Task.FromResult(true);
        public void Play(short[] pcm) { }
        public Task StopAsync() { _ = FrameCaptured; return Task.CompletedTask; }
    }

    /// <summary>A microphone that takes as long to stop as the test says, as PixieDust's took 0.58 s.</summary>
    private sealed class SlowToStopAudio : IAudioIo
    {
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsPresent => true;
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public bool IsRunning => !Stopped.Task.IsCompleted;
        public bool SpeakerphoneOn { get; set; }
        public bool CanSwitchSpeaker => true;

        public event Action<short[]>? FrameCaptured;

        public void StartRinging(string callerTag) { }
        public void StopRinging() { }
        public void HoldCall(string? peerTag) { }
        public void ReleaseCall() { }
        public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);
        public Task<bool> StartAsync(int s, int f, CancellationToken ct = default) => Task.FromResult(true);
        public void Play(short[] pcm) { }
        public Task StopAsync() { _ = FrameCaptured; return Stopped.Task; }
    }
}
