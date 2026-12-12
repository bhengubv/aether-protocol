// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A call between two phones that both offer it speaks in forty-millisecond frames: the microphone hands over forty
/// milliseconds at a time and each one leaves as one packet, half the packets of twenty for the same speech.
/// </summary>
/// <remarks>
/// A 20 ms frame of speech, about 48 bytes of Opus, went out as some 290 bytes on the air once headers, encryption, TCP,
/// IPv6 and Wi-Fi framing were added, fifty times a second (PixieDust and AngelDust over Wi-Fi Aware, 2026-12-12).
/// </remarks>
public sealed class SpeechFrameLengthTests
{
    [Fact]
    public async Task Two_phones_that_both_offer_it_open_their_microphones_on_forty_millisecond_frames()
    {
        var p = new Pair();

        await p.A.Calls.CallAsync(p.B.Tag);
        await Pair.Settle();
        await p.B.Calls.AnswerAsync();
        await Pair.Settle();

        Assert.Equal(40, p.A.Calls.Current?.FrameDurationMs);
        Assert.Equal(40, p.B.Calls.Current?.FrameDurationMs);
        Assert.Equal(40, p.A.Audio.FrameMs);
        Assert.Equal(40, p.B.Audio.FrameMs);
    }

    // ── two phones ───────────────────────────────────────────────────────────

    private sealed class Phone
    {
        public FakeIdentity Me { get; }
        public FakeSignalProtocol Signal { get; } = new();
        public FakeRadioMesh Radio { get; }
        public RecordingAudio Audio { get; } = new();
        public CallService Calls { get; }

        public Phone(string tag)
        {
            Me = new FakeIdentity(tag);
            Radio = new FakeRadioMesh(tag) { LinkBandwidthBps = 250_000_000 };
            Radio.Radios = [new RadioInfo("Wi-Fi Direct", true)];
            Calls = new CallService(Me, Signal, Audio, new FakeVideoIo(), radio: Radio);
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

    /// <summary>A microphone and speaker that say nothing, and remember the frame the call opened them on.</summary>
    private sealed class RecordingAudio : IAudioIo
    {
        public int FrameMs { get; private set; }

        public bool IsPresent => true;
        public bool IsAvailable => true;
        public string? UnavailableReason => null;
        public bool IsRunning { get; private set; }
        public bool SpeakerphoneOn { get; set; }
        public bool CanSwitchSpeaker => true;

        public event Action<short[]>? FrameCaptured;

        public void StartRinging(string callerTag) { }
        public void StopRinging() { }
        public void HoldCall(string? peerTag) { }
        public void ReleaseCall() { }
        public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);

        public Task<bool> StartAsync(int sampleRateHz, int frameDurationMs, CancellationToken ct = default)
        {
            FrameMs = frameDurationMs;
            IsRunning = true;
            return Task.FromResult(true);
        }

        public void Play(short[] pcm) { }
        public Task StopAsync() { _ = FrameCaptured; IsRunning = false; return Task.CompletedTask; }
    }
}
