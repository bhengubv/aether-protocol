// SPDX-License-Identifier: MIT
using AetherNet.Mesh;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A link's frames wait in lanes and are written in lane order: speech, pictures, what a person waits on, bulk. A radio
/// that wrote each send straight to its socket made voice wait behind pictures, and the call threw pictures away
/// (PixieDust over Wi-Fi Aware, 2026-12-11).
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
    public void Speech_goes_before_pictures_before_what_a_person_waits_on_before_bulk()
    {
        var lanes = new SendLanes();
        lanes.Enqueue(Frame(4), SendLane.Bulk);
        lanes.Enqueue(Frame(3), SendLane.Interactive);
        lanes.Enqueue(Frame(2), SendLane.Video);
        lanes.Enqueue(Frame(1), SendLane.RealTime);

        Assert.Equal([1, 2, 3, 4], Drain(lanes));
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
    public void Speech_and_what_a_person_waits_on_are_never_thrown_away()
    {
        var lanes = new SendLanes();
        var dropped = 0;
        for (var i = 0; i < 500; i++)
        {
            dropped += lanes.Enqueue(Frame(1), SendLane.RealTime);
            dropped += lanes.Enqueue(Frame(3), SendLane.Interactive);
        }

        Assert.Equal(0, dropped);
        Assert.Equal(500, lanes.Waiting(SendLane.RealTime));
        Assert.Equal(500, lanes.Waiting(SendLane.Interactive));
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
