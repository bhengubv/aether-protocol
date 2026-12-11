// SPDX-License-Identifier: MIT

namespace AetherNet.Mesh;

/// <summary>
/// What a link is actually doing, measured from traffic that really crossed it.
///
/// <para>
/// Every bandwidth number in this app that was believed rather than measured has been wrong, and each
/// one cost a day. BLE advertised 2 Mbps and delivered 11 kbps in one direction. A voice note was
/// described as 10 KB from the bitrate the encoder was <em>asked</em> for and measured 91 KB. Wi-Fi
/// Direct still reports a flat 250 Mbps that nothing has ever checked, and the video gate happily
/// believes it — which is how 800 kbps of video ended up being pushed into a link that was
/// time-slicing against the phone's own access point.
/// </para>
///
/// <para>
/// So this measures two different things, and keeps them apart:
/// </para>
/// <list type="bullet">
///   <item><b>Throughput</b> — bytes that actually crossed, per second. This is a <em>floor</em>, never
///   a capacity: a link carrying 20 kbps because that is all anyone offered it is not a 20 kbps link.
///   Treating it as capacity is the same error in a new coat.</item>
///   <item><b>Strain</b> — how hard the link is having to work to carry what it is being given, from
///   how long each send actually took and how many were refused. This is the honest signal for "back
///   off", because it rises before anything is lost, and it does not need to know the capacity.</item>
/// </list>
/// </summary>
public sealed class LinkQuality
{
    /// <summary>
    /// How far back the window reaches. Long enough that one slow frame does not look like collapse,
    /// short enough that a link going bad is noticed inside a sentence rather than after it.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Below this many samples the window is not describing a link, it is describing a coincidence.
    /// </summary>
    private const int EnoughSamples = 8;

    private readonly record struct Sample(DateTimeOffset At, int Bytes, double Milliseconds, bool Sent);

    private readonly Queue<Sample> _samples = new();
    private readonly object _gate = new();

    /// <summary>
    /// How long a dropped frame keeps the strain up. Long enough for the next once-a-second sizing to see it, short
    /// enough that one bad moment halves the picture once rather than every second for the whole window.
    /// </summary>
    public static readonly TimeSpan DropMemory = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// The strain a dropped frame means: enough for the picture to halve (MediaBitrate.Video halves at 0.6), not
    /// enough to touch the voice, which gives way only from 0.75.
    /// </summary>
    public const double DropStrain = 0.6;

    private DateTimeOffset _lastDropAt = DateTimeOffset.MinValue;
    private long _dropped;

    /// <summary>Every frame this link has thrown away rather than sent, since it was made.</summary>
    public long Dropped
    {
        get { lock (_gate) return _dropped; }
    }

    /// <summary>
    /// Frames thrown away before they were sent: a lane that had to be emptied because the link could not keep up.
    /// </summary>
    /// <remarks>
    /// The strain used to be built only from sends that happened, so frames the link discarded to stay current never
    /// counted: the picture lost all but 5 frames in ten seconds while its bitrate stayed at the top, because every
    /// write that did happen looked fine (PixieDust to AngelDust, 2026-12-11).
    /// </remarks>
    public void RecordDropped(int frames, DateTimeOffset? now = null)
    {
        if (frames <= 0) return;
        lock (_gate)
        {
            _dropped += frames;
            _lastDropAt = now ?? DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// Record one send: how big it was, how long the radio took to accept it, and whether it went.
    /// </summary>
    public void Record(int bytes, TimeSpan took, bool sent, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            _samples.Enqueue(new Sample(at, Math.Max(bytes, 0), Math.Max(took.TotalMilliseconds, 0), sent));
            Trim(at);
        }
    }

    private void Trim(DateTimeOffset now)
    {
        var oldest = now - Window;
        while (_samples.Count > 0 && _samples.Peek().At < oldest) _samples.Dequeue();
    }

    /// <summary>Whether enough has crossed recently to say anything at all.</summary>
    public bool HasEnough(DateTimeOffset? now = null)
    {
        lock (_gate) { Trim(now ?? DateTimeOffset.UtcNow); return _samples.Count >= EnoughSamples; }
    }

    /// <summary>
    /// Bits per second that genuinely crossed in the window — a floor on what the link can do, and
    /// never a claim about its capacity. Zero when there is not enough to say.
    /// </summary>
    public long ThroughputBps(DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            Trim(at);
            if (_samples.Count < EnoughSamples) return 0;

            long bytes = 0;
            foreach (var s in _samples) if (s.Sent) bytes += s.Bytes;

            var span = (at - _samples.Peek().At).TotalSeconds;
            if (span <= 0) return 0;

            return (long)(bytes * 8 / span);
        }
    }

    /// <summary>
    /// How hard the link is working, from 0 (comfortable) to 1 (failing).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Built from refusals and from how long sends are taking, because those rise <em>before</em>
    /// anything is lost — a link at its limit gets slow first and drops second. Waiting for loss
    /// means adapting after the call has already broken up.
    /// </para>
    /// <para>
    /// Deliberately not derived from a capacity figure. There is no trustworthy capacity figure, and
    /// inventing one is the mistake this whole class exists to stop making.
    /// </para>
    /// </remarks>
    public double Strain(DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            Trim(at);
            if (_samples.Count < EnoughSamples) return at - _lastDropAt < DropMemory ? DropStrain : 0;

            var refused = 0;
            double slowest = 0, total = 0;
            foreach (var s in _samples)
            {
                if (!s.Sent) refused++;
                total += s.Milliseconds;
                if (s.Milliseconds > slowest) slowest = s.Milliseconds;
            }

            // A refusal is the loudest thing a link can say, so it counts for much more than a slow
            // send. All of them refused is a link that is gone, whatever the timings look like.
            var refusalPart = (double)refused / _samples.Count;

            // A send that takes longer than a frame interval is a send the next frame is queuing
            // behind. Thirty-three milliseconds is one frame at 30fps; past that the queue only grows.
            var average = total / _samples.Count;
            var latencyPart = Math.Clamp((average - 33) / 100, 0, 1);

            // A frame thrown away a moment ago: the link is not carrying what it is given, however the sends look.
            var droppedPart = at - _lastDropAt < DropMemory ? DropStrain : 0;

            return Math.Clamp(Math.Max(Math.Max(refusalPart, latencyPart * 0.9), droppedPart), 0, 1);
        }
    }

    /// <summary>
    /// A meter that is never fed, for radios that carry nothing. Reports no throughput and no strain,
    /// which is exactly true of a radio nothing has crossed.
    /// </summary>
    public static LinkQuality Silent { get; } = new();

    /// <summary>Forget everything — a new link is not the old one having a bad day.</summary>
    public void Reset()
    {
        lock (_gate) _samples.Clear();
    }
}
