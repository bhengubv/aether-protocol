// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;

namespace AetherNet.Mesh;

/// <summary>
/// One link's frames waiting to be written: a queue per <see cref="SendLane"/>, taken strictly in lane order (a call's
/// control, then speech, then pictures, then what a person is waiting on, then bulk), so a call is never queued behind a
/// file and a goodbye is never queued behind speech.
/// </summary>
/// <remarks>
/// <para>
/// A send puts its frame here and returns: whatever writes the link takes the next one owed. A radio that wrote each
/// send straight to its socket made every sender wait for the radio, voice behind video, and a call service that allows
/// only two video sends in flight threw the rest away: 93 of PixieDust's frames in ten seconds over Wi-Fi Aware, while
/// nothing measured the link working hard (2026-12-11).
/// </para>
/// <para>
/// Speech, video and bulk are bounded; a call's control and the interactive lane are not. Speech keeps its newest
/// <see cref="PacketPriority.SpeechDepth"/> frames. Video is emptied whole when it backs up rather than one frame at a
/// time: H.264 is a chain, and a chain with a link missing decodes to nothing until the next keyframe, so the far side
/// is better off waiting for that keyframe from a clean queue (the Wi-Fi Direct transport, which these rules come from,
/// says how that was measured).
/// </para>
/// </remarks>
public sealed class SendLanes
{
    /// <summary>
    /// How many video frames may wait before the whole lane is thrown away: about a third of a second, enough to ride
    /// out a stall, too little to build the delay that made a call feel like a recording.
    /// </summary>
    public const int VideoDepth = 6;

    /// <summary>How many bulk frames may wait before the oldest go. Attachments resume, so a dropped chunk is asked for again.</summary>
    public const int BulkDepth = 64;

    private readonly ConcurrentQueue<byte[]>[] _lanes =
        [.. Enumerable.Range(0, PacketPriority.Lanes).Select(_ => new ConcurrentQueue<byte[]>())];

    /// <summary>Released once for every frame queued, so whatever writes the link wakes for it.</summary>
    public SemaphoreSlim Ready { get; } = new(0);

    /// <summary>Queue a frame in its lane.</summary>
    /// <returns>
    /// How many frames were thrown away to keep the lane current: speech's oldest, a whole video lane, or bulk's oldest.
    /// </returns>
    public int Enqueue(byte[] frame, SendLane lane)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var queue = _lanes[(int)lane];
        queue.Enqueue(frame);

        var dropped = 0;
        if (lane == SendLane.RealTime)
        {
            while (queue.Count > PacketPriority.SpeechDepth && queue.TryDequeue(out _)) dropped++;
        }
        else if (lane == SendLane.Video)
        {
            if (queue.Count > VideoDepth)
                while (queue.TryDequeue(out _)) dropped++;
        }
        else if (lane == SendLane.Bulk)
        {
            while (queue.Count > BulkDepth && queue.TryDequeue(out _)) dropped++;
        }

        Ready.Release();
        return dropped;
    }

    /// <summary>The next frame owed, strictly in lane order; false when every lane is empty.</summary>
    public bool TryTake(out byte[] frame)
    {
        foreach (var queue in _lanes)
            if (queue.TryDequeue(out var next)) { frame = next; return true; }

        frame = [];
        return false;
    }

    /// <summary>How many frames wait in a lane.</summary>
    public int Waiting(SendLane lane) => _lanes[(int)lane].Count;
}
