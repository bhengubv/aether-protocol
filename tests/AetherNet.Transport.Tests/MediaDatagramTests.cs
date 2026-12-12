// SPDX-License-Identifier: MIT

using System.Net;
using System.Net.Sockets;
using AetherNet.Transport.Datagrams;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// A call's speech and pictures as datagrams beside a link's TCP connection.
/// </summary>
/// <remarks>
/// Over TCP every packet waits for the one before it and every one is acknowledged: AngelDust sent about 25 KB/s over
/// Wi-Fi Aware with only its speech to send, a third of it acknowledgements of the picture coming the other way, and a
/// link that stalled handed over seconds of speech at once when it came back (PixieDust and AngelDust, 2026-12-12).
/// </remarks>
public class MediaDatagramTests
{
    private static byte[] Bytes(int length, int seed = 1)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    // ── what crosses the air ─────────────────────────────────────────────────

    [Fact]
    public void A_packet_splits_into_pieces_that_put_it_back_together_in_any_order()
    {
        var packet = Bytes(MediaDatagram.ChunkBytes * 2 + 7);
        var chunks = MediaDatagram.Chunks(42, packet);
        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, c => Assert.True(c.Length <= MediaDatagram.ChunkHeaderBytes + MediaDatagram.ChunkBytes));

        var reassembly = new MediaReassembly();
        byte[]? whole = null;
        foreach (var chunk in chunks.Reverse())
        {
            Assert.True(MediaDatagram.TryRead(chunk, out var read));
            Assert.Equal(42u, read.Message);
            whole = reassembly.Add(read, chunk, nowMs: 0) ?? whole;
        }

        Assert.Equal(packet, whole);
    }

    /// <summary>A packet of speech fits one datagram and comes straight back out.</summary>
    [Fact]
    public void A_packet_of_speech_is_one_datagram()
    {
        var speech = Bytes(235);
        var chunk = Assert.Single(MediaDatagram.Chunks(7, speech));
        Assert.True(MediaDatagram.TryRead(chunk, out var read));

        Assert.Equal(speech, new MediaReassembly().Add(read, chunk, nowMs: 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_probe_says_whether_it_has_heard_the_other_phone(bool heard)
    {
        Assert.True(MediaDatagram.TryRead(MediaDatagram.Probe(heard), out var read));
        Assert.True(read.IsProbe);
        Assert.Equal(heard, read.HeardYou);
    }

    /// <summary>Anything else arriving on the port is not ours, and nothing in it is believed.</summary>
    [Theory]
    [InlineData(new byte[] { 0x00, 0x4D, 0x02, 0x01 })]                         // not our magic
    [InlineData(new byte[] { 0xAE, 0x4D })]                                     // too short to be anything
    [InlineData(new byte[] { 0xAE, 0x4D, 0x09, 0x01 })]                         // a kind there is not
    [InlineData(new byte[] { 0xAE, 0x4D, 0x02, 0x01, 0x00 })]                   // a probe with more in it
    [InlineData(new byte[] { 0xAE, 0x4D, 0x01, 0x02, 0x02, 1, 0, 0, 0, 0xFF })] // a piece past the last
    [InlineData(new byte[] { 0xAE, 0x4D, 0x01, 0x00, 0x02, 1, 0, 0, 0, 0xFF })] // a first piece that is not full
    [InlineData(new byte[] { 0xAE, 0x4D, 0x01, 0x00, 0x00, 1, 0, 0, 0, 0xFF })] // a packet of no pieces
    public void Anything_that_is_not_ours_is_not_read(byte[] datagram) =>
        Assert.False(MediaDatagram.TryRead(datagram, out _));

    [Fact]
    public void A_packet_too_large_for_datagrams_is_not_split()
    {
        Assert.Throws<ArgumentException>(() => MediaDatagram.Chunks(1, new byte[MediaDatagram.LargestPacket + 1]));
        Assert.Throws<ArgumentException>(() => MediaDatagram.Chunks(1, []));
    }

    // ── putting packets back together ────────────────────────────────────────

    private static List<(MediaDatagramRead Read, byte[] Chunk)> Read(uint message, byte[] packet) =>
        MediaDatagram.Chunks(message, packet).Select(c =>
        {
            Assert.True(MediaDatagram.TryRead(c, out var read));
            return (read, c);
        }).ToList();

    /// <summary>A picture missing a piece is let go once it is too old to be worth finishing; it is never asked for again.</summary>
    [Fact]
    public void A_packet_missing_a_piece_is_let_go_once_it_is_too_old()
    {
        var reassembly = new MediaReassembly(keep: TimeSpan.FromMilliseconds(500));
        var first = Read(1, Bytes(MediaDatagram.ChunkBytes * 3));
        Assert.Null(reassembly.Add(first[0].Read, first[0].Chunk, nowMs: 0));
        Assert.Null(reassembly.Add(first[2].Read, first[2].Chunk, nowMs: 0));

        var second = Read(2, Bytes(MediaDatagram.ChunkBytes * 2, seed: 2));
        Assert.Null(reassembly.Add(second[0].Read, second[0].Chunk, nowMs: 600));

        Assert.Equal(1, reassembly.LetGo);
        Assert.Equal(1, reassembly.Pending);
        Assert.Null(reassembly.Add(first[1].Read, first[1].Chunk, nowMs: 601));   // too late: a new, unfinished one
    }

    [Fact]
    public void The_oldest_unfinished_packet_goes_first_when_too_many_are_held()
    {
        var reassembly = new MediaReassembly(mostPending: 2);
        for (uint m = 1; m <= 3; m++)
        {
            var pieces = Read(m, Bytes(MediaDatagram.ChunkBytes * 2, seed: (int)m));
            reassembly.Add(pieces[0].Read, pieces[0].Chunk, nowMs: m);
        }

        Assert.Equal(1, reassembly.LetGo);
        Assert.Equal(2, reassembly.Pending);
    }

    [Fact]
    public void A_piece_that_arrives_twice_counts_once()
    {
        var packet = Bytes(MediaDatagram.ChunkBytes + 10);
        var pieces = Read(5, packet);
        var reassembly = new MediaReassembly();

        Assert.Null(reassembly.Add(pieces[0].Read, pieces[0].Chunk, nowMs: 0));
        Assert.Null(reassembly.Add(pieces[0].Read, pieces[0].Chunk, nowMs: 0));
        Assert.Equal(packet, reassembly.Add(pieces[1].Read, pieces[1].Chunk, nowMs: 0));
        Assert.Equal(0, reassembly.Pending);
    }

    // ── two phones on this computer's own loopback ───────────────────────────

    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan Within = TimeSpan.FromMilliseconds(400);

    private static MediaDatagramChannel Phone() =>
        new(0, probeEvery: Every, heardWithin: Within, listenOn: IPAddress.Loopback);

    private static async Task Until(Func<bool> done, int withinMs = 5000)
    {
        var until = Environment.TickCount64 + withinMs;
        while (!done() && Environment.TickCount64 < until) await Task.Delay(20);
    }

    private static (MediaDatagramChannel A, MediaDatagramChannel B) Pair()
    {
        var a = Phone();
        var b = Phone();
        Assert.True(a.Open());
        Assert.True(b.Open());
        a.Add("B", new IPEndPoint(IPAddress.Loopback, b.Port));
        b.Add("A", new IPEndPoint(IPAddress.Loopback, a.Port));
        return (a, b);
    }

    [Fact]
    public async Task Two_phones_that_hear_each_other_send_speech_and_pictures_as_datagrams()
    {
        var (a, b) = Pair();
        using (a)
        using (b)
        {
            await Until(() => a.CanSend("B") && b.CanSend("A"));
            Assert.True(a.CanSend("B"), "A never heard that B hears it");
            Assert.True(b.CanSend("A"), "B never heard that A hears it");

            var arrived = new TaskCompletionSource<(string From, byte[] Packet)>(TaskCreationOptions.RunContinuationsAsynchronously);
            b.Received += (from, packet) => arrived.TrySetResult((from, packet));

            var picture = Bytes(30_000);
            Assert.True(a.Send("B", picture, speech: false));

            var (from, packet) = await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("A", from);
            Assert.Equal(picture, packet);
        }
    }

    /// <summary>A phone that never answers — an older build, a network that drops UDP — is sent nothing as datagrams.</summary>
    [Fact]
    public async Task A_phone_that_never_answers_is_sent_nothing_as_datagrams()
    {
        using var a = Phone();
        Assert.True(a.Open());
        a.Add("B", new IPEndPoint(IPAddress.Loopback, NobodyListens()));

        await Task.Delay(Within * 2);

        Assert.False(a.CanSend("B"));
        Assert.False(a.Send("B", Bytes(200), speech: true));
    }

    /// <summary>A phone that goes quiet over UDP is sent to over its connection again, without anything else having to notice.</summary>
    [Fact]
    public async Task A_phone_that_goes_quiet_is_sent_to_over_its_connection_again()
    {
        var (a, b) = Pair();
        using (a)
        {
            await Until(() => a.CanSend("B"));
            Assert.True(a.CanSend("B"));

            b.Dispose();
            await Until(() => !a.CanSend("B"));

            Assert.False(a.CanSend("B"));
        }
    }

    [Fact]
    public async Task A_phone_whose_link_ended_is_sent_nothing_as_datagrams()
    {
        var (a, b) = Pair();
        using (a)
        using (b)
        {
            await Until(() => a.CanSend("B"));
            a.Remove("B");

            Assert.False(a.CanSend("B"));
            Assert.False(a.Send("B", Bytes(200), speech: true));
        }
    }

    [Fact]
    public void A_packet_too_large_for_datagrams_is_left_for_the_connection()
    {
        using var a = Phone();
        Assert.True(a.Open());

        Assert.False(a.Send("B", new byte[MediaDatagram.LargestPacket + 1], speech: false));
    }

    /// <summary>A port on loopback that nothing listens on: bound, then let go.</summary>
    private static int NobodyListens()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }
}
