// SPDX-License-Identifier: MIT

namespace AetherNet.Transport.Datagrams;

/// <summary>
/// One peer's packets put back together from their datagrams, in whatever order the pieces arrive. A packet missing a
/// piece is let go once it is too old to be worth finishing, as a late picture is no use: it is never asked for again.
/// </summary>
/// <remarks>
/// Used from one thread: the loop reading the socket.
/// </remarks>
public sealed class MediaReassembly
{
    /// <summary>How long a packet missing a piece is held before it is let go.</summary>
    public static readonly TimeSpan DefaultKeep = TimeSpan.FromMilliseconds(500);

    /// <summary>How many unfinished packets are held at once; the oldest go first beyond it.</summary>
    public const int DefaultMostPending = 32;

    private readonly long _keepMs;
    private readonly int _mostPending;
    private readonly Dictionary<uint, Partial> _pending = new();

    private sealed class Partial(byte count, long firstMs)
    {
        public readonly byte[]?[] Pieces = new byte[]?[count];
        public readonly long FirstMs = firstMs;
        public int Have;
        public int Bytes;
    }

    public MediaReassembly(TimeSpan? keep = null, int mostPending = DefaultMostPending)
    {
        _keepMs = (long)(keep ?? DefaultKeep).TotalMilliseconds;
        _mostPending = Math.Max(1, mostPending);
    }

    /// <summary>Packets let go unfinished: a piece never came, or came after the packet was too old.</summary>
    public long LetGo { get; private set; }

    /// <summary>Unfinished packets held now.</summary>
    public int Pending => _pending.Count;

    /// <summary>
    /// Take one piece. The whole packet when this was its last missing piece; null while pieces are still to come.
    /// </summary>
    public byte[]? Add(MediaDatagramRead read, ReadOnlySpan<byte> datagram, long nowMs)
    {
        var piece = datagram.Slice(read.PayloadOffset, read.PayloadLength);
        if (read.Count == 1) return piece.ToArray();

        LetGoStale(nowMs);

        if (!_pending.TryGetValue(read.Message, out var partial))
        {
            if (_pending.Count >= _mostPending) LetGoOldest();
            partial = new Partial(read.Count, nowMs);
            _pending[read.Message] = partial;
        }
        else if (partial.Pieces.Length != read.Count)
        {
            // The same message said to have a different number of pieces is not one packet: neither is believed.
            _pending.Remove(read.Message);
            LetGo++;
            return null;
        }

        if (partial.Pieces[read.Index] is not null) return null;   // said twice
        partial.Pieces[read.Index] = piece.ToArray();
        partial.Have++;
        partial.Bytes += piece.Length;
        if (partial.Have < partial.Pieces.Length) return null;

        _pending.Remove(read.Message);
        var packet = new byte[partial.Bytes];
        var at = 0;
        foreach (var p in partial.Pieces)
        {
            p!.CopyTo(packet, at);
            at += p.Length;
        }

        return packet;
    }

    private void LetGoStale(long nowMs)
    {
        if (_pending.Count == 0) return;

        List<uint>? stale = null;
        foreach (var (message, partial) in _pending)
        {
            if (nowMs - partial.FirstMs > _keepMs) (stale ??= []).Add(message);
        }

        if (stale is null) return;
        foreach (var message in stale) _pending.Remove(message);
        LetGo += stale.Count;
    }

    private void LetGoOldest()
    {
        var oldest = _pending.MinBy(p => p.Value.FirstMs).Key;
        _pending.Remove(oldest);
        LetGo++;
    }
}
