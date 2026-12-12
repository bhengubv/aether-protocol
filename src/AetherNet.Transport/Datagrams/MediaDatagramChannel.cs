// SPDX-License-Identifier: MIT

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace AetherNet.Transport.Datagrams;

/// <summary>
/// A call's speech and pictures over UDP, beside the TCP connections a radio already holds to its peers.
/// </summary>
/// <remarks>
/// <para>
/// Media goes this way to a peer only once that peer has said, in a probe, that it hears this phone's datagrams, and
/// only for as long as it goes on saying so (<see cref="DefaultHeardWithin"/>). Until then — a peer on an older build,
/// a network that drops UDP, a firewall — the radio carries media over its TCP connection exactly as before. Each
/// phone probes each peer once a second, and a probe says whether this phone has heard that peer lately, so each
/// direction is proven separately.
/// </para>
/// <para>
/// A datagram is matched to its peer by the address it came from: the address of the peer's TCP connection, which is
/// how the radio knows where to send in the first place. What it carries is sealed above every radio, as over TCP.
/// </para>
/// <para>
/// Speech is marked as voice and pictures as video (DSCP EF and AF41) where the system lets an app say so, so Wi-Fi's
/// own queues send a syllable ahead of a picture as the radio's lanes do over TCP.
/// </para>
/// </remarks>
public sealed class MediaDatagramChannel : IDisposable
{
    /// <summary>How often each peer is probed.</summary>
    public static readonly TimeSpan DefaultProbeEvery = TimeSpan.FromSeconds(1);

    /// <summary>How recently a peer must have said it hears this phone for media to go to it this way.</summary>
    public static readonly TimeSpan DefaultHeardWithin = TimeSpan.FromSeconds(5);

    /// <summary>A peer that has never answered is probed this much less often after <see cref="QuietAfter"/>.</summary>
    private const int QuietProbeEvery = 5;

    /// <summary>How long a peer that has never answered is probed at the full rate: one on an older build never will.</summary>
    private static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(30);

    /// <summary>DSCP Expedited Forwarding (46) and AF41 (34), as the TOS byte: Wi-Fi's voice and video queues.</summary>
    private const int SpeechTos = 0xB8, PictureTos = 0x88;

    private readonly int _port;
    private readonly IPAddress? _listenOn;
    private readonly Action<string>? _say;
    private readonly Func<long> _nowMs;
    private readonly long _probeEveryMs;
    private readonly long _heardWithinMs;
    private readonly ConcurrentDictionary<string, Peer> _peers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Peer> _byAddress = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private Socket? _socket;
    private int _disposed;

    /// <summary>One peer: where to send, what it said last, and its packets being put back together.</summary>
    private sealed class Peer(string name, IPEndPoint to, Socket? sendVia, long addedMs)
    {
        public readonly string Name = name;
        public readonly IPEndPoint To = to;
        public readonly Socket? SendVia = sendVia;
        public readonly long AddedMs = addedMs;
        public readonly MediaReassembly Reassembly = new();
        public long HeardMs = long.MinValue / 2;
        public long TheyHeardMeMs = long.MinValue / 2;
        public bool Answered;
        public bool SaidCanSend;
        public long Message;
        public long Sent;
        public long Received;
        public long Probes;
    }

    /// <param name="port">The port to listen on, and the one peers send to: both phones work it out the same way.</param>
    /// <param name="say">Where to say what it is doing — the radio's own log.</param>
    /// <param name="probeEvery">How often each peer is probed; <see cref="DefaultProbeEvery"/> unless a test says otherwise.</param>
    /// <param name="heardWithin">How recent a peer's word must be; <see cref="DefaultHeardWithin"/> unless a test says otherwise.</param>
    /// <param name="nowMs">The clock, in milliseconds; the system's unless a test says otherwise.</param>
    /// <param name="listenOn">
    ///   The address to listen on: every network the device is on unless a test keeps it to this computer's own loopback.
    /// </param>
    public MediaDatagramChannel(int port, Action<string>? say = null,
        TimeSpan? probeEvery = null, TimeSpan? heardWithin = null, Func<long>? nowMs = null, IPAddress? listenOn = null)
    {
        _listenOn = listenOn;
        _port = port;
        _say = say;
        _nowMs = nowMs ?? (() => Environment.TickCount64);
        _probeEveryMs = (long)(probeEvery ?? DefaultProbeEvery).TotalMilliseconds;
        _heardWithinMs = (long)(heardWithin ?? DefaultHeardWithin).TotalMilliseconds;
    }

    /// <summary>The port it listens on, once open: the one asked for.</summary>
    public int Port => (_socket?.LocalEndPoint as IPEndPoint)?.Port ?? _port;

    /// <summary>Whether it is listening.</summary>
    public bool IsOpen => _socket is not null;

    /// <summary>A whole packet from a peer, as a TCP connection would have handed it over.</summary>
    public event Action<string, byte[]>? Received;

    /// <summary>
    /// Listen on the port. False when it cannot — the port is taken, the system refuses — and then media simply stays
    /// on the radio's TCP connections.
    /// </summary>
    public bool Open()
    {
        if (Volatile.Read(ref _disposed) != 0) return false;
        if (_socket is not null) return true;

        Socket? socket;
        string? why;
        if (_listenOn is { } only)
        {
            socket = Bind(() => new Socket(only.AddressFamily, SocketType.Dgram, ProtocolType.Udp), new IPEndPoint(only, _port), out why);
        }
        else
        {
            socket = Bind(() => new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true },
                new IPEndPoint(IPAddress.IPv6Any, _port), out why);

            // No IPv6 on this device: IPv4 is enough for the networks that have no IPv6.
            socket ??= Bind(() => new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp),
                new IPEndPoint(IPAddress.Any, _port), out why);
        }

        if (socket is null)
        {
            Say($"could not listen for speech and pictures on UDP {_port} ({why}); they stay on TCP");
            return false;
        }

        // A keyframe arrives as a burst of datagrams; room for a few of them, read off as fast as they come.
        try { socket.ReceiveBufferSize = 1 << 20; } catch (Exception) { /* the system's own size will do */ }

        if (Interlocked.CompareExchange(ref _socket, socket, null) is not null)
        {
            socket.Dispose();
            return true;
        }

        _ = Task.Run(() => ReceiveAsync(socket, _stop.Token));
        _ = Task.Run(() => ProbeAsync(_stop.Token));
        Say($"listening for speech and pictures on UDP {Port}");
        return true;
    }

    /// <summary>A socket made and bound, or null with why not; one that will not bind is closed, never left open.</summary>
    private static Socket? Bind(Func<Socket> make, IPEndPoint at, out string? why)
    {
        Socket? socket = null;
        try
        {
            socket = make();
            socket.Bind(at);
            why = null;
            return socket;
        }
        catch (Exception ex)
        {
            socket?.Dispose();
            why = ex.Message;
            return null;
        }
    }

    /// <summary>
    /// A peer's link is up: probe it, and take its datagrams. Replaces anything said before about the same peer.
    /// </summary>
    /// <param name="peer">The name the radio knows the peer by, the one its TCP frames arrive under.</param>
    /// <param name="to">The peer's address on the link, and the port it listens on.</param>
    /// <param name="sendVia">
    ///   A socket of the radio's own to send from — one bound to the network the link is on — or null to send from the
    ///   listening socket. Owned from here on: closed when the peer goes.
    /// </param>
    public void Add(string peer, IPEndPoint to, Socket? sendVia = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(peer);
        ArgumentNullException.ThrowIfNull(to);
        if (_socket is null || Volatile.Read(ref _disposed) != 0)
        {
            sendVia?.Dispose();
            return;
        }

        var address = to.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(to.Address.MapToIPv4(), to.Port) : to;
        var added = new Peer(peer, address, sendVia, _nowMs());
        if (_peers.TryGetValue(peer, out var before)) Forget(before, "its link was replaced");
        _peers[peer] = added;
        _byAddress[Key(address.Address)] = added;
        Probe(added, _nowMs());
    }

    /// <summary>A peer's link has ended: no more datagrams to or from it.</summary>
    public void Remove(string peer)
    {
        if (_peers.TryRemove(peer, out var gone)) Forget(gone, "its link ended");
    }

    /// <summary>Whether a peer has lately said it hears this phone's datagrams, so media to it may go this way.</summary>
    public bool CanSend(string peer) => _peers.TryGetValue(peer, out var p) && CanSend(p, _nowMs());

    private bool CanSend(Peer peer, long nowMs) => nowMs - Volatile.Read(ref peer.TheyHeardMeMs) <= _heardWithinMs;

    /// <summary>
    /// Send one packet of speech or picture to a peer as datagrams. False when it cannot go this way — the peer has not
    /// said it hears this phone, the packet is too large, the send failed — and the radio sends it over TCP instead.
    /// </summary>
    public bool Send(string peer, byte[] packet, bool speech)
    {
        if (packet is not { Length: > 0 and <= MediaDatagram.LargestPacket}) return false;
        if (!_peers.TryGetValue(peer, out var p) || !CanSend(p, _nowMs())) return false;

        var message = unchecked((uint)Interlocked.Increment(ref p.Message));
        try
        {
            foreach (var datagram in MediaDatagram.Chunks(message, packet))
                SendDatagram(p, datagram, speech ? SpeechTos : PictureTos);
        }
        catch (Exception ex)
        {
            Say($"could not send to {p.Name} over UDP ({ex.Message}); this one goes over TCP");
            return false;
        }

        var sent = Interlocked.Increment(ref p.Sent);
        if (sent <= 3 || sent % 100 == 0) Say($"▶ udp packet {sent} to {p.Name}, {packet.Length}B");
        return true;
    }

    private void SendDatagram(Peer peer, byte[] datagram, int tos)
    {
        var socket = peer.SendVia ?? _socket ?? throw new ObjectDisposedException(nameof(MediaDatagramChannel));

        // The listening socket serves every peer that has no socket of its own, and the mark is the socket's: set and
        // sent together.
        lock (peer.SendVia is null ? _sharedSending : peer)
        {
            Mark(socket, peer.To, tos);
            socket.SendTo(datagram, SocketFlags.None, peer.To);
        }
    }

    private readonly object _sharedSending = new();

    /// <summary>
    /// Mark what goes next as voice or video, so Wi-Fi's own queues order it. Only where the system takes it from an app
    /// — Android and Linux; Windows ignores a mark without a policy of its own — and never at the cost of the send.
    /// </summary>
    private static void Mark(Socket socket, IPEndPoint to, int tos)
    {
        if (!(OperatingSystem.IsAndroid() || OperatingSystem.IsLinux())) return;

        try
        {
            if (to.AddressFamily == AddressFamily.InterNetworkV6)
                socket.SetSocketOption(SocketOptionLevel.IPv6, (SocketOptionName)67 /* IPV6_TCLASS */, tos);
            else
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, tos);
        }
        catch (Exception)
        {
            // Unmarked, it still goes; it only waits its turn behind everything else.
        }
    }

    private async Task ProbeAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(10, _probeEveryMs)));
        try
        {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                var now = _nowMs();
                foreach (var peer in _peers.Values) Probe(peer, now);
            }
        }
        catch (OperationCanceledException)
        {
            // Closed.
        }
    }

    private void Probe(Peer peer, long nowMs)
    {
        // A peer that has never answered — an older build, a network that drops UDP — is asked less often after a while.
        var probe = Interlocked.Increment(ref peer.Probes);
        if (!peer.Answered && nowMs - peer.AddedMs > (long)QuietAfter.TotalMilliseconds && probe % QuietProbeEvery != 0) return;

        var heardThem = nowMs - Volatile.Read(ref peer.HeardMs) <= _heardWithinMs;
        try { SendDatagram(peer, MediaDatagram.Probe(heardThem), 0); }
        catch (Exception)
        {
            // Unreachable for now; the next probe tries again, and media stays on TCP meanwhile.
        }

        SayIfChanged(peer, nowMs);
    }

    private void SayIfChanged(Peer peer, long nowMs)
    {
        var can = CanSend(peer, nowMs);
        if (can == peer.SaidCanSend) return;
        peer.SaidCanSend = can;
        Say(can
            ? $"speech and pictures to {peer.Name} go over UDP now: it hears this phone's datagrams"
            : $"speech and pictures to {peer.Name} are back on TCP: no word from it over UDP for {_heardWithinMs / 1000} s");
    }

    private async Task ReceiveAsync(Socket socket, CancellationToken stop)
    {
        var buffer = new byte[64 * 1024];
        EndPoint any = socket.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPEndPoint(IPAddress.IPv6Any, 0)
            : new IPEndPoint(IPAddress.Any, 0);

        while (!stop.IsCancellationRequested)
        {
            SocketReceiveFromResult got;
            try
            {
                got = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
            {
                // A probe to a peer that is not listening comes back as this on some systems; nothing was lost here.
                continue;
            }
            catch (Exception ex)
            {
                if (!stop.IsCancellationRequested) Say($"stopped listening for speech and pictures: {ex.Message}");
                return;
            }

            if (got.RemoteEndPoint is not IPEndPoint from) continue;
            if (!_byAddress.TryGetValue(Key(from.Address), out var peer)) continue;   // not one of this radio's peers

            var datagram = buffer.AsSpan(0, got.ReceivedBytes);
            if (!MediaDatagram.TryRead(datagram, out var read)) continue;

            var now = _nowMs();
            Volatile.Write(ref peer.HeardMs, now);
            peer.Answered = true;

            if (read.IsProbe)
            {
                if (read.HeardYou) Volatile.Write(ref peer.TheyHeardMeMs, now);
                SayIfChanged(peer, now);
                continue;
            }

            if (peer.Reassembly.Add(read, datagram, now) is not { } packet) continue;

            var count = Interlocked.Increment(ref peer.Received);
            if (count <= 3 || count % 100 == 0) Say($"◀ udp packet {count} from {peer.Name}, {packet.Length}B");

            try { Received?.Invoke(peer.Name, packet); }
            catch (Exception ex) { Say($"a packet from {peer.Name} over UDP could not be handed on: {ex.Message}"); }
        }
    }

    private void Forget(Peer peer, string why)
    {
        _byAddress.TryRemove(KeyValuePair.Create(Key(peer.To.Address), peer));
        try { peer.SendVia?.Dispose(); } catch (Exception) { /* already closed */ }

        if (peer.SaidCanSend)
        {
            peer.SaidCanSend = false;
            Say($"speech and pictures to {peer.Name} no longer go over UDP: {why}");
        }

        if (peer.Reassembly.LetGo > 0)
            Say($"{peer.Reassembly.LetGo} packets from {peer.Name} over UDP were let go unfinished, a piece never came");
    }

    /// <summary>An address as a key: an IPv4 address seen through a dual-stack socket is the IPv4 address it is.</summary>
    private static string Key(IPAddress address) =>
        (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    private void Say(string what) => _say?.Invoke(what);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _stop.Cancel(); } catch (Exception) { /* already */ }
        foreach (var peer in _peers.Values) { try { peer.SendVia?.Dispose(); } catch (Exception) { } }
        _peers.Clear();
        _byAddress.Clear();
        try { Interlocked.Exchange(ref _socket, null)?.Dispose(); } catch (Exception) { /* already closed */ }
        _stop.Dispose();
    }
}
