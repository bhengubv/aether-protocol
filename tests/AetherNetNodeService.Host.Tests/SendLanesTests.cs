// SPDX-License-Identifier: MIT
using AetherNet.Mesh;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A link's frames wait in lanes and are written in lane order: a call's control, speech, pictures, what a person waits
/// on, bulk. A radio that wrote each send straight to its socket made voice wait behind pictures, and the call threw
/// pictures away (PixieDust over Wi-Fi Aware, 2026-12-11).
/// </summary>
public sealed class SendLanesTests
{
    private static byte[] Frame(byte tag) => [tag];

    private static List<byte> Drain(SendLanes lanes)
    {
        var order = new List<byte>();
        while (lanes.TryTake(out var frame)) order.Add(frame[0]);
        return order;
    }

    [Fact]
    public void Control_goes_before_speech_before_pictures_before_what_a_person_waits_on_before_bulk()
    {
        var lanes = new SendLanes();
        lanes.Enqueue(Frame(5), SendLane.Bulk);
        lanes.Enqueue(Frame(4), SendLane.Interactive);
        lanes.Enqueue(Frame(3), SendLane.Video);
        lanes.Enqueue(Frame(2), SendLane.RealTime);
        lanes.Enqueue(Frame(1), SendLane.Control);

        Assert.Equal([1, 2, 3, 4, 5], Drain(lanes));
    }

    /// <summary>
    /// The goodbye leaves ahead of the speech queued before it. It joined the end of seven seconds of speech over a
    /// Wi-Fi Aware link that stalled, and the other phone stayed in the call (PixieDust and AngelDust, 2026-12-12).
    /// </summary>
    [Fact]
    public void A_goodbye_leaves_ahead_of_the_speech_queued_before_it()
    {
        var lanes = new SendLanes();
        for (var i = 0; i < PacketPriority.SpeechDepth; i++) lanes.Enqueue(Frame(2), SendLane.RealTime);

        lanes.Enqueue(Frame(9), SendLane.Control);

        Assert.True(lanes.TryTake(out var first));
        Assert.Equal(9, first[0]);
    }

    [Fact]
    public void Within_a_lane_frames_keep_their_order()
    {
        var lanes = new SendLanes();
        for (byte i = 1; i <= 5; i++) lanes.Enqueue(Frame(i), SendLane.Video);

        Assert.Equal([1, 2, 3, 4, 5], Drain(lanes));
    }

    /// <summary>A chain with a link missing decodes to nothing: pictures that back up go whole, and say how many.</summary>
    [Fact]
    public void Pictures_that_back_up_are_thrown_away_whole_and_counted()
    {
        var lanes = new SendLanes();
        for (byte i = 1; i <= SendLanes.VideoDepth; i++) Assert.Equal(0, lanes.Enqueue(Frame(i), SendLane.Video));

        var dropped = lanes.Enqueue(Frame(99), SendLane.Video);

        Assert.Equal(SendLanes.VideoDepth + 1, dropped);
        Assert.Equal(0, lanes.Waiting(SendLane.Video));
    }

    [Fact]
    public void Bulk_loses_only_its_oldest_past_its_depth()
    {
        var lanes = new SendLanes();
        var dropped = 0;
        for (var i = 0; i < SendLanes.BulkDepth + 3; i++) dropped += lanes.Enqueue(Frame((byte)(i % 256)), SendLane.Bulk);

        Assert.Equal(3, dropped);
        Assert.Equal(SendLanes.BulkDepth, lanes.Waiting(SendLane.Bulk));
    }

    [Fact]
    public void A_calls_control_and_what_a_person_waits_on_are_never_thrown_away()
    {
        var lanes = new SendLanes();
        var dropped = 0;
        for (var i = 0; i < 500; i++)
        {
            dropped += lanes.Enqueue(Frame(1), SendLane.Control);
            dropped += lanes.Enqueue(Frame(3), SendLane.Interactive);
        }

        Assert.Equal(0, dropped);
        Assert.Equal(500, lanes.Waiting(SendLane.Control));
        Assert.Equal(500, lanes.Waiting(SendLane.Interactive));
    }

    /// <summary>
    /// Speech keeps its newest two hundred milliseconds and loses only its oldest, one for one: a stalled link sends
    /// what is still worth hearing when it comes back, not seven seconds of the past.
    /// </summary>
    [Fact]
    public void Speech_keeps_its_newest_and_loses_only_its_oldest()
    {
        var lanes = new SendLanes();
        var dropped = 0;
        for (var i = 1; i <= 50; i++) dropped += lanes.Enqueue(Frame((byte)i), SendLane.RealTime);

        Assert.Equal(50 - PacketPriority.SpeechDepth, dropped);
        Assert.Equal(PacketPriority.SpeechDepth, lanes.Waiting(SendLane.RealTime));
        Assert.Equal(Enumerable.Range(51 - PacketPriority.SpeechDepth, PacketPriority.SpeechDepth).Select(i => (byte)i), Drain(lanes));
    }

    [Fact]
    public async Task Each_frame_queued_wakes_the_writer()
    {
        var lanes = new SendLanes();
        lanes.Enqueue(Frame(1), SendLane.RealTime);
        lanes.Enqueue(Frame(2), SendLane.Video);

        Assert.True(await lanes.Ready.WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.True(await lanes.Ready.WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.False(await lanes.Ready.WaitAsync(TimeSpan.FromMilliseconds(50)));
    }
}
