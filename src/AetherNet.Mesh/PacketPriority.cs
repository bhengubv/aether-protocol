// SPDX-License-Identifier: MIT

using AetherNet.Constants;
using AetherNet.Protocol;

namespace AetherNet.Mesh;

/// <summary>
/// Which lane a packet travels in.
///
/// <para>
/// Everything used to go down one queue in the order it was offered, and a link is not fast enough for
/// that to be harmless. Measured on these phones: an attachment chunk is 36,778 bytes and a voice frame
/// is 149 to 391. One chunk holds the wire for about a third of a second, and every voice frame offered
/// during it waits — so a call breaks up for as long as anything is transferring, however much
/// bandwidth there is. No bitrate is low enough to fix a single-lane queue.
/// </para>
/// </summary>
public enum SendLane
{
    /// <summary>
    /// A call being run: its key, the answer, a camera going on or off, how much of the picture arrived, the goodbye.
    /// Tiny, a few a second at most, and worth more than any one syllable, so it goes ahead of the speech itself and is
    /// never dropped.
    /// </summary>
    /// <remarks>
    /// It shared <see cref="RealTime"/> with the speech, first in, first out. Over a Wi-Fi Aware link that stalled, seven
    /// seconds of speech queued, the goodbye joined the end of it and every repeat of it joined after that, and the other
    /// phone stayed in the call until it gave up on its own (PixieDust and AngelDust, 2026-12-12).
    /// </remarks>
    Control = 0,

    /// <summary>
    /// Late is the same as lost. A voice frame that arrives after its moment has passed is no use to the person
    /// listening, so it waits behind nothing but the call's own control, and only the newest
    /// <see cref="PacketPriority.SpeechDepth"/> frames wait at all.
    /// </summary>
    RealTime = 1,

    /// <summary>
    /// Pictures, in flight. Every bit as time-critical as speech and an order of magnitude larger, so
    /// it gets its own lane immediately below it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Video used to share <see cref="RealTime"/> with voice, and that lane is unbounded — deliberately,
    /// on the reasoning that real-time traffic is "small and rare enough" that a bound would only ever
    /// throw away something somebody is waiting for. That was true of voice: 149 to 391 bytes, fifty a
    /// second. It is not true of video: 3.6 to 4.8 kilobytes, twenty a second, in both directions at
    /// once. On a link that cannot keep up, an unbounded queue of those does not drop anything — it
    /// delivers every single one of them, late, and the delay grows for as long as the call lasts.
    /// </para>
    /// <para>
    /// Its own lane means it can be bounded and dropped from without ever discarding a syllable of
    /// speech, which is the same order this app applies everywhere else: the picture gives way first,
    /// so the voice does not have to.
    /// </para>
    /// </remarks>
    Video = 2,

    /// <summary>
    /// Somebody is waiting for it — a message, a receipt. Late is annoying rather than useless, so it
    /// yields to a call but not to a file.
    /// </summary>
    Interactive = 3,

    /// <summary>
    /// Nobody is watching the clock. Attachments and app packages get whatever is left, and they resume
    /// if the link drops, so being pushed aside costs them nothing.
    /// </summary>
    Bulk = 4,
}

/// <summary>
/// Sorting packets into lanes by what they are.
///
/// <para>
/// This is only possible because packets are typed. The app used to send everything as
/// <see cref="PacketType.Data"/> with a nine-byte string marker inside the encrypted payload, which
/// meant nothing outside the two endpoints could tell a phone call from a file transfer — not this
/// send path, not a relay, not another implementation of the protocol. Typing them is what makes the
/// lanes possible at all.
/// </para>
/// </summary>
public static class PacketPriority
{
    /// <summary>Which lane this kind of packet belongs in.</summary>
    public static SendLane Lane(PacketType type) => type switch
    {
        // Speech, in flight. A deadline measured in tens of milliseconds: what misses it is dropped.
        PacketType.VoiceCall or PacketType.VoicePtt => SendLane.RealTime,

        // Pictures, in flight. The same deadline and roughly twenty times the size, which is why they
        // are no longer queued beside the speech they would otherwise delay.
        PacketType.VideoFrame or PacketType.StreamSegment
            or PacketType.ScreenShare => SendLane.Video,

        // Running a call is worth more than any moment of it: a key or an answer arriving late is a call
        // that never starts, and a goodbye arriving late is a call that never ends on the other phone.
        PacketType.VoiceSignaling or PacketType.VideoSignaling or PacketType.VideoCall
            or PacketType.GroupVideoSignaling => SendLane.Control,

        // Bulk. Content-addressed, chunked and resumable — designed to be interrupted.
        PacketType.ChunkData or PacketType.ChunkRequest or PacketType.ChunkBitmap
            or PacketType.StreamAnnounce or PacketType.TorrentMetadata => SendLane.Bulk,

        // Everything a person is actually waiting on.
        _ => SendLane.Interactive,
    };

    /// <summary>How many lanes there are — for anything that needs one queue per lane.</summary>
    public const int Lanes = 5;

    /// <summary>
    /// How many speech frames may wait to be sent before the oldest go: the two hundred milliseconds the far side holds
    /// before it plays, in the frames a call offers (<see cref="ProtocolConstants.PreferredVoiceFrameDurationMs"/>) — five
    /// of forty milliseconds. A call on twenty-millisecond frames, with a phone that does not offer forty, keeps half that.
    /// </summary>
    /// <remarks>
    /// Speech was never dropped, on the reasoning that it is small enough not to need it. It is small, and on a link that
    /// stalls it still queues: seven seconds of it over Wi-Fi Aware, every frame delivered and played seconds late once
    /// the link came back (PixieDust and AngelDust, 2026-12-12). A frame older than this is no use to anyone listening.
    /// </remarks>
    public const int SpeechDepth = ProtocolConstants.JitterBufferMaxMs / ProtocolConstants.PreferredVoiceFrameDurationMs;

    /// <summary>
    /// Whether a lane may throw away its oldest to stay current, rather than growing without limit.
    /// </summary>
    /// <remarks>
    /// True of exactly the lanes whose contents survive being dropped: speech and a video frame are worthless once their
    /// moment has passed, and an attachment chunk is content-addressed and asked for again. A call's control and anything
    /// a person is waiting on are never dropped.
    /// </remarks>
    public static bool MayDropOldest(SendLane lane) => lane is SendLane.RealTime or SendLane.Video or SendLane.Bulk;
}
