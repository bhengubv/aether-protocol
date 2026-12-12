// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Voice.Models;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A call holds this phone's Wi-Fi radio on its channels, so a Wi-Fi scan for its own sake waits until the call is over.
/// </summary>
/// <remarks>
/// PixieDust and AngelDust, 2026-12-12: Aether Aware asked for a Wi-Fi scan every 30 seconds on both phones. Each scan
/// took about nine seconds and dropped the Wi-Fi Aware link from 18 of its 32 slots to 4, where it moved about 0.7 KB/s
/// out and nothing in; with the two phones out of step, a video call over Wi-Fi Aware alone was choked for two thirds of
/// its length.
/// </remarks>
public sealed class WifiScanHoldTests
{
    // ── the hold ─────────────────────────────────────────────────────────────

    [Fact]
    public void Nothing_holds_the_radio_until_something_live_asks()
    {
        var hold = new WifiScanHold();

        Assert.False(hold.IsHeld);
        Assert.Null(hold.HeldFor);
    }

    [Fact]
    public void A_hold_keeps_the_radio_until_it_is_let_go_and_letting_go_twice_lets_go_once()
    {
        var hold = new WifiScanHold();
        var call = hold.Hold("a call");
        var group = hold.Hold("a group call");

        call.Dispose();
        call.Dispose();

        Assert.True(hold.IsHeld, "letting one hold go twice let go of another one too");
        Assert.Equal("a group call", hold.HeldFor);

        group.Dispose();
        Assert.False(hold.IsHeld);
    }

    [Fact]
    public void A_holder_told_twice_to_hold_holds_once_and_lets_go_at_the_first_word()
    {
        var hold = new WifiScanHold();
        var holder = new WifiScanHold.Holder(hold, "a call");

        holder.Set(true);
        holder.Set(true);
        Assert.Equal("a call", hold.HeldFor);

        holder.Set(false);
        Assert.False(hold.IsHeld);
        Assert.False(holder.Holding);
    }

    // ── a call holds it ──────────────────────────────────────────────────────

    [Fact]
    public async Task A_call_holds_the_radio_on_both_phones_from_ringing_until_it_ends()
    {
        var p = new Pair();

        await p.A.Calls.CallAsync(p.B.Tag);
        await Pair.Settle();
        Assert.Equal("a call", p.A.Hold.HeldFor);
        Assert.Equal(CallState.Incoming, p.B.Calls.Current?.State);
        Assert.True(p.B.Hold.IsHeld, "a call ringing here leaves the radio free to wander off its channels");

        await p.B.Calls.AnswerAsync();
        await Pair.Settle();
        Assert.True(p.A.Hold.IsHeld);
        Assert.True(p.B.Hold.IsHeld);

        await p.A.Calls.HangUpAsync();
        await Pair.Settle();
        Assert.False(p.A.Hold.IsHeld, "a call that is over still holds the radio here");
        Assert.False(p.B.Hold.IsHeld, "a call that is over still holds the radio on the phone that was hung up on");
    }

    [Fact]
    public async Task A_call_no_radio_could_carry_holds_nothing()
    {
        var p = new Pair();
        p.A.Radio.Unlink();

        await p.A.Calls.CallAsync(p.B.Tag);
        await Pair.Settle();

        Assert.Null(p.A.Calls.Current);
        Assert.False(p.A.Hold.IsHeld);
    }

    [Fact]
    public async Task A_group_call_holds_the_radio_while_this_phone_is_in_it()
    {
        var p = new Pair();
        p.A.Store.SaveGroup(new AetherNetNodeService.Host.Data.GroupRecord("g1", "Family", p.A.Tag, 0));
        p.A.Store.AddGroupMember("g1", p.A.Tag);
        p.A.Store.AddGroupMember("g1", p.B.Tag);
        using var group = new GroupCallService(
            p.A.Me, p.A.Signal, new SilentAudio(), video: null, radio: p.A.Radio, store: p.A.Store, scanHold: p.A.Hold);

        Assert.True(await group.StartAsync("g1"));
        Assert.Equal("a group call", p.A.Hold.HeldFor);

        await group.LeaveAsync();
        Assert.False(p.A.Hold.IsHeld);
    }

    // ── two phones ───────────────────────────────────────────────────────────

    private sealed class Phone
    {
        public FakeIdentity Me { get; }
        public FakeSignalProtocol Signal { get; } = new();
        public FakeRadioMesh Radio { get; }
        public AetherNetNodeService.Host.Data.AetherStore Store { get; } = AetherNetNodeService.Host.Data.AetherStore.InMemory();
        public WifiScanHold Hold { get; } = new();
        public CallService Calls { get; }

        public Phone(string tag)
        {
            Me = new FakeIdentity(tag);
            Radio = new FakeRadioMesh(tag) { LinkBandwidthBps = 250_000_000 };
            Radio.Radios = [new RadioInfo("Wi-Fi Direct", true)];
            Calls = new CallService(Me, Signal, new SilentAudio(), new FakeVideoIo(), store: Store, radio: Radio, scanHold: Hold);
        }

        public string Tag => Me.AetherTag;
    }

    private sealed class Pair
    {
        public Phone A { get; } = new("AAAAA-11111");
        public Phone B { get; } = new("BBBBB-22222");

        public Pair()
        {
            A.Radio.Peer = B.Radio;
            B.Radio.Peer = A.Radio;
            A.Radio.Link();
            B.Radio.Link();
            A.Signal.OpenSessionWith(B.Tag);
            B.Signal.OpenSessionWith(A.Tag);
            A.Radio.IdentifyPeer(B.Tag);
            B.Radio.IdentifyPeer(A.Tag);
        }

        public static async Task Settle()
        {
            for (var i = 0; i < 15; i++) await Task.Delay(10);
        }
    }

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
}
