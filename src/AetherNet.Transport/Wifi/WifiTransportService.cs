// SPDX-License-Identifier: MIT

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AetherNet.Transport.Abstractions;

namespace AetherNet.Transport.Wifi;

/// <summary>
/// Two phones already on the same Wi-Fi, talking straight to each other across it.
///
/// <para>
/// <b>Why this exists.</b> Wi-Fi Direct builds a network from nothing, which is the right answer in a
/// field and a slow, fragile answer in a kitchen where both phones are already three metres from the
/// same access point. Refusing to use a network that is already up, already fast and already carrying
/// both handsets is not principle, it is waste — and it left two phones in the same room unable to
/// reach each other for an afternoon.
/// </para>
///
/// <para>
/// <b>What it costs.</b> The router sees that two devices on it are exchanging bytes, how many and
/// when. It never sees what: everything crossing this is sealed above it, exactly as it is over every
/// other radio. So the difference against Wi-Fi Direct is metadata and a dependency on somebody
/// else's box, not secrecy — worth having as one option among several rather than as the only way
/// out, which is why it sits beside the others rather than replacing them.
/// </para>
///
/// <para>
/// <b>How the two find each other.</b> Not by scanning, and not by asking anything on the network.
/// Both phones already know where to meet — see <c>Meeting</c> — so the rendezvous
/// becomes a multicast group, a port and a token, and the only devices that can compute any of it are
/// the two that were handed each other's tags. Everything else on the LAN hears an opaque datagram
/// addressed to nobody it knows and drops it.
/// </para>
///
/// <para>
/// One of the pair opens a socket and waits; the other dials it. Which one is decided before either
/// touches the network, so there is no race and no negotiation.
/// </para>
/// </summary>
public sealed class WifiTransportService : ITransportService, IMediaDatagrams, IDisposable
{
    /// <summary>The multicast group announcements go to.</summary>
    /// <remarks>
    /// Administratively scoped — 239.0.0.0/8 is the block reserved for private use, so this never
    /// leaves the local network even where multicast routing is switched on.
    /// </remarks>
    private const string Group = "239.7.7.7";

    /// <summary>How often the waiting side says where it is.</summary>
    /// <remarks>
    /// A phone that joins the network later has to be able to find one that was already there, so this
    /// repeats rather than announcing once. Two seconds is cheap — one small datagram — and it is also
    /// how long somebody waits after walking into a room.
    /// </remarks>
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(2);

    /// <summary>The largest frame this will read from a peer.</summary>
    /// <remarks>
    /// A length prefix arriving from the network is a claim, not a fact. Without a ceiling, one peer
    /// saying "two gigabytes follow" is an allocation this process makes on their say-so.
    /// </remarks>
    private const int LargestFrame = 4 * 1024 * 1024;

    /// <summary>How long whoever connects has to say who they are before they are turned away.</summary>
    /// <remarks>
    /// The meeting port is open to the whole network, so anything can connect to it — a port scan, a
    /// debugging tool hunting for its own port, a device that simply tries everything. A peer says its
    /// name the instant the socket opens; anything still silent after this is not one.
    /// </remarks>
    private static readonly TimeSpan HelloWithin = TimeSpan.FromSeconds(10);

    /// <summary>The longest name a peer can give. A tag is a dozen characters; this is generous.</summary>
    private const int LongestHello = 256;

    private readonly string _localUhid;
    private readonly ConcurrentDictionary<string, Link> _peers = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    /// <summary>
    /// Every rendezvous this phone is keeping, one per peer it has been asked to meet.
    /// </summary>
    /// <remarks>
    /// This was a single <c>_keeping</c> string and one listener, so the phone could meet only ONE peer
    /// on the network at a time — whichever the bring-up loop last named. Two phones on the same Wi-Fi
    /// then could not reach each other whenever some third, absent contact happened to be the one chosen
    /// to meet, and everything waited on a link that was never going to form. Each pair derives its own
    /// rendezvous, so each gets its own entry: the waiter opens a listener for it, the dialer scans for
    /// it, and being asked again for one already kept costs nothing.
    /// </remarks>
    private readonly ConcurrentDictionary<string, Meet> _meetings = new(StringComparer.Ordinal);

    /// <summary>One rendezvous being kept — its own cancellation, listener, and whether it is linked.</summary>
    private sealed class Meet : IDisposable
    {
        public required string Key { get; init; }

        /// <summary>Linked to the transport's own stop, so cancelling either ends this meeting's work.</summary>
        public required CancellationTokenSource Stop { get; init; }

        public TcpListener? Listener;

        /// <summary>True once the peer for this rendezvous is linked, so the dialer stops sweeping.</summary>
        public volatile bool Connected;

        /// <summary>
        /// 1 while one outbound connection for this rendezvous is being tried or is up. The dialer looks two
        /// ways at once — the waiter's announcement and a sweep of the network — and both can land in the
        /// same moment; this lets exactly one through, so a pair never ends up holding two connections.
        /// </summary>
        private int _dialling;

        public bool TryDial() => Interlocked.CompareExchange(ref _dialling, 1, 0) == 0;

        /// <summary>That connection was not the peer after all — let the next one through.</summary>
        public void DialFailed() => Volatile.Write(ref _dialling, 0);

        public bool Dialling => Volatile.Read(ref _dialling) == 1;

        /// <summary>
        /// The pair's speech and pictures as datagrams, on the same port number the pair worked out for its connection
        /// (UDP beside TCP): opened when the link is up, closed with the meeting.
        /// </summary>
        public AetherNet.Transport.Datagrams.MediaDatagramChannel? Media;

        public void Dispose()
        {
            try { Stop.Cancel(); } catch (Exception) { }
            try { Listener?.Stop(); } catch (Exception) { }
            try { Media?.Dispose(); } catch (Exception) { }
            try { Stop.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>Each linked peer's datagram channel, to send its speech and pictures by (<see cref="IMediaDatagrams"/>).</summary>
    private readonly ConcurrentDictionary<string, AetherNet.Transport.Datagrams.MediaDatagramChannel> _media =
        new(StringComparer.Ordinal);

    /// <inheritdoc />
    public bool CanSendMedia(string peer) => _media.TryGetValue(peer, out var media) && media.CanSend(peer);

    /// <inheritdoc />
    public bool SendMedia(string peer, byte[] packet, bool speech) =>
        _media.TryGetValue(peer, out var media) && media.Send(peer, packet, speech);

    /// <summary>
    /// The peer's link is up: carry its speech and pictures as datagrams too, once it shows it hears them. On the meeting's
    /// own port number, which both phones worked out, to the address its connection came from.
    /// </summary>
    private void CarryMedia(Meet meet, string peer, TcpClient client)
    {
        if ((client.Client.RemoteEndPoint as IPEndPoint)?.Address is not { } them) return;

        var media = meet.Media;
        if (media is null)
        {
            media = new AetherNet.Transport.Datagrams.MediaDatagramChannel(PortFor(meet.Key), Say);
            if (!media.Open())
            {
                media.Dispose();
                return;
            }

            media.Received += (from, packet) => DataReceived?.Invoke(from, packet);
            meet.Media = media;
        }

        media.Add(peer, new IPEndPoint(them, media.Port));
        _media[peer] = media;
    }

    /// <summary>One live connection to a peer, and a gate so two sends never interleave on it.</summary>
    /// <remarks>
    /// A frame goes out as a length and then its bytes, in separate writes. Two sends at once could put one
    /// frame's length in front of the other's bytes, and the far side would read nonsense as a length and
    /// hang up — so sends on one connection take turns.
    /// </remarks>
    private sealed class Link(TcpClient client)
    {
        public TcpClient Client { get; } = client;

        public SemaphoreSlim Sending { get; } = new(1, 1);

        /// <summary>Why this side closed it, when it did — for the line that says the link ended.</summary>
        public string? ClosedBecause { get; private set; }

        public bool IsUp => Client.Connected;

        public void Close(string why)
        {
            ClosedBecause ??= why;
            try { Client.Dispose(); } catch (Exception) { }
        }
    }

    /// <param name="localUhid">This node's wire address, sent so the far side knows who arrived.</param>
    public WifiTransportService(string localUhid) =>
        _localUhid = localUhid ?? throw new ArgumentNullException(nameof(localUhid));

    /// <inheritdoc />
    public string Name => "Wi-Fi";

    /// <inheritdoc />
    /// <remarks>
    /// True when this device is on a network with an address other than loopback. It deliberately does
    /// not ask whether there is internet: this carries traffic between two phones on the same access
    /// point, and a router with its uplink unplugged does that perfectly well.
    /// </remarks>
    public bool IsAvailable => !_disposed && LocalAddress() is not null;

    /// <inheritdoc />
    /// <remarks>
    /// Deliberately below Wi-Fi Direct's. Both are fast enough for anything this app carries, and when
    /// two phones have both, the one with no third party in it should win.
    /// </remarks>
    public long MaxBandwidthBps => 100_000_000;

    /// <inheritdoc />
    public int MaxRangeMeters => 50;

    /// <inheritdoc />
    /// <remarks>Cheapest radio on the phone: the Wi-Fi is already associated and already awake.</remarks>
    public int PowerCostRelative => 1;

    /// <inheritdoc />
    public int MaxConcurrentPeers => 16;

    /// <inheritdoc />
    public event Action<string, byte[]>? DataReceived;

    /// <summary>Running commentary, for the radio log.</summary>
    public event Action<string>? Status;

    /// <summary>Raised with a peer's wire address once a connection is up.</summary>
    public event Action<string>? PeerLinked;

    /// <inheritdoc />
    public bool IsConnected(string peerUhid) =>
        _peers.TryGetValue(peerUhid, out var link) && link.IsUp;

    /// <inheritdoc />
    public IReadOnlyCollection<string> ConnectedPeers => new List<string>(_peers.Keys);

    /// <summary>
    /// Meet somebody at a place you both worked out.
    /// </summary>
    /// <param name="rendezvous">
    ///   What both phones derived from their two tags. Only they can compute it, so only they can find
    ///   each other here — nothing is broadcast that anyone else could answer.
    /// </param>
    /// <param name="iStart">
    ///   Whether this phone waits and the other dials, or the other way round. Decided before either
    ///   touches the network, so there is nothing to race over.
    /// </param>
    public async Task MeetAsync(string rendezvous, bool iStart, CancellationToken cancellationToken = default)
    {
        if (_disposed || string.IsNullOrWhiteSpace(rendezvous)) return;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Already keeping this one. Asked again is the ordinary case, not an event.
            if (_meetings.ContainsKey(rendezvous)) return;

            Say($"asked to meet at {rendezvous[..6]}… — {(iStart ? "waiting" : "looking")}");
            if (LocalAddress() is not { } me) { Say("no network on this phone"); return; }

            var meet = new Meet
            {
                Key = rendezvous,
                Stop = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token),
            };
            if (!_meetings.TryAdd(rendezvous, meet)) { meet.Dispose(); return; }

            var token = meet.Stop.Token;
            var port = PortFor(rendezvous);

            if (iStart) Wait(meet, me, rendezvous, port, token);
            else Listen(meet, rendezvous, port, token);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Forget a rendezvous, so the next bring-up pass sets it up fresh rather than skipping it.</summary>
    private void Drop(Meet meet)
    {
        _meetings.TryRemove(meet.Key, out _);
        meet.Dispose();
    }

    // ─── The side that waits ─────────────────────────────────────────────────────

    /// <summary>Open a socket, then say where it is until somebody turns up.</summary>
    private void Wait(Meet meet, IPAddress me, string rendezvous, int port, CancellationToken token)
    {
        try
        {
            meet.Listener = new TcpListener(IPAddress.Any, port);
            meet.Listener.Start();
        }
        catch (Exception ex)
        {
            // Nothing to hand a peer if the socket will not open — forget this rendezvous so the next
            // pass tries it cleanly rather than believing it is already kept.
            Say($"could not wait on {port}: {ex.Message}");
            Drop(meet);
            return;
        }

        Say($"waiting on {me}:{port}");
        var listener = meet.Listener;
        _ = Task.Run(() => AcceptAsync(meet, listener, token));
        _ = Task.Run(() => AnnounceAsync(me, rendezvous, port, token));
    }

    private async Task AcceptAsync(Meet meet, TcpListener listener, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(stopping).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client, meet, outbound: false, stopping));   // ServeAsync owns and disposes it
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Say($"stopped accepting: {ex.Message}"); return; }
        }
    }

    /// <summary>
    /// Say where the socket is, over and over.
    /// </summary>
    /// <remarks>
    /// The datagram carries the rendezvous and nothing else identifying. A device that cannot compute
    /// that value has no idea what it just heard or who it was for, which is the point: nothing here
    /// is discoverable by anybody who was not handed both tags.
    /// </remarks>
    private async Task AnnounceAsync(IPAddress me, string rendezvous, int port, CancellationToken stopping)
    {
        UdpClient? announcer = null;
        try
        {
            announcer = new UdpClient(AddressFamily.InterNetwork);
            announcer.JoinMulticastGroup(IPAddress.Parse(Group), me);
            // And send from it: with more than one network (a computer's virtual switch, an unplugged cable that gave
            // itself an address) the system's own pick for multicast is often not the one the peer is on.
            announcer.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, me.GetAddressBytes());

            var to = new IPEndPoint(IPAddress.Parse(Group), PortFor(rendezvous + "-say"));
            var said = Encoding.UTF8.GetBytes($"{OnTheAirNames.WifiAnnouncement} {rendezvous} {me} {port}");

            while (!stopping.IsCancellationRequested)
            {
                await announcer.SendAsync(said, said.Length, to).ConfigureAwait(false);
                await Task.Delay(Beat, stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Say($"could not announce: {ex.Message}"); }
        finally { announcer?.Dispose(); }
    }

    // ─── The side that dials ─────────────────────────────────────────────────────

    /// <summary>Find the waiter — two ways at once — then go there.</summary>
    /// <remarks>
    /// <see cref="HearAsync"/> waits for the waiter's multicast announce: the clean way, when the
    /// network passes multicast between its clients. Most do not — and that silence was the whole reason
    /// two phones on the same Wi-Fi could not find each other and dropped to Bluetooth. So
    /// <see cref="ScanAsync"/> runs beside it and finds the waiter by trying its one deterministic port
    /// on every address on this network, over plain unicast, which routers do not block. Whichever
    /// connects first wins; both stop the instant a peer is linked.
    /// </remarks>
    private void Listen(Meet meet, string rendezvous, int port, CancellationToken token)
    {
        _ = Task.Run(() => HearAsync(meet, rendezvous, port, token));
        _ = Task.Run(() => ScanAsync(meet, port, token));
    }

    /// <summary>How many addresses to probe at once — a /24 sweep, quick, without a connect storm.</summary>
    private const int ScanAtOnce = 32;

    /// <summary>How long to wait on one address before giving up on it — a closed port refuses far faster.</summary>
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How long between full sweeps, while nobody has turned up yet.</summary>
    private static readonly TimeSpan ScanEvery = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Find the waiter by trying its deterministic port on every address on this /24, over unicast.
    /// </summary>
    /// <remarks>
    /// The fallback for a network that drops multicast between clients. Unicast is not blocked — a phone
    /// can already reach the other by address — and the port both sides computed from the same rendezvous
    /// is the only thing shared, so the one thing missing is the waiter's ADDRESS, and this simply tries
    /// them all. A closed port refuses at once; only the waiter, listening on this exact port, accepts
    /// and trades names, and the layer above opens nothing it cannot verify — so a wrong host cannot be
    /// taken for the peer. Bounded to one /24, a short timeout each, a handful at a time, and it stops
    /// the instant a peer links.
    /// </remarks>
    private async Task ScanAsync(Meet meet, int port, CancellationToken stopping)
    {
        if (LocalAddress() is not { } me) return;
        var octets = me.GetAddressBytes();
        if (octets.Length != 4) return;   // IPv4 only

        Say("also looking across the network, in case it drops multicast");

        while (!stopping.IsCancellationRequested && !meet.Connected)
        {
            using var crowd = new SemaphoreSlim(ScanAtOnce);
            var tries = new List<Task>();

            // Stops early while a connection is already being tried: it is either the peer, and the sweep is
            // over, or it is not, and the next sweep picks up where this one left off.
            for (var host = 1; host <= 254 && !meet.Connected && !meet.Dialling; host++)
            {
                if (host == octets[3]) continue;   // not this phone itself

                var them = new IPAddress([octets[0], octets[1], octets[2], (byte)host]);
                await crowd.WaitAsync(stopping).ConfigureAwait(false);
                tries.Add(Task.Run(async () =>
                {
                    try { if (!meet.Connected && !meet.Dialling) await ProbeAsync(meet, them, port, stopping).ConfigureAwait(false); }
                    finally { crowd.Release(); }
                }, stopping));
            }

            try { await Task.WhenAll(tries).ConfigureAwait(false); } catch { /* individual failures are ordinary */ }

            if (meet.Connected) return;   // this peer linked — done sweeping for them
            try { await Task.Delay(ScanEvery, stopping).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Try one address, briefly. A connect that lands hands off to the ordinary link loop.</summary>
    private async Task ProbeAsync(Meet meet, IPAddress them, int port, CancellationToken stopping)
    {
        var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(ScanTimeout);
        try
        {
            await client.ConnectAsync(them, port, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();   // no listener there, or it did not answer in time — the ordinary case
            return;
        }

        // The announcement may have landed a connection in the same moment. One is all a pair needs.
        if (!meet.TryDial()) { client.Dispose(); return; }

        Say($"found them at {them}:{port}");
        _ = Task.Run(() => ServeAsync(client, meet, outbound: true, stopping));   // ServeAsync owns and disposes it
    }

    private async Task HearAsync(Meet meet, string rendezvous, int port, CancellationToken stopping)
    {
        UdpClient? ears = null;
        try
        {
            ears = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = false };
            ears.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            ears.Client.Bind(new IPEndPoint(IPAddress.Any, PortFor(rendezvous + "-say")));
            // Joined on the network the device is on — joined on the system's default, a computer with a virtual switch
            // listened there and never heard the phone on its Wi-Fi.
            if (LocalAddress() is { } me) ears.JoinMulticastGroup(IPAddress.Parse(Group), me);
            else ears.JoinMulticastGroup(IPAddress.Parse(Group));

            Say("listening for them on the network");

            while (!stopping.IsCancellationRequested && !meet.Connected)
            {
                var heard = await ears.ReceiveAsync(stopping).ConfigureAwait(false);
                var words = Encoding.UTF8.GetString(heard.Buffer).Split(' ');

                // Ours, and about this meeting. Anything else on the group is somebody else's business.
                if (words.Length != 4 || words[0] != OnTheAirNames.WifiAnnouncement) continue;
                if (!string.Equals(words[1], rendezvous, StringComparison.Ordinal)) continue;
                if (!IPAddress.TryParse(words[2], out var them)) continue;
                if (!int.TryParse(words[3], out var theirPort)) continue;
                if (meet.Dialling) continue;   // the sweep already has a connection going

                if (await DialAsync(meet, them, theirPort, stopping).ConfigureAwait(false)) return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Say($"could not listen: {ex.Message}"); }
        finally { ears?.Dispose(); }
    }

    private async Task<bool> DialAsync(Meet meet, IPAddress them, int port, CancellationToken stopping)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(them, port, stopping).ConfigureAwait(false);

            // The sweep may have landed a connection in the same moment. One is all a pair needs.
            if (!meet.TryDial()) { client.Dispose(); return false; }

            Say($"connected to {them}:{port}");
            _ = Task.Run(() => ServeAsync(client, meet, outbound: true, stopping));   // ServeAsync owns and disposes it
            return true;
        }
        catch (OperationCanceledException) { client.Dispose(); return false; }
        catch (Exception ex)
        {
            client.Dispose();
            Say($"could not reach {them}: {ex.Message}");
            return false;
        }
    }

    // ─── Once there is a socket ──────────────────────────────────────────────────

    /// <summary>
    /// Say who we are, learn who they are, then carry frames until the socket closes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The address exchanged here is a claim about identity and is treated as one — it names the
    /// sender for the layer above, which checks signatures against a key it already holds. Nothing
    /// here grants anybody anything.
    /// </para>
    /// <para>
    /// Only the connection that IS the link can end the meeting. Whatever else connects to the port and
    /// leaves without a name is turned away and touches nothing. It used to take the meeting down with
    /// it, and the meeting's working link too: a debugging tool on this network sweeping ports for its own
    /// cut the P30's link to the Pixel once a minute, every minute, with nothing in the log to say why
    /// (2026-09-30).
    /// </para>
    /// </remarks>
    /// <param name="outbound">True when this side dialled, so a connection that is not the peer frees the dial.</param>
    private async Task ServeAsync(TcpClient client, Meet meet, bool outbound, CancellationToken stopping)
    {
        var from = Who(client);
        string? peer = null;
        Link? link = null;
        var ended = "they closed it";
        try
        {
            using (client)
            {
                var stream = client.GetStream();

                peer = await HelloAsync(stream, stopping).ConfigureAwait(false);
                if (peer is null)
                {
                    if (outbound) meet.DialFailed();
                    Say($"turned away {from} — it did not say who it is");
                    return;
                }

                link = new Link(client);
                var before = _peers.TryGetValue(peer, out var old) ? old : null;
                _peers[peer] = link;

                // A newer connection from the same person means the older one is dead to them. Close it, rather
                // than keep a socket nobody on the other end will ever read again.
                if (before is not null && !ReferenceEquals(before, link)) before.Close("they connected again");

                meet.Connected = true;   // this rendezvous is met — the dialer can stop sweeping
                Say($"linked with {peer}");
                CarryMedia(meet, peer, client);
                PeerLinked?.Invoke(peer);

                while (true)
                {
                    if (await ReadAsync(stream, stopping).ConfigureAwait(false) is not { } frame) return;
                    DataReceived?.Invoke(peer, frame);
                }
            }
        }
        catch (OperationCanceledException) { ended = "stopped"; }
        catch (Exception ex) { ended = ex.Message; }
        finally
        {
            // Only this connection's own entry: a newer connection from the same person may already have
            // replaced it, and then the link is not over at all.
            if (peer is not null && link is not null && _peers.TryRemove(KeyValuePair.Create(peer, link)))
            {
                Say($"link with {peer} ended — {link.ClosedBecause ?? ended}");

                // No connection, no datagrams: media to this peer waits for the next link, and its channel goes with the meeting.
                if (_media.TryRemove(peer, out var media)) media.Remove(peer);

                // This pair's link is over. Forget the rendezvous so the next bring-up pass sets it up again
                // rather than believing it is still kept — each pair is its own meeting, so dropping this one
                // leaves every other peer's meeting untouched.
                Drop(meet);
            }
        }
    }

    /// <summary>
    /// Say who we are and hear who they are. Null when whoever connected is not a peer: silent for
    /// <see cref="HelloWithin"/>, gone before answering, or answering with something that is not a name.
    /// </summary>
    private async Task<string?> HelloAsync(Stream stream, CancellationToken stopping)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        patience.CancelAfter(HelloWithin);
        try
        {
            await WriteAsync(stream, Encoding.UTF8.GetBytes(_localUhid), patience.Token).ConfigureAwait(false);

            var length = new byte[4];
            if (!await FillAsync(stream, length, patience.Token).ConfigureAwait(false)) return null;

            // An HTTP request, an adb handshake or a stray byte reads here as a length of millions.
            var size = BinaryPrimitives.ReadInt32BigEndian(length);
            if (size is <= 0 or > LongestHello) return null;

            var said = new byte[size];
            if (!await FillAsync(stream, said, patience.Token).ConfigureAwait(false)) return null;

            var name = Encoding.UTF8.GetString(said);
            foreach (var c in name)
                if (char.IsControl(c)) return null;

            return name;
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return null;   // said nothing in time
        }
        catch (IOException)
        {
            return null;   // hung up before answering
        }
    }

    /// <summary>The address a connection came from, for the log.</summary>
    private static string Who(TcpClient client)
    {
        try { return (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "somebody"; }
        catch (Exception) { return "somebody"; }
    }

    /// <inheritdoc />
    public async Task<bool> SendAsync(
        string peerUhid, byte[] data, CancellationToken cancellationToken = default)
    {
        if (!_peers.TryGetValue(peerUhid, out var link) || !link.IsUp) return false;

        // A frame the far side would refuse ends the link there; refusing it here leaves the link up and
        // lets the layer above try another radio.
        if (data is not { Length: > 0 and <= LargestFrame }) return false;

        try
        {
            await link.Sending.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        try
        {
            await WriteAsync(link.Client.GetStream(), data, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            // The socket has gone, or a frame went out half-written and nothing after it would read right.
            // Close it: the reading side then ends the link properly — forgets the peer and frees the
            // meeting for the next pass. Saying so beats reporting success for bytes nobody will read — the
            // layer above uses this to decide whether anything is ringing at the far end.
            link.Close($"a send failed: {ex.Message}");
            return false;
        }
        finally
        {
            link.Sending.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> SendStreamAsync(
        string peerUhid, Stream stream, CancellationToken cancellationToken = default)
    {
        using var held = new MemoryStream();
        await stream.CopyToAsync(held, cancellationToken).ConfigureAwait(false);

        return await SendAsync(peerUhid, held.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    // ─── Frames ──────────────────────────────────────────────────────────────────

    private static async Task WriteAsync(Stream stream, byte[] data, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);

        await stream.WriteAsync(length, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One frame, or null when the socket closed.</summary>
    /// <exception cref="InvalidDataException">The peer described a frame this will not take.</exception>
    private static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        if (!await FillAsync(stream, length, cancellationToken).ConfigureAwait(false)) return null;

        var size = BinaryPrimitives.ReadInt32BigEndian(length);
        if (size is <= 0 or > LargestFrame)
            throw new InvalidDataException($"they sent a frame of {size} bytes, which is not one of ours");

        var data = new byte[size];
        return await FillAsync(stream, data, cancellationToken).ConfigureAwait(false) ? data : null;
    }

    private static async Task<bool> FillAsync(
        Stream stream, byte[] into, CancellationToken cancellationToken)
    {
        var at = 0;
        while (at < into.Length)
        {
            var read = await stream
                .ReadAsync(into.AsMemory(at), cancellationToken)
                .ConfigureAwait(false);

            if (read == 0) return false;
            at += read;
        }

        return true;
    }

    // ─── Where on the network ────────────────────────────────────────────────────

    /// <summary>
    /// A port both phones work out from the rendezvous, so neither has to be told one.
    /// </summary>
    /// <remarks>
    /// Kept high, above everything a phone is likely to be running, and stable for a given pair so a
    /// reconnection lands in the same place.
    /// </remarks>
    private static int PortFor(string rendezvous)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(rendezvous));
        return 40000 + (BinaryPrimitives.ReadUInt16BigEndian(hash) % 20000);
    }

    /// <summary>
    /// This phone's address on the network it is actually on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The <b>access point's</b> network, not the peer-to-peer one. A phone in a Wi-Fi Direct group
    /// has two interfaces up at once, and taking whichever came first found <c>p2p0</c> — so this
    /// transport announced itself at 192.168.49.1, inside the very group it exists to be an
    /// alternative to. It still linked, which is what made it easy to miss: the whole point is to use
    /// the connection that is already there, and it was quietly riding the other radio instead.
    /// </para>
    /// <para>
    /// Android names those interfaces <c>p2p0</c> / <c>p2p-wlan0-…</c> and puts them on 192.168.49/24,
    /// so they are skipped by name and by range. Anything left is a real network this phone is on.
    /// </para>
    /// <para>
    /// A computer has more to skip. Taking the first network up found a Hyper-V switch (172.23.x) or an unplugged
    /// cable that had given itself an address (169.254.x) before the Wi-Fi (PC, 2026-10-03) — so it swept the wrong
    /// network for the phone, listened for it on the wrong one, and never found it. So: never a self-given 169.254
    /// address; a network with a way out of it (a gateway) before one without; a virtual adapter last. Where the
    /// system will not say what the gateway is — Android keeps the routing table from apps — that counts for nothing,
    /// and the first real network wins, as it always did.
    /// </para>
    /// </remarks>
    private static IPAddress? LocalAddress()
    {
        IPAddress? best = null;
        var bestScore = int.MinValue;
        try
        {
            foreach (var card in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (card.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                    continue;

                if (card.Name.Contains("p2p", StringComparison.OrdinalIgnoreCase)) continue;

                var properties = card.GetIPProperties();
                var score = (HasGateway(properties) ? 4 : 0) - (IsVirtual(card) ? 8 : 0);

                foreach (var address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(address.Address)) continue;
                    if (IsPeerToPeer(address.Address)) continue;
                    if (IsSelfGiven(address.Address)) continue;

                    // Ties keep the first, so a device with one real network gets exactly what it always got.
                    if (score > bestScore)
                    {
                        best = address.Address;
                        bestScore = score;
                    }

                    break;
                }
            }
        }
        catch (Exception)
        {
            // A phone that will not describe its own network is a phone with no usable one.
        }

        return best;
    }

    /// <summary>Whether this network has a way out of it — the one the device is actually on usually does.</summary>
    private static bool HasGateway(System.Net.NetworkInformation.IPInterfaceProperties properties)
    {
        try
        {
            foreach (var gateway in properties.GatewayAddresses)
            {
                if (gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any))
                    return true;
            }
        }
        catch (Exception)
        {
            // Android keeps the routing table from apps; not knowing is not a reason to prefer anything.
        }

        return false;
    }

    /// <summary>A virtual machine's switch or a VPN's adapter — not the room the person is in.</summary>
    private static bool IsVirtual(System.Net.NetworkInformation.NetworkInterface card)
    {
        try
        {
            if (card.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) return true;
            var description = card.Description ?? string.Empty;
            return description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                || description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                || description.Contains("VMware", StringComparison.OrdinalIgnoreCase)
                || description.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 169.254/16: the address a network card gives itself when nothing on its network answered — an unplugged
    /// cable, a switch with no router. Nobody is reached there.
    /// </summary>
    private static bool IsSelfGiven(IPAddress address)
    {
        var octets = address.GetAddressBytes();
        return octets is [169, 254, _, _];
    }

    /// <summary>Whether this address belongs to a Wi-Fi Direct group rather than a network.</summary>
    /// <remarks>
    /// 192.168.49/24 is what Android hands out inside a P2P group, on every device, always. Checked as
    /// well as the interface name because the name varies by vendor and the range does not.
    /// </remarks>
    private static bool IsPeerToPeer(IPAddress address)
    {
        var octets = address.GetAddressBytes();
        return octets is [192, 168, 49, _];
    }

    /// <summary>
    /// Says what it is doing, without saying its own name.
    /// </summary>
    /// <remarks>
    /// Whoever is listening knows which radio this is — the mesh puts the name on. Saying it here too
    /// produced "[Wi-Fi] [Wi-Fi] waiting on …", which is the sort of thing nobody fixes and everybody
    /// reads past.
    /// </remarks>
    private void Say(string what) => Status?.Invoke(what);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _stopping.Cancel();

        foreach (var link in _peers.Values) link.Close("stopped");
        _peers.Clear();
        _media.Clear();

        foreach (var meet in _meetings.Values) meet.Dispose();
        _meetings.Clear();

        _stopping.Dispose();
        _gate.Dispose();
    }
}
