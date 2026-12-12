// SPDX-License-Identifier: MIT

using System.Buffers.Binary;

namespace AetherNet.Transport.Datagrams;

/// <summary>
/// What a call's speech and pictures look like on the air beside a link's TCP connection: each packet split into
/// datagrams small enough for any Wi-Fi frame, and a probe each phone sends so both know the other hears them.
/// </summary>
/// <remarks>
/// <para>
/// Over TCP every packet waits for the one before it, and every one is acknowledged: AngelDust sent about 25 KB/s
/// over Wi-Fi Aware with only its speech to send, a third of it TCP's acknowledgements of the picture coming the
/// other way, and a link that stalled for a few seconds handed over seconds of speech in one burst once it came
/// back (PixieDust and AngelDust, 2026-12-12). A datagram is neither acknowledged nor waited for: one that is lost
/// is gone, which for speech and a picture is the right answer, since a late one is no use anyway.
/// </para>
/// <para>
/// The packets themselves are unchanged — sealed above every radio exactly as they cross TCP — so nothing here is
/// trusted for more than where a packet's pieces go.
/// </para>
/// <para>
/// A chunk: <c>AE 4D 01 [index] [count] [message, 4 bytes little-endian] [up to 1200 bytes of the packet]</c>.
/// A probe: <c>AE 4D 02 [flags]</c>, flag 1 meaning "I have heard you lately".
/// </para>
/// </remarks>
public static class MediaDatagram
{
    /// <summary>The first two bytes of every datagram: anything else arriving on the port is not ours.</summary>
    public const byte Magic0 = 0xAE, Magic1 = 0x4D;

    /// <summary>A piece of a packet.</summary>
    public const byte ChunkKind = 1;

    /// <summary>A probe: "I am here, and this is whether I hear you".</summary>
    public const byte ProbeKind = 2;

    /// <summary>The chunk header: magic 2, kind 1, index 1, count 1, message 4.</summary>
    public const int ChunkHeaderBytes = 9;

    /// <summary>The probe: magic 2, kind 1, flags 1.</summary>
    public const int ProbeBytes = 4;

    /// <summary>
    /// The most of a packet one datagram carries. Under any Wi-Fi network's 1500-byte frame once IPv6 (40), UDP (8)
    /// and a tunnel's or a VPN's own headers are added, so no datagram is ever split by the network — a split one is
    /// lost whole when either half is.
    /// </summary>
    public const int ChunkBytes = 1200;

    /// <summary>The most pieces one packet may be split into.</summary>
    public const int MostChunks = 255;

    /// <summary>The largest packet that goes as datagrams; anything larger goes over the link's TCP connection.</summary>
    public const int LargestPacket = ChunkBytes * MostChunks;

    /// <summary>The packet, split into datagrams that carry <paramref name="message"/> so the far side can put it back together.</summary>
    /// <exception cref="ArgumentException">The packet is empty or larger than <see cref="LargestPacket"/>.</exception>
    public static IReadOnlyList<byte[]> Chunks(uint message, ReadOnlySpan<byte> packet)
    {
        if (packet.IsEmpty || packet.Length > LargestPacket)
            throw new ArgumentException($"a packet of {packet.Length} bytes does not go as datagrams", nameof(packet));

        var count = (packet.Length + ChunkBytes - 1) / ChunkBytes;
        var chunks = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            var piece = packet.Slice(i * ChunkBytes, Math.Min(ChunkBytes, packet.Length - i * ChunkBytes));
            var datagram = new byte[ChunkHeaderBytes + piece.Length];
            datagram[0] = Magic0;
            datagram[1] = Magic1;
            datagram[2] = ChunkKind;
            datagram[3] = (byte)i;
            datagram[4] = (byte)count;
            BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(5, 4), message);
            piece.CopyTo(datagram.AsSpan(ChunkHeaderBytes));
            chunks[i] = datagram;
        }

        return chunks;
    }

    /// <summary>A probe, saying whether this phone has heard the other lately.</summary>
    public static byte[] Probe(bool heardYou) => [Magic0, Magic1, ProbeKind, heardYou ? (byte)1 : (byte)0];

    /// <summary>
    /// Read a datagram that arrived: a probe, a chunk of a packet, or something that is not ours (false).
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> datagram, out MediaDatagramRead read)
    {
        read = default;
        if (datagram.Length < ProbeBytes || datagram[0] != Magic0 || datagram[1] != Magic1) return false;

        switch (datagram[2])
        {
            case ProbeKind when datagram.Length == ProbeBytes:
                read = new MediaDatagramRead(ProbeKind, (datagram[3] & 1) != 0, 0, 0, 0, 0, 0);
                return true;

            case ChunkKind when datagram.Length > ChunkHeaderBytes:
                var index = datagram[3];
                var count = datagram[4];
                var length = datagram.Length - ChunkHeaderBytes;
                if (count == 0 || index >= count || length > ChunkBytes) return false;

                // Every piece but the last is full, so a packet's length follows from its pieces and nothing in the
                // header has to be believed about it.
                if (index < count - 1 && length != ChunkBytes) return false;

                read = new MediaDatagramRead(ChunkKind, false,
                    BinaryPrimitives.ReadUInt32LittleEndian(datagram.Slice(5, 4)), index, count, ChunkHeaderBytes, length);
                return true;

            default:
                return false;
        }
    }
}

/// <summary>One datagram as read: its kind, and for a chunk which packet and which piece it is and where the piece lies.</summary>
public readonly record struct MediaDatagramRead(
    byte Kind, bool HeardYou, uint Message, byte Index, byte Count, int PayloadOffset, int PayloadLength)
{
    /// <summary>A probe.</summary>
    public bool IsProbe => Kind == MediaDatagram.ProbeKind;
}
