// SPDX-License-Identifier: MIT
using System.Diagnostics;
using AetherNet.Voice.Models;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// The other person's voice between the radio and the speaker (<see cref="VoicePlayout"/>): the radio's thread hands a
/// frame over and returns, and while the speaker is full only the newest two hundred milliseconds wait.
/// </summary>
/// <remarks>
/// Decoding and writing the speaker on the radio's thread held that thread for as long as the speaker was full. Over
/// Wi-Fi Aware, which delivers in bursts, both phones read from the link at exactly fifty frames a second, the speed of
/// the speaker, and after a stall every frame of the backlog was played seconds late (PixieDust and AngelDust,
/// 2026-12-12).
/// </remarks>
public sealed class VoicePlayoutTests
{
    /// <summary>A frame twenty milliseconds after the one before it, carrying its own sequence number as its sound.</summary>
    private static VoiceFrame Frame(uint sequence) => new()
    {
        CallId = Guid.Empty,
        Sequence = sequence,
        TimestampMs = 1_000 + (sequence * 20L),
        EncodedPayload = [(byte)sequence],
    };

    private static short[] Decode(VoiceFrame frame) => [frame.EncodedPayload[0]];

    private static async Task Until(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!done() && DateTime.UtcNow < until) await Task.Delay(5);
        Assert.True(done(), what);
    }

    /// <summary>A speaker that holds each write until told to let it go, and says when one is waiting.</summary>
    private sealed class HeldSpeaker
    {
        private readonly SemaphoreSlim _go = new(0);

        public List<short> Played { get; } = [];
        public ManualResetEventSlim Writing { get; } = new(false);

        public void Write(short[] samples)
        {
            Writing.Set();
            _go.Wait(TimeSpan.FromSeconds(10));
            lock (Played) Played.Add(samples[0]);
        }

        public void LetGo() => _go.Release(1_000);

        public short[] Heard()
        {
            lock (Played) return [.. Played];
        }
    }

    [Fact]
    public async Task Taking_a_frame_off_the_radio_never_waits_on_the_speaker()
    {
        var speaker = new HeldSpeaker();
        await using var playout = new VoicePlayout(Decode, speaker.Write, targetMs: 1, maxMs: 200);

        var clock = Stopwatch.StartNew();
        for (uint i = 1; i <= 250; i++) playout.Push(Frame(i));   // five seconds of speech, the speaker full throughout
        clock.Stop();

        Assert.True(clock.ElapsedMilliseconds < 1_000, $"the radio's thread waited {clock.ElapsedMilliseconds} ms on the speaker");
        Assert.Equal(250, playout.Taken);
        speaker.LetGo();
    }

    [Fact]
    public async Task While_the_speaker_is_full_only_the_newest_two_hundred_milliseconds_wait()
    {
        var speaker = new HeldSpeaker();
        await using var playout = new VoicePlayout(Decode, speaker.Write, targetMs: 1, maxMs: 200);

        playout.Push(Frame(1));
        Assert.True(speaker.Writing.Wait(TimeSpan.FromSeconds(5)), "the first frame never reached the speaker");

        // Two seconds more arrive while the speaker holds the first: a burst after a stall.
        for (uint i = 2; i <= 100; i++) playout.Push(Frame(i));
        speaker.LetGo();
        await Until(() => speaker.Heard().Length >= 12, "the newest speech was not played");

        var heard = speaker.Heard();
        Assert.Equal(1, heard[0]);
        Assert.Equal(Enumerable.Range(90, 11).Select(i => (short)i), heard.Skip(1));   // 90..100: two hundred milliseconds
        Assert.Equal(100 - 12, playout.LetGo);
    }

    [Fact]
    public async Task Frames_play_in_their_order_and_one_arriving_after_a_newer_one_played_is_let_go()
    {
        var speaker = new HeldSpeaker();
        await using var playout = new VoicePlayout(Decode, speaker.Write, targetMs: 1, maxMs: 200);

        playout.Push(Frame(10));
        Assert.True(speaker.Writing.Wait(TimeSpan.FromSeconds(5)));
        playout.Push(Frame(12));
        playout.Push(Frame(11));   // out of order on the way: put back in order
        speaker.LetGo();
        await Until(() => speaker.Heard().Length >= 3, "three frames were not played");

        playout.Push(Frame(9));    // older than what has played: too late to hear
        await Task.Delay(100);

        Assert.Equal(new short[] { 10, 11, 12 }, speaker.Heard());
        Assert.Equal(1, playout.LetGo);
    }

    [Fact]
    public async Task Stopping_does_not_wait_on_a_speaker_wedged_in_a_write()
    {
        var speaker = new HeldSpeaker();   // never let go
        var playout = new VoicePlayout(Decode, speaker.Write, targetMs: 1, maxMs: 200);
        playout.Push(Frame(1));
        Assert.True(speaker.Writing.Wait(TimeSpan.FromSeconds(5)));

        var clock = Stopwatch.StartNew();
        await playout.DisposeAsync();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"stopping waited {clock.Elapsed.TotalSeconds:0.0} s");
        playout.Push(Frame(2));   // after the call: ignored, not thrown
        speaker.LetGo();
    }

    [Fact]
    public async Task A_frame_that_will_not_decode_is_a_moment_of_silence_not_the_end()
    {
        var speaker = new HeldSpeaker();
        speaker.LetGo();
        await using var playout = new VoicePlayout(
            f => f.Sequence == 2 ? throw new InvalidOperationException("corrupt") : Decode(f), speaker.Write, targetMs: 1, maxMs: 200);

        for (uint i = 1; i <= 3; i++) playout.Push(Frame(i));
        await Until(() => speaker.Heard().Length >= 2, "the call stopped at a bad frame");

        Assert.Equal(new short[] { 1, 3 }, speaker.Heard());
    }
}
