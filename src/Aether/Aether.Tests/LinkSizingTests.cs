// SPDX-License-Identifier: MIT

using Aether.Shared.Services;
using Xunit;

namespace Aether.Tests;

/// <summary>
/// Sizing media to a link that is measured rather than believed.
///
/// <para>
/// Every bandwidth figure this app trusted turned out to be arithmetic: BLE published 2 Mbps and
/// delivered 11 kbps one way, a voice note was described from the bitrate the encoder was asked for
/// and measured ten times that, and Wi-Fi Direct still reports a flat 250 Mbps nothing has checked.
/// These cover the replacement — what actually crossed, and how hard the link worked to carry it.
/// </para>
/// </summary>
public class LinkSizingTests
{
    // ── what to do about it ────────────────────────────────────────────────

    /// <summary>Down fast: a link in trouble needs room now, not after the call has broken up.</summary>
    [Fact]
    public void Video_halves_when_the_link_is_failing()
    {
        var next = MediaBitrate.Video(current: 800_000, strain: 0.8);

        Assert.Equal(400_000, next);
    }

    /// <summary>
    /// Up slow: finding the limit repeatedly is a stutter every time.
    /// </summary>
    /// <remarks>
    /// Expressed against the ceiling rather than a number. It was written as "from 400,000, expect
    /// more than 400,000" — true while the ceiling was 800 kbps for a 720p picture, and false the
    /// moment the ceiling came down to 400 kbps to match the 640x360 the browser actually captures.
    /// A test that pins today's constant fails on a deliberate change and says nothing about the
    /// behaviour it was meant to protect.
    /// </remarks>
    [Fact]
    public void Video_creeps_back_up_when_the_link_is_comfortable()
    {
        var from = MediaBitrate.VideoCeilingBps / 2;

        var next = MediaBitrate.Video(current: from, strain: 0.0);

        Assert.True(next > from, "a comfortable link should be asked for a little more");
        Assert.True(next <= MediaBitrate.VideoCeilingBps, "and never more than the picture can use");
    }

    /// <summary>
    /// And the ceiling is the one the picture is actually sent at.
    /// </summary>
    /// <remarks>
    /// These drifted apart once already: the encoder captured 640x360 while the ceiling was still the
    /// 800 kbps chosen for 1280x720. The picture is 1280x720 again where the encoder takes it, and its
    /// ceiling is 1.2 Mbps; it starts lower and climbs only on a comfortable link.
    /// </remarks>
    [Fact]
    public void The_ceiling_matches_the_picture_that_is_sent()
    {
        Assert.Equal(1_200_000, MediaBitrate.VideoCeilingBps);
        Assert.True(MediaBitrate.VideoStartBps < MediaBitrate.VideoCeilingBps, "video starts below its ceiling and earns the rest");
        Assert.True(MediaBitrate.VideoCeilingBps > MediaBitrate.VideoFloorBps * 2,
            "there has to be room to adapt between the floor and the ceiling");
    }

    [Fact]
    public void Video_never_exceeds_what_the_picture_can_use()
    {
        var next = MediaBitrate.Video(current: MediaBitrate.VideoCeilingBps, strain: 0.0);

        Assert.Equal(MediaBitrate.VideoCeilingBps, next);
    }

    /// <summary>
    /// Below the floor a picture is unwatchable AND still crowding out the voice. Stopping is the
    /// better answer than limping, because a call with sound is a call and a call without is not.
    /// </summary>
    [Fact]
    public void Video_gives_up_rather_than_crowd_out_the_voice()
    {
        var next = MediaBitrate.Video(current: MediaBitrate.VideoFloorBps, strain: 1.0);

        Assert.Equal(0, next);
    }

    /// <summary>Each extra camera takes a share, so the ceiling per stream comes down with the count.</summary>
    [Fact]
    public void More_cameras_get_a_smaller_share_each()
    {
        var pair = MediaBitrate.Video(current: 0, strain: 0.0, people: 2);
        var crowd = MediaBitrate.Video(current: 0, strain: 0.0, people: 5);

        Assert.True(crowd < pair, "five cameras must not each get what two would");
    }

    // ── voice is protected ─────────────────────────────────────────────────

    /// <summary>
    /// The strain that halves video leaves voice alone. Video is cut first precisely so the voice
    /// does not have to be.
    /// </summary>
    [Fact]
    public void Voice_holds_where_video_is_already_halving()
    {
        Assert.Equal(400_000, MediaBitrate.Video(800_000, strain: 0.8));
        Assert.Equal(MediaBitrate.VoiceCeilingBps, MediaBitrate.Voice(MediaBitrate.VoiceCeilingBps, strain: 0.6));
    }

    [Fact]
    public void Voice_gives_ground_only_when_there_is_nothing_left_to_give()
    {
        var next = MediaBitrate.Voice(MediaBitrate.VoiceCeilingBps, strain: 0.9);

        Assert.True(next < MediaBitrate.VoiceCeilingBps);
        Assert.True(next >= MediaBitrate.VoiceFloorBps, "voice must stay intelligible rather than stop");
    }

    /// <summary>
    /// The floor is a floor, not a resting place. However bad the link gets voice stays intelligible,
    /// and when the link recovers the voice recovers with it.
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void Voice_never_drops_below_intelligible(double strain)
    {
        var next = MediaBitrate.Voice(MediaBitrate.VoiceFloorBps, strain);

        Assert.InRange(next, MediaBitrate.VoiceFloorBps, MediaBitrate.VoiceCeilingBps);
    }

    /// <summary>Voice is always given up after the picture, never before it.</summary>
    [Theory]
    [InlineData(0.3)]
    [InlineData(0.6)]
    [InlineData(0.7)]
    public void Video_is_always_sacrificed_before_voice(double strain)
    {
        var video = MediaBitrate.Video(MediaBitrate.VideoCeilingBps, strain);
        var voice = MediaBitrate.Voice(MediaBitrate.VoiceCeilingBps, strain);

        Assert.True(video < MediaBitrate.VideoCeilingBps, "the picture should already be giving way");
        Assert.Equal(MediaBitrate.VoiceCeilingBps, voice);
    }

    // ── the gate ───────────────────────────────────────────────────────────

    /// <summary>
    /// A link already working hard on voice alone does not get a camera as well — adding one would
    /// take the call down with it.
    /// </summary>
    [Fact]
    public void A_struggling_link_does_not_get_video()
    {
        Assert.False(MediaBitrate.WorthVideo(strain: 0.5));
        Assert.False(MediaBitrate.WorthVideo(strain: 1.0));
    }

    /// <summary>
    /// A comfortable link gets the benefit of the doubt, because the alternative is never finding out.
    ///
    /// <para>
    /// This replaces a test that asked whether the link had already carried enough. That question is
    /// unanswerable in the only case that matters: during a voice call a link carries about 24 kbps
    /// because that is all anyone offered it, so "has it carried 120 kbps" is no, forever, and video
    /// could never start. Measured on device before this changed — a link that had moved seven
    /// thousand voice frames without a single refusal was told it could not manage a camera.
    /// </para>
    /// </summary>
    [Fact]
    public void A_comfortable_link_gets_the_benefit_of_the_doubt()
    {
        Assert.True(MediaBitrate.WorthVideo(strain: 0.0));
        Assert.True(MediaBitrate.WorthVideo(strain: 0.1));
    }

    /// <summary>
    /// More cameras is more to go wrong, so a crowded call needs a calmer link before it will add one.
    /// </summary>
    [Fact]
    public void A_link_good_for_two_may_not_be_good_for_five()
    {
        Assert.True(MediaBitrate.WorthVideo(strain: 0.2, people: 2));
        Assert.False(MediaBitrate.WorthVideo(strain: 0.2, people: 5));
    }

    /// <summary>
    /// A call starts at <see cref="MediaBitrate.VideoStartBps"/>, not at the ceiling: a link that turns out to be
    /// Wi-Fi Direct is not flooded before it can say so, and a comfortable one climbs to the ceiling within seconds.
    /// </summary>
    [Fact]
    public void A_call_starts_below_the_ceiling_and_climbs_while_the_link_is_comfortable()
    {
        var first = MediaBitrate.Video(current: 0, strain: 0.0);
        Assert.True(first <= MediaBitrate.VideoStartBps * 1.125 + 1, "the first step is from where video starts");

        var now = first;
        for (var second = 0; second < 15; second++) now = MediaBitrate.Video(now, strain: 0.0);
        Assert.Equal(MediaBitrate.VideoCeilingBps, now);
    }

    // ── what the app believes against what the encoder runs ─────────────────

    /// <summary>
    /// The app believes the bitrate the page's encoder runs, second by second. The page makes no change smaller than a
    /// tenth of what it runs at; the app once recorded every change it asked for, believed 1200 kbps while the encoder sat
    /// at 1095, and started the next call's cuts from that 1200 (PixieDust, 2026-12-12).
    /// </summary>
    [Fact]
    public void The_app_believes_the_bitrate_the_encoder_runs()
    {
        var video = new WebVideoIo();
        video.ReceiveState("Capturing");
        var encoder = MediaBitrate.VideoStartBps;   // where the page starts every camera

        // A bad second, then a comfortable minute — the climb PixieDust made.
        foreach (var strain in new[] { 0.6 }.Concat(Enumerable.Repeat(0.0, 60)))
        {
            var asked = MediaBitrate.Video(encoder, strain);
            if (Math.Abs(asked - encoder) >= encoder / 10.0) encoder = asked;   // the page's own rule (sizeToLink)

            video.SizeToLink(strain, people: 2);
            Assert.Equal(encoder, video.BitrateBps);
        }
    }

    /// <summary>
    /// A camera started again starts where the page starts it, not where the last call's ended: the second call through
    /// the same app began its cuts from the first call's 1200 kbps while its encoder ran at 600 (PixieDust, 2026-12-12).
    /// </summary>
    [Fact]
    public void A_camera_started_again_starts_where_the_page_starts_it()
    {
        var video = new WebVideoIo();
        video.ReceiveState("Capturing");
        for (var second = 0; second < 15; second++) video.SizeToLink(strain: 0.0, people: 2);
        Assert.NotEqual(MediaBitrate.VideoStartBps, video.BitrateBps);

        video.ReceiveState("Idle");
        video.ReceiveState("Capturing");

        Assert.Equal(MediaBitrate.VideoStartBps, video.BitrateBps);
    }

    /// <summary>
    /// The page and the app hold the same two facts — where a camera starts, and which change is too small to make — in
    /// two places, aether-video.js and <see cref="MediaBitrate"/>. Held apart, they drifted once already.
    /// </summary>
    [Fact]
    public void The_page_starts_the_camera_where_the_app_thinks_and_skips_the_changes_the_app_skips()
    {
        var script = File.ReadAllText(ScriptPath());

        Assert.Contains($"const BITRATE = {MediaBitrate.VideoStartBps};", script);
        Assert.Contains("if (Math.abs(bitrate - s.bitrate) < s.bitrate / 10) return;", script);
        Assert.False(MediaBitrate.WorthChanging(1_095_000, 1_200_000), "a step under a tenth is one the page does not take");
        Assert.True(MediaBitrate.WorthChanging(600_000, 300_000));
    }

    private static string ScriptPath([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "Aether.Shared", "wwwroot", "js", "aether-video.js");
}
