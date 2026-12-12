// SPDX-License-Identifier: MIT
#if ANDROID
using AetherNet.Mesh;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using Android.Content;
using Android.Net;
using Android.Net.Wifi.Aware;
using Android.OS;
using Android.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherNet.Transport.Android;

/// <summary>
/// Wi-Fi Aware (NAN) — the radio this mesh actually wants.
///
/// <para>
/// Every other radio here has a shape the mesh has to work around. Wi-Fi Direct elects a group owner,
/// so the topology is decided by the radio rather than the routing layer, and forming a group can
/// drop the phone's existing internet. BLE is always on and carries about eleven kilobits. Aware has
/// neither problem: it is many-to-many with no owner, needs no pairing dialog, does not disturb the
/// phone's AP connection, and its discovery is designed to run continuously — which is the job BLE is
/// currently doing on a radio that then cannot carry the call it found.
/// </para>
///
/// <para>
/// <b>Measured, November 2026.</b> Two handsets here carry <c>android.hardware.wifi.aware</c>, both
/// Pixel 7a: PixieDust on stock Android (API 37) and AngelDust on Circle OS (API 36). On both,
/// AetherNetService 1.6 (7) attached, published and subscribed, and then every data path was refused
/// with "Port and transport protocol information can only be specified on a secure link": the
/// publisher named its port on an open path, which Android allows only on a secure one (see
/// <see cref="TcpPort"/>). The Huawei P30 (Kirin 710) and the Redmi 12 have no Aware HAL and report
/// the radio missing. No other phone has run this radio, so none is claimed.
/// </para>
///
/// <para>
/// Unlike NearLink, which is Huawei silicon on HarmonyOS and has no portable form, Aware is an open
/// Wi-Fi Alliance standard with a standard Android API, so the same code is meant for any phone that
/// ships the HAL.
/// </para>
/// </summary>
internal sealed class AndroidWifiAwareTransportService : IRadio, IDisposable
{
    /// <summary>
    /// The service two copies of this app look for each other under.
    ///
    /// <para>
    /// Aware limits a service name to 15 bytes, lowercase, so this is as descriptive as it is allowed
    /// to be. Anything longer is rejected at publish time rather than truncated.
    /// </para>
    /// </summary>
    private const string ServiceName = AetherNet.Transport.OnTheAirNames.WifiAwareService;

    /// <summary>
    /// The TCP port both ends of an Aware data path use by agreement: the publisher listens on it and the
    /// subscriber dials it.
    ///
    /// <para>
    /// Agreed, not advertised. Android can carry a port to the peer inside the data-path negotiation
    /// (<c>WifiAwareNetworkSpecifier.Builder.setPort</c>, read back as <c>WifiAwareNetworkInfo.getPort</c>),
    /// but only on a secure path, one set up with a passphrase or a PMK. This radio's path is open, because
    /// what crosses it is sealed above every radio, so nothing is advertised and the subscriber is told port 0.
    /// <see cref="WifiAwarePort"/> turns that into this number.
    /// </para>
    ///
    /// <para>
    /// Aware gives each link its own private network, so this does not collide with the Wi-Fi Direct
    /// radio using 8888 on the phone's ordinary network.
    /// </para>
    /// </summary>
    private const int TcpPort = 8889;

    /// <summary>
    /// How long Android may take to bring a requested data path up before it reports the request
    /// unavailable. Without a limit, a request to a peer that never answers stays registered for good.
    /// </summary>
    private const int RequestTimeoutMs = 30_000;

    /// <summary>One TCP connect over a data path that is up.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// TCP connects per data path before the path is let go and asked for again. The publisher opens its
    /// listener when its own side of the path comes up, which can be a moment after ours, so the first
    /// connect can meet a phone that is about to accept.
    /// </summary>
    private const int ConnectAttempts = 3;

    /// <summary>
    /// Turns for binding the whole process, which only the fallback in <see cref="DialAsync"/> does. Static
    /// because the binding belongs to the process, not to this radio: two connects must never bind and
    /// unbind over each other.
    /// </summary>
    private static readonly SemaphoreSlim ProcessBinding = new(1, 1);

    private readonly ILogger _logger;
    private readonly Func<string> _address;
    private readonly object _gate = new();
    private readonly WifiAwareAttachGate _attach = new();
    private readonly WifiAwareDataPaths<DataPath> _paths = new();
    private readonly WifiAwarePeerLinks<PeerLink> _peers = new();

    /// <summary>Every open connection, linked yet or not, so a lost data path can close the ones it carried.</summary>
    private readonly ConcurrentDictionary<PeerLink, byte> _links = new();

    /// <summary>The peers the subscriber has found, by path key, so a later link can ask again for those with no path.</summary>
    private readonly ConcurrentDictionary<string, FoundPeer> _found = new(StringComparer.Ordinal);

    /// <summary>
    /// How often this phone's address is looked at for a rotation, to carry the new one to the advert and to every phone
    /// linked already (<see cref="AnnounceIfRotated"/>). It rotates every fifteen minutes; seconds late is fine.
    /// </summary>
    private static readonly TimeSpan AddressCheckEvery = TimeSpan.FromSeconds(10);

    /// <summary>The address in the advert now, under <see cref="_gate"/>; null before publishing.</summary>
    private string? _advertised;

    /// <summary>The one retry due for each subscriber path (<see cref="WifiAwareRetriesDue"/> says why one).</summary>
    private readonly WifiAwareRetriesDue _retriesDue = new();

    private WifiAwareSession? _session;
    private PublishDiscoverySession? _publish;
    private SubscribeDiscoverySession? _subscribe;
    private ConnectivityManager? _connectivity;
    private TcpListener? _server;
    private CancellationTokenSource _lifetime = new();
    private int _hellos;
    private volatile bool _disposed;

    /// <summary>A peer found by looking, with the wire address its discovery info gave, if any.</summary>
    private sealed record FoundPeer(PeerHandle Peer, int Attempt, string? Address);

    /// <param name="address">
    /// This device's current rotating wire address. A function rather than a value because it rotates:
    /// the radio must announce whatever it is now, never whatever it was when the radio was built.
    /// </param>
    public AndroidWifiAwareTransportService(Func<string> address, ILogger? logger = null)
    {
        _address = address ?? throw new ArgumentNullException(nameof(address));
        _logger = logger ?? NullLogger.Instance;
    }

    private static Context Ctx => global::Android.App.Application.Context;

    public string Name => "Wi-Fi Aware";

    /// <summary>
    /// Android 10, the first with <c>WifiAwareNetworkSpecifier.Builder</c> and with the peer's address on
    /// the network it hands over; the data path needs both. Discovery alone works from Android 8, but a
    /// radio that finds people and can never carry anything to them is the silent failure this class
    /// refuses to be.
    /// </summary>
    private static bool RecentEnough => OperatingSystem.IsAndroidVersionAtLeast(29);

    /// <summary>
    /// Present, switched on, and new enough. All three matter separately, which is why the reason
    /// below distinguishes them — "not available" would send someone to the wrong settings screen.
    /// </summary>
    public bool IsAvailable
    {
        get
        {
            if (!RecentEnough) return false;
            if (Ctx.PackageManager?.HasSystemFeature(global::Android.Content.PM.PackageManager.FeatureWifiAware) != true)
                return false;

            // Finding phones over Aware needs the same leave as Wi-Fi Direct; without it, nothing to attach for.
            if (!RadioPermissions.NearbyWifi) return false;

            var manager = (WifiAwareManager?)Ctx.GetSystemService(Context.WifiAwareService);
            return manager?.IsAvailable ?? false;
        }
    }

    public string? UnavailableReason
    {
        get
        {
            if (!RecentEnough)
                return "Wi-Fi Aware needs Android 10 or newer to carry anything";

            if (Ctx.PackageManager?.HasSystemFeature(global::Android.Content.PM.PackageManager.FeatureWifiAware) != true)
                return "this phone does not have Wi-Fi Aware — most mid-range chipsets leave it out";

            if (!RadioPermissions.NearbyWifi)
                return RadioPermissions.Missing;

            var manager = (WifiAwareManager?)Ctx.GetSystemService(Context.WifiAwareService);
            if (manager?.IsAvailable != true)
                return "Wi-Fi Aware is switched off — turn Wi-Fi and location on";

            return null;
        }
    }

    /// <summary>
    /// Only the switched-off case. Missing silicon is not something anyone can fix by tapping, and
    /// inviting them to try is a lie with a friendly tone.
    /// </summary>
    public bool IsFixable =>
        RecentEnough &&
        Ctx.PackageManager?.HasSystemFeature(global::Android.Content.PM.PackageManager.FeatureWifiAware) == true &&
        !IsAvailable;

    /// <inheritdoc />
    public bool NeedsPermission =>
        RecentEnough &&
        Ctx.PackageManager?.HasSystemFeature(global::Android.Content.PM.PackageManager.FeatureWifiAware) == true &&
        !RadioPermissions.NearbyWifi;

    /// <summary>
    /// Deliberately declared BELOW Wi-Fi Direct until somebody measures it.
    ///
    /// <para>
    /// Aware data paths run on the same silicon as Wi-Fi Direct and should be comparable, and this
    /// number decides which radio a call goes out on. Claiming parity on reasoning alone is exactly
    /// the mistake BLE's throughput figure made twice (see <see cref="IRadio.MaxBandwidthBps"/>). It
    /// is set high enough to carry voice and video comfortably and low enough that a phone with both
    /// radios linked still prefers the one that has actually been counted.
    /// </para>
    /// </summary>
    public long MaxBandwidthBps => 50_000_000;

    /// <inheritdoc />
    /// <remarks>
    /// Fed by the writer of each link: how long each frame took to write, whether it went, and each video lane thrown
    /// away. This radio had none, so it reported the silent meter's zero, and a call over Wi-Fi Aware never once heard
    /// its link was working hard (2026-12-11).
    /// </remarks>
    public LinkQuality Quality { get; } = new();

    public bool IsLinked => !_peers.IsEmpty;

    public string? PeerTag => _peers.First;

    public event Action<string>? PeerLinked;
    public event Action<string, byte[]>? DataReceived;
    public event Action<string>? Status;

    private void L(string m)
    {
        global::Android.Util.Log.Info("AetherAware", m);
        _logger.LogInformation("{M}", m);
        Status?.Invoke(m);
    }

    /// <summary>Cancelled when the radio is stopped: every dial, accept, read and pending retry watches it.</summary>
    private CancellationToken Lifetime
    {
        get { lock (_gate) return _lifetime.Token; }
    }

    // ── Bring-up ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Attach to the Aware cluster, then both publish and subscribe.
    ///
    /// <para>
    /// Both, on every phone, deliberately. Aware has no notion of a host: two phones that both only
    /// publish never see each other, and two that both only subscribe never do either. Doing both
    /// means whichever one comes up second finds the first, with nobody having to decide a role — the
    /// exact thing Wi-Fi Direct forces and Aware does not.
    /// </para>
    ///
    /// <para>
    /// Called again and again: the mesh asks a radio that is not linked to link, and asks every radio
    /// to meet each new person. One attach at a time; a call while attaching or attached asks again
    /// only for the peers that were found and have no data path, and attaches nothing.
    /// </para>
    /// </summary>
    public void Link()
    {
        if (_disposed || !IsAvailable)
        {
            L(UnavailableReason ?? "Wi-Fi Aware is not usable here");
            return;
        }

        if (!_attach.TryBegin(out var attempt))
        {
            AskAgainForFoundPeers();
            return;
        }

        try
        {
            var manager = (WifiAwareManager?)Ctx.GetSystemService(Context.WifiAwareService);
            if (manager is null)
            {
                _attach.Failed(attempt);
                L("no Wi-Fi Aware service");
                return;
            }

            _connectivity ??= (ConnectivityManager?)Ctx.GetSystemService(Context.ConnectivityService);
            manager.Attach(new Attached(this, attempt), new Handler(Looper.MainLooper!));
            L("attaching to the Aware cluster");
        }
        catch (Exception ex)
        {
            _attach.Failed(attempt);
            L("could not attach: " + ex.Message);
        }
    }

    private sealed class Attached(AndroidWifiAwareTransportService radio, int attempt) : AttachCallback
    {
        public override void OnAttached(WifiAwareSession? session)
        {
            if (session is null)
            {
                if (radio._attach.Failed(attempt)) radio.L("Android attached without a session; the next link tries again");
                return;
            }

            // The answer to an attach that was stopped since belongs to nobody: closed, never kept.
            if (!radio._attach.Attached(attempt) || !radio.Keep(attempt, () => radio._session = session))
            {
                try { session.Close(); } catch { /* already closed */ }
                return;
            }

            radio.L("attached");
            radio.PublishAndSubscribe(session, attempt);
        }

        public override void OnAttachFailed()
        {
            if (radio._attach.Failed(attempt)) radio.L("the Aware cluster refused the attach; the next link tries again");
        }

        public override void OnAwareSessionTerminated() => radio.SessionEnded(attempt, "attached");
    }

    /// <summary>
    /// Keep a session handed back by Android, if it answers the attach that is current. Under the lock a
    /// teardown takes, so a session is either kept before the teardown (which then closes it) or refused
    /// after it (and the caller closes it): never kept by a radio that has already let go.
    /// </summary>
    private bool Keep(int attempt, Action keep)
    {
        lock (_gate)
        {
            if (_disposed || !_attach.IsCurrent(attempt)) return false;
            keep();
            return true;
        }
    }

    private DiscoverySession? Session(bool listen)
    {
        lock (_gate) return listen ? _publish : (DiscoverySession?)_subscribe;
    }

    private void PublishAndSubscribe(WifiAwareSession session, int attempt)
    {
        try
        {
            var handler = new Handler(Looper.MainLooper!);

            // The rotating address rides in the service info, so a peer knows who it found before any
            // connection exists. It is a wire address, not an identity — who someone is only ever
            // arrives later, inside the session. It is kept current as it rotates (AnnounceIfRotated).
            var address = _address();
            lock (_gate) _advertised = address;

            session.Publish(
                Advert(address),
                new Published(this, attempt),
                handler);

            session.Subscribe(
                new SubscribeConfig.Builder()
                    .SetServiceName(ServiceName)!
                    .Build()!,
                new Subscribed(this, attempt),
                handler);

            _ = KeepTheAddressCurrentAsync(attempt, Lifetime);
        }
        catch (Exception ex)
        {
            L("could not publish or subscribe: " + ex.Message);
        }
    }

    private static PublishConfig Advert(string address) =>
        new PublishConfig.Builder()
            .SetServiceName(ServiceName)!
            .SetServiceSpecificInfo(System.Text.Encoding.UTF8.GetBytes(address))!
            .Build()!;

    /// <summary>
    /// Look at this phone's address every few seconds for as long as this attach lasts, and carry a rotation to the advert
    /// and to the phones linked already.
    /// </summary>
    private async Task KeepTheAddressCurrentAsync(int attempt, CancellationToken lifetime)
    {
        while (!lifetime.IsCancellationRequested)
        {
            try { await Task.Delay(AddressCheckEvery, lifetime).ConfigureAwait(false); }
            catch (System.OperationCanceledException) { return; }

            if (_disposed || !_attach.IsCurrent(attempt)) return;
            AnnounceIfRotated(attempt);
        }
    }

    /// <summary>
    /// This phone's address rotated: every phone linked already is told the new one over its link, then the advert
    /// carries it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The advert was set once, when publishing began, and never again, while the address rotates every fifteen minutes.
    /// So it carried an address hours old: a phone finding this one under it could not see they were linked already
    /// (found as VSEEM…, linked as G6CK…, PixieDust and AngelDust, 2026-12-12), and the advert said one fixed thing for as
    /// long as the phone stayed attached.
    /// </para>
    /// <para>
    /// The phones linked already hear it first, in the lane ahead of everything else, so the advert they are about to see
    /// carries an address they know is this phone (<see cref="WifiAwarePeerLinks{TLink}.AlsoKnownAs"/>). Told after it,
    /// they would ask this phone for a second data path every fifteen minutes, which is the churn that check stops.
    /// </para>
    /// </remarks>
    private void AnnounceIfRotated(int attempt)
    {
        string now;
        try { now = _address(); }
        catch (Exception ex)
        {
            L("could not read this phone's address: " + ex.Message);
            return;
        }

        PublishDiscoverySession? publish;
        lock (_gate)
        {
            if (_disposed || !_attach.IsCurrent(attempt) || string.Equals(_advertised, now, StringComparison.Ordinal)) return;
            _advertised = now;
            publish = _publish;
        }

        var said = System.Text.Encoding.UTF8.GetBytes(EridPrefix + now);
        var told = 0;
        foreach (var peer in _peers.Peers)
        {
            if (!_peers.TryGet(peer, out var link)) continue;
            link.Lanes.Enqueue(said, SendLane.Control);
            told++;
        }

        try { publish?.UpdatePublish(Advert(now)); }
        catch (Exception ex) { L("could not put the new address in the advert: " + ex.Message); }

        L($"this phone's address rotated: the advert carries the new one, and {told} linked phone(s) were told it first");
    }

    /// <summary>What a link's first frame starts with, the sender's address after it; said again on the link as it rotates.</summary>
    private const string EridPrefix = "ERID:";

    private sealed class Published(AndroidWifiAwareTransportService radio, int attempt) : DiscoverySessionCallback
    {
        public override void OnPublishStarted(PublishDiscoverySession session)
        {
            if (!radio.Keep(attempt, () => radio._publish = session))
            {
                try { session.Close(); } catch { /* already closed */ }
                return;
            }

            radio.L("publishing " + ServiceName);
        }

        /// <summary>
        /// A subscriber said hello. The publisher is the side that listens, so this is where its half of
        /// the data path is asked for — per peer, because Aware links are many-to-many and each one is
        /// its own network. A peer that says hello again while its path is asked for or up gets the path
        /// it already has.
        /// </summary>
        public override void OnMessageReceived(PeerHandle? peerHandle, byte[]? message)
        {
            if (peerHandle is null) return;

            // The hello is the subscriber's wire address. A subscriber already linked to this phone, over the path the
            // other way round, gets no second one: on these phones it never came up, and asking again every thirty seconds
            // only churned the radio (WifiAwarePeerLinks.NeedsPath).
            var who = message is { Length: > 0 } ? System.Text.Encoding.UTF8.GetString(message) : null;
            if (!radio._peers.NeedsPath(who))
            {
                radio.AlreadyLinked(who!, "publisher");
                return;
            }

            radio.OpenDataPath(radio.Session(listen: true), peerHandle, listen: true, attempt, retries: 0, who);
        }

        public override void OnSessionConfigFailed() => radio.L("Android would not start publishing " + ServiceName);

        public override void OnSessionTerminated() => radio.SessionEnded(attempt, "publishing");
    }

    private sealed class Subscribed(AndroidWifiAwareTransportService radio, int attempt) : DiscoverySessionCallback
    {
        public override void OnSubscribeStarted(SubscribeDiscoverySession session)
        {
            if (!radio.Keep(attempt, () => radio._subscribe = session))
            {
                try { session.Close(); } catch { /* already closed */ }
                return;
            }

            radio.L("looking for " + ServiceName);
        }

        public override void OnServiceDiscovered(
            PeerHandle? peerHandle, byte[]? serviceSpecificInfo, IList<byte[]>? matchFilter)
        {
            if (peerHandle is null) return;

            var address = serviceSpecificInfo is { Length: > 0 }
                ? System.Text.Encoding.UTF8.GetString(serviceSpecificInfo)
                : null;

            radio.L("found " + (address ?? "someone"));
            radio.Discovered(peerHandle, attempt, address);
        }

        public override void OnMessageSendFailed(int messageId)
            => radio.L($"hello {messageId} did not reach the peer; its side of the data path waits for one that does");

        /// <summary>
        /// The peer is out of sight, which Android 12 and newer report. It leaves the found list, so a later
        /// link does not ask again for a handle that leads nowhere; when it comes back it is found again.
        /// </summary>
        public override void OnServiceLost(PeerHandle? peerHandle, int reason)
        {
            if (peerHandle is not null) radio.LostSight(peerHandle, attempt);
        }

        public override void OnSessionConfigFailed() => radio.L("Android would not start looking for " + ServiceName);

        public override void OnSessionTerminated() => radio.SessionEnded(attempt, "looking");
    }

    private void Discovered(PeerHandle peer, int attempt, string? address)
    {
        if (_disposed || !_attach.IsCurrent(attempt)) return;

        _found[PathKey(peer, listen: false)] = new FoundPeer(peer, attempt, address);
        AskForPath(peer, attempt, retries: 0, address);
    }

    /// <summary>
    /// A path not asked for, because the peer is linked already over the one the other way round. Said once per peer and
    /// role until that link ends, as a peer found again or a retry due would otherwise say it every time.
    /// </summary>
    private void AlreadyLinked(string address, string role)
    {
        if (_alreadyLinkedSaid.TryAdd(role + ":" + address, 0))
            L($"already linked with {address}; not asking for a second data path as {role}");
    }

    private readonly ConcurrentDictionary<string, byte> _alreadyLinkedSaid = new(StringComparer.Ordinal);

    private void LostSight(PeerHandle peer, int attempt)
    {
        if (!_attach.IsCurrent(attempt)) return;

        var key = PathKey(peer, listen: false);
        if (!_found.TryRemove(key, out _)) return;

        // Its handle leads nowhere now, so a retry due over it is dropped (WifiAwareRetriesDue.Forget says what it did).
        L(_retriesDue.Forget(key)
            ? $"lost sight of a peer ({key}); the retry due for it is dropped"
            : $"lost sight of a peer ({key})");
    }

    /// <summary>
    /// The subscriber's half of a data path: say hello, then ask for the network.
    ///
    /// <para>
    /// The hello has to go first. Aware gives the publisher a handle for us only once it has heard from
    /// us, and without that handle it cannot accept the network we are about to ask for. It is said
    /// again on every retry, because a publisher whose path went away let its own request go with it
    /// and waits to hear from us again.
    /// </para>
    /// </summary>
    private void AskForPath(PeerHandle peer, int attempt, int retries, string? address)
    {
        if (_disposed || !_attach.IsCurrent(attempt)) return;
        if (_paths.Contains(PathKey(peer, listen: false))) return;
        if (Session(listen: false) is not { } session) return;

        // Asked afresh while a retry is due for the same path: the retry asks, and only one chain of them runs.
        if (retries == 0 && _retriesDue.IsDue(PathKey(peer, listen: false))) return;

        // Linked already, over the path the other way round: no second one, and no hello that would make the peer ask
        // for its half of one (WifiAwarePeerLinks.NeedsPath). Found again or due a retry once that link ends, it is.
        if (!_peers.NeedsPath(address))
        {
            AlreadyLinked(address!, "subscriber");
            return;
        }

        var hello = Interlocked.Increment(ref _hellos);
        try { session.SendMessage(peer, hello, System.Text.Encoding.UTF8.GetBytes(_address())); }
        catch (Exception ex) { L("could not greet the peer: " + ex.Message); }

        OpenDataPath(session, peer, listen: false, attempt, retries, address);
    }

    private void AskAgainForFoundPeers()
    {
        foreach (var (key, found) in _found)
        {
            if (_attach.IsCurrent(found.Attempt) && !_paths.Contains(key))
                AskForPath(found.Peer, found.Attempt, retries: 0, found.Address);
        }
    }

    private static string PathKey(PeerHandle peer, bool listen) =>
        (listen ? "publish:" : "subscribe:") + peer.GetHashCode();

    // ── The data path ─────────────────────────────────────────────────────────

    /// <summary>
    /// Ask Android for an Aware network to this peer, in this role.
    ///
    /// <para>
    /// Discovery and data are separate in Aware, which is the part that surprises people: finding a
    /// peer gives you a handle and a 255-byte message channel, not a link. The bytes need a network,
    /// requested here, and it is its own private network per peer rather than anything the phone's
    /// ordinary Wi-Fi knows about.
    /// </para>
    ///
    /// <para>
    /// Open, and with no port: naming one is what Android refused on every request before (see
    /// <see cref="TcpPort"/>). One request per peer and role; a repeated hello or a peer found twice
    /// gets the request already outstanding.
    /// </para>
    /// </summary>
    private void OpenDataPath(DiscoverySession? session, PeerHandle peer, bool listen, int attempt, int retries, string? address)
    {
        if (_disposed || session is null || _connectivity is not { } connectivity || !_attach.IsCurrent(attempt))
            return;

        var key = PathKey(peer, listen);
        var path = new DataPath(this, key, peer, listen, attempt, retries) { Address = address };
        if (!_paths.TryAdd(key, path)) return;

        try
        {
            var request = new NetworkRequest.Builder()
                .AddTransportType(global::Android.Net.TransportType.WifiAware)!
                .SetNetworkSpecifier(new WifiAwareNetworkSpecifier.Builder(session, peer).Build()!)!
                .Build()!;

            connectivity.RequestNetwork(request, path, RequestTimeoutMs);
        }
        catch (Exception ex)
        {
            _paths.TryRemove(key, path);
            L($"could not ask for the data path {key}: {ex.Message}");
            if (!listen) RetryLater(path, linkedFor: null);
            return;
        }

        // A teardown that ran while the request was being made has already emptied the book, so it
        // cannot release this one: release it here instead.
        if (_disposed || !_attach.IsCurrent(attempt))
        {
            if (_paths.TryRemove(key, path)) Release(path);
            return;
        }

        L(listen ? $"waiting for the data path {key}"
                 : $"asking for the data path {key}" + (retries > 0 ? $" (retry {retries})" : ""));
    }

    /// <summary>
    /// One data path asked for: to one peer, in one role, with the callback Android reports it on. It is
    /// let go exactly once, by whichever comes first of its loss, its failure, the end of its connection
    /// or a teardown.
    /// </summary>
    private sealed class DataPath(AndroidWifiAwareTransportService radio, string key, PeerHandle peer,
        bool listen, int attempt, int retries) : ConnectivityManager.NetworkCallback
    {
        public string Key { get; } = key;
        public PeerHandle Peer { get; } = peer;
        public bool Listen { get; } = listen;
        public int Attempt { get; } = attempt;
        public int Retries { get; } = retries;

        /// <summary>The wire address the peer gave when it was found or said hello, so a retry can see it is linked already.</summary>
        public string? Address { get; init; }

        /// <summary>Cancelled when the path is let go, which ends the dial or the connection running over it.</summary>
        public CancellationTokenSource Gone { get; } = new();

        /// <summary>The peer's address on this path once Android has said it, so losing the path can close what it carried.</summary>
        public byte[]? PeerAddress { get; set; }

        /// <summary>The path's own network once it is up, for a socket that has to go out on it (speech and pictures as datagrams).</summary>
        public Network? Network { get; set; }

        /// <summary>When a connection over this path finished its handshake, as a <see cref="Stopwatch"/> timestamp.</summary>
        public long? LinkedAt { get; set; }

        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities)
            => radio.PathUp(this, network, networkCapabilities);

        public override void OnLost(Network network) => radio.PathGone(this, "the data path went away");

        public override void OnUnavailable() => radio.PathGone(this, "Android could not bring the data path up");
    }

    private void PathUp(DataPath path, Network network, NetworkCapabilities capabilities)
    {
        if (_disposed || !_attach.IsCurrent(path.Attempt))
        {
            // Reported after a teardown that could not reach it: nobody else will let it go.
            if (_paths.TryRemove(path.Key, path)) Release(path);
            else Unregister(path);
            return;
        }

        var info = AwareInfo(capabilities);
        if (path.PeerAddress is null && info?.PeerIpv6Addr?.GetAddress() is { Length: 16 } peerAddress)
            path.PeerAddress = peerAddress;

        // Kept for the datagrams a call's speech and pictures go as, which must leave on this path's own network. A link
        // dialled in over a listening path finds it by the peer's address there (CarryMedia).
        path.Network ??= network;
        if (path.Listen && path.PeerAddress is { } listened) _listenNetworks[Convert.ToHexString(listened)] = network;

        // Capabilities are announced again whenever anything about the network changes, so this runs
        // many times per path. The first claim does the work; every later one finds the path taken.
        if (!_paths.TryClaim(path.Key, path)) return;

        if (path.Listen)
        {
            // The publisher's side has nothing to dial: the subscriber dials in, so the listener has to be there.
            L($"the data path {path.Key} is up");
            EnsureListening();
            return;
        }

        if (info?.PeerIpv6Addr is not { } address)
        {
            // Up, but not yet saying where the peer is. A later announcement will.
            _paths.Unclaim(path.Key, path);
            return;
        }

        L($"the data path {path.Key} is up");
        _ = Task.Run(() => ConnectAsync(path, network, address, info.Port));
    }

    /// <summary>
    /// The Aware details of a network: where the peer is and what port it advertised. Handed over as the
    /// interface <c>TransportInfo</c>, so it is cast the Java way should the wrapper not be the class itself.
    /// </summary>
    private static WifiAwareNetworkInfo? AwareInfo(NetworkCapabilities capabilities)
    {
        var transport = capabilities.TransportInfo;
        if (transport is WifiAwareNetworkInfo info) return info;

        try { return transport?.JavaCast<WifiAwareNetworkInfo>(); }
        catch (Exception) { return null; }
    }

    private void PathGone(DataPath path, string why)
    {
        // Loss and failure can both be reported, and a teardown or a finished connection may have let the
        // path go already. Only the call that still finds it in the book does the work.
        if (!_paths.TryRemove(path.Key, path)) return;

        L($"{why} ({path.Key})");
        Release(path);

        if (!path.Listen && !_disposed && _attach.IsCurrent(path.Attempt))
            RetryLater(path, LinkedFor(path));
    }

    private static TimeSpan? LinkedFor(DataPath path) =>
        path.LinkedAt is { } at ? Stopwatch.GetElapsedTime(at) : null;

    /// <summary>
    /// Let a path go: its dial or connection stopped, its request released, and the connections that
    /// came in over it closed.
    /// </summary>
    private void Release(DataPath path)
    {
        try { path.Gone.Cancel(); } catch (ObjectDisposedException) { /* already let go */ }
        Unregister(path);

        if (path.Listen && path.PeerAddress is { } listened && path.Network is { } network)
            _listenNetworks.TryRemove(KeyValuePair.Create(Convert.ToHexString(listened), network));

        // A connection the listener accepted does not know which path it came over; the peer's address on
        // the path does. Only inbound ones: the dialled connection over a path is closed by its own token,
        // and two phones' paths to each other can share an address, so closing outbound ones by address
        // would close the other path's link too.
        if (path.Listen && path.PeerAddress is { } peer)
        {
            foreach (var link in _links.Keys)
            {
                if (link.Inbound && link.Remote is { } remote && remote.AsSpan().SequenceEqual(peer))
                    link.Close();
            }
        }
    }

    private void Unregister(DataPath path)
    {
        try { _connectivity?.UnregisterNetworkCallback(path); }
        catch (Exception)
        {
            // Already released. Android releases a request itself when it reports it unavailable, and a
            // teardown may have got there first.
        }
    }

    /// <summary>
    /// Ask again for a subscriber's path that failed or went away, after a pause that grows, a bounded
    /// number of times (<see cref="WifiAwareRetry"/>).
    /// </summary>
    private void RetryLater(DataPath path, TimeSpan? linkedFor)
    {
        // A peer out of sight is asked for again when it is found again, under the handle it is found with then.
        if (!_found.ContainsKey(path.Key))
        {
            L($"not asking again for {path.Key}: that phone is out of sight; it is asked for when it is found again");
            return;
        }

        var retry = WifiAwareRetry.Next(path.Retries, linkedFor);
        if (WifiAwareRetry.Delay(retry) is not { } delay)
        {
            L($"stopped asking for {path.Key} after {path.Retries} retries; it is asked for again when it is found again or the radio is linked again");
            return;
        }

        var lifetime = Lifetime;
        var ticket = _retriesDue.Schedule(path.Key);
        L($"asking again for {path.Key} in {delay.TotalSeconds:0} s");
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(delay, lifetime).ConfigureAwait(false); }
            catch (System.OperationCanceledException) { return; }

            // Only the retry still due: one scheduled since, for the same path, took its place.
            if (!_retriesDue.TryTake(path.Key, ticket)) return;
            AskForPath(path.Peer, path.Attempt, retry, path.Address);
        });
    }

    private void EnsureListening()
    {
        TcpListener server;
        CancellationToken lifetime;
        string? failed = null;

        lock (_gate)
        {
            if (_server is not null || _disposed) return;

            server = new TcpListener(IPAddress.IPv6Any, TcpPort);
            try
            {
                server.Server.DualMode = true;
                server.Start();
                _server = server;
            }
            catch (Exception ex)
            {
                // Left unset, so the next path that comes up tries again. A listener that failed once used to
                // block every later one, and the radio could never be reached again.
                try { server.Stop(); } catch { /* never started */ }
                failed = ex.Message;
            }

            lifetime = _lifetime.Token;
        }

        if (failed is not null)
        {
            L($"could not listen on {TcpPort}: {failed}");
            return;
        }

        L("listening on " + TcpPort);
        _ = AcceptAsync(server, lifetime);
    }

    private async Task AcceptAsync(TcpListener server, CancellationToken lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var client = await server.AcceptTcpClientAsync(lifetime).ConfigureAwait(false);
                _ = Task.Run(() => HandleSocketAsync(client, path: null, inbound: true, lifetime));
            }
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        {
            L("stopped listening: " + ex.Message);
        }
        catch
        {
            // Stopped.
        }
        finally
        {
            // Let the next path that comes up listen again.
            lock (_gate)
            {
                if (ReferenceEquals(_server, server)) _server = null;
            }

            try { server.Stop(); } catch { /* already stopped */ }
        }
    }

    /// <summary>
    /// Dial the peer over the data path, a few times, then hold the connection until it ends; then let
    /// the path go and ask for it again.
    /// </summary>
    private async Task ConnectAsync(DataPath path, Network network, Java.Net.InetAddress address, int advertised)
    {
        if (!WifiAwarePort.TryResolve(advertised, TcpPort, out var port, out var problem))
        {
            // Not asked for again: the peer would report the same number every time.
            L($"not dialling over {path.Key}: {problem}");
            if (_paths.TryRemove(path.Key, path)) Release(path);
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(path.Gone.Token, Lifetime);
        TcpClient? client = null;

        try
        {
            if (PeerEndpoint(network, address) is not { } peer)
            {
                L($"not dialling over {path.Key}: Android gave no usable address for the peer");
            }
            else
            {
                for (var attempt = 1; attempt <= ConnectAttempts && client is null; attempt++)
                {
                    if (attempt > 1) await Task.Delay(TimeSpan.FromSeconds(attempt - 1), stop.Token).ConfigureAwait(false);
                    client = await DialAsync(network, peer, port, attempt, stop.Token).ConfigureAwait(false);
                }

                if (client is not null)
                    await HandleSocketAsync(client, path, inbound: false, stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // The path or the radio went away mid-dial, and whatever let it go has already tidied up.
            return;
        }
        catch (Exception ex)
        {
            L($"dialling over {path.Key} failed: {ex.Message}");
        }

        // The connection ended, or never started. Let the path go, so Android takes its network down, and
        // ask for it again.
        if (!stop.IsCancellationRequested && _paths.TryRemove(path.Key, path))
        {
            L(client is null
                ? $"gave up dialling over {path.Key}"
                : $"the connection over {path.Key} ended");
            Release(path);
            RetryLater(path, LinkedFor(path));
        }
    }

    /// <summary>
    /// One connect, on the Aware network, within <see cref="ConnectTimeout"/>.
    ///
    /// <para>
    /// The socket has to go out on the Aware network rather than whatever the phone considers default.
    /// <c>Network.BindSocket</c> has no overload for a .NET socket, but it has one for a file descriptor,
    /// and on Android a .NET socket is one: a duplicate of the descriptor is handed over, binding marks the
    /// socket the duplicate shares, and the duplicate is closed again. Only this socket moves. Binding the
    /// whole process instead, which this radio used to do, sends every other connection the service makes
    /// while it lasts down the Aware network too, so that is kept as the fallback for a phone that refuses
    /// the first way.
    /// </para>
    /// </summary>
    private async Task<TcpClient?> DialAsync(Network network, IPAddress peer, int port, int attempt, CancellationToken stop)
    {
        var client = new TcpClient(AddressFamily.InterNetworkV6);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(ConnectTimeout);

            if (TryBindSocket(network, client.Client, out var why))
            {
                await client.ConnectAsync(peer, port, timeout.Token).ConfigureAwait(false);
            }
            else
            {
                L($"could not put the socket on the Aware network ({why}); binding the process for the connect instead");
                await ConnectBoundAsync(network, client, peer, port, timeout.Token).ConfigureAwait(false);
            }

            L($"connected to {peer} port {port}");
            return client;
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            client.Dispose();
            var reason = ex is System.OperationCanceledException
                ? $"no answer within {ConnectTimeout.TotalSeconds:0} s"
                : ex.Message;
            L($"could not connect to {peer} port {port} (try {attempt} of {ConnectAttempts}): {reason}");
            return null;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static bool TryBindSocket(Network network, Socket socket, [NotNullWhen(false)] out string? why)
    {
        ParcelFileDescriptor? duplicate = null;
        try
        {
            duplicate = ParcelFileDescriptor.FromFd((int)socket.Handle)!;
            network.BindSocket(duplicate.FileDescriptor!);
            why = null;
            return true;
        }
        catch (Exception ex)
        {
            why = ex.Message;
            return false;
        }
        finally
        {
            // The duplicate only: the socket itself stays open, and stays bound.
            try { duplicate?.Close(); } catch { /* already closed */ }
            duplicate?.Dispose();
        }
    }

    /// <summary>
    /// The fallback: bind the whole process to the Aware network for the length of one connect.
    ///
    /// <para>
    /// Every socket the service opens while the process is bound goes down the Aware network, so the
    /// window is one bounded connect, connects take turns at it, and whatever binding the process had
    /// before is put back afterwards, whatever happened.
    /// </para>
    /// </summary>
    private async Task ConnectBoundAsync(Network network, TcpClient client, IPAddress peer, int port, CancellationToken token)
    {
        var connectivity = _connectivity ?? throw new InvalidOperationException("no connectivity service");

        await ProcessBinding.WaitAsync(token).ConfigureAwait(false);
        var bound = false;
        Network? before = null;
        try
        {
            before = connectivity.BoundNetworkForProcess;
            bound = connectivity.BindProcessToNetwork(network);
            if (!bound) L("could not bind the process to the Aware network either; trying anyway");

            await client.ConnectAsync(peer, port, token).ConfigureAwait(false);
        }
        finally
        {
            if (bound)
            {
                try { connectivity.BindProcessToNetwork(before); }
                catch (Exception ex) { L("could not put the process's network back: " + ex.Message); }
            }

            ProcessBinding.Release();
        }
    }

    /// <summary>
    /// The peer's address as .NET needs it: link-local IPv6 with its scope.
    ///
    /// <para>
    /// A link-local address is meaningless without its scope, because the same <c>fe80::</c> address
    /// exists on every interface. Android hands it over as an <c>Inet6Address</c> carrying the scope id,
    /// so the address is rebuilt from its raw bytes and that id rather than parsed from a string; the
    /// string form ends in something like <c>%aware_data0</c>, which .NET cannot parse at all. Should the
    /// id be missing, the interface the network's link properties name gives it back.
    /// </para>
    /// </summary>
    private IPAddress? PeerEndpoint(Network network, Java.Net.InetAddress address)
    {
        var raw = address.GetAddress();
        if (raw is not { Length: 16 }) return null;

        long scope = address is Java.Net.Inet6Address v6 ? v6.ScopeId : 0;
        if (scope == 0)
        {
            try
            {
                if (_connectivity?.GetLinkProperties(network)?.InterfaceName is { } name)
                    scope = Java.Net.NetworkInterface.GetByName(name)?.Index ?? 0;
            }
            catch (Exception ex)
            {
                L("could not read the Aware interface for the peer's scope: " + ex.Message);
            }

            if (scope == 0) L("the peer's link-local address came without a scope, and none could be found");
        }

        return new IPAddress(raw, scope);
    }

    /// <summary>
    /// Same handshake and framing as the Wi-Fi Direct radio, on purpose.
    ///
    /// <para>
    /// Both announce a rotating wire address first and let identity arrive later inside the session.
    /// Keeping them identical means a link is a link whichever radio carried it, and the layers above
    /// never learn which one they are on. The address is not proof of anybody: who is on the other end
    /// is settled inside the session, never by this hello.
    /// </para>
    /// </summary>
    private async Task HandleSocketAsync(TcpClient client, DataPath? path, bool inbound, CancellationToken token)
    {
        KeepAlive(client.Client);
        Tighten(client);
        var link = new PeerLink(client, client.GetStream(), RemoteAddress(client), inbound);
        _links[link] = 0;
        string? peer = null;

        try
        {
            using var closeWhenGone = token.Register(link.Close);

            // Inside the try, so a hello that cannot be written still closes the socket rather than leaking it.
            await link.WriteAsync(System.Text.Encoding.UTF8.GetBytes(EridPrefix + _address())).ConfigureAwait(false);

            while (!token.IsCancellationRequested)
            {
                var frame = await ReadFrameAsync(link.Stream).ConfigureAwait(false);
                if (frame is null) break;

                if (IsAddress(frame, out var said))
                {
                    if (peer is null)
                    {
                        peer = said;
                        var replaced = _peers.Set(peer, link);
                        if (path is not null) path.LinkedAt = Stopwatch.GetTimestamp();

                        // From now on, what is sent to this peer waits in its lanes and one writer takes it in lane order.
                        link.StartWriting(() => WriteLanesAsync(peer, link));
                        L(replaced is null ? "linked with " + peer : $"linked with {peer} again, on a newer connection");
                        CarryMedia(peer, client, path);
                        PeerLinked?.Invoke(peer);
                        continue;
                    }

                    // Linked already and saying its address rotated (AnnounceIfRotated, on that phone): this link answers to
                    // the new one too. Never a packet, as a packet starts with its protocol version.
                    if (_peers.AlsoKnownAs(peer, said)) L($"{peer} now goes by {said} too");
                    continue;
                }

                if (peer is null) continue;

                var count = link.Received();
                if (count <= 3 || count % 100 == 0) L($"◀ frame {count} from {peer}, {frame.Length}B");
                DataReceived?.Invoke(peer, frame);
            }

            if (!token.IsCancellationRequested) L($"the connection to {peer ?? "a peer"} ended");
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            L($"the connection to {peer ?? "a peer"} closed: {ex.Message}");
        }
        catch
        {
            // Stopped, or its path went away; whatever let it go has said so.
        }
        finally
        {
            _links.TryRemove(link, out _);

            // Only this connection's own entry. A newer connection to the same peer may have replaced it,
            // and taking that one out would leave a live link unused and the peer looking gone.
            if (peer is not null && _peers.RemoveIfCurrent(peer, link))
            {
                L("no longer linked with " + peer);

                // No connection, no datagrams: media to this peer waits for its next link.
                Volatile.Read(ref _media)?.Remove(peer);

                // Unlinked, so a path to it is worth asking for again, and saying so if it is linked again.
                _alreadyLinkedSaid.TryRemove("subscriber:" + peer, out _);
                _alreadyLinkedSaid.TryRemove("publisher:" + peer, out _);
            }

            link.Close();
        }
    }

    /// <summary>
    /// Have TCP notice a peer that vanished without a word in about half a minute, rather than never.
    /// Android normally reports a lost data path, but a socket that is only reading learns nothing
    /// otherwise, and the peer would go on looking linked.
    /// </summary>
    private static void KeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 15);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch (Exception)
        {
            // A backstop only; the link works without it.
        }
    }

    /// <summary>Whether a frame is a peer saying its address (<see cref="EridPrefix"/>), and the address it says.</summary>
    /// <remarks>Asked of every frame, so a packet — which starts with its protocol version, never an 'E' — is told apart by its first byte.</remarks>
    private static bool IsAddress(byte[] frame, out string address)
    {
        address = "";
        if (frame.Length <= EridPrefix.Length || frame[0] != (byte)'E' ||
            System.Text.Encoding.UTF8.GetString(frame, 0, EridPrefix.Length) != EridPrefix)
            return false;

        address = System.Text.Encoding.UTF8.GetString(frame, EridPrefix.Length, frame.Length - EridPrefix.Length);
        return true;
    }

    private static byte[]? RemoteAddress(TcpClient client)
    {
        try { return (client.Client.RemoteEndPoint as IPEndPoint)?.Address.GetAddressBytes(); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// One connection over an Aware data path, and the lock that keeps frames on it whole.
    ///
    /// <para>
    /// A frame is a length followed by a payload, written with separate awaits. Two sends at once
    /// interleave those writes, and the far side reads a length out of the middle of somebody else's
    /// payload and drops the connection. The Wi-Fi Direct radio found that out under attachments; this
    /// one had no lock at all.
    /// </para>
    /// </summary>
    private sealed class PeerLink(TcpClient client, NetworkStream stream, byte[]? remote, bool inbound)
    {
        private readonly SemaphoreSlim _write = new(1, 1);
        private long _sent;
        private long _received;

        public NetworkStream Stream { get; } = stream;

        /// <summary>The peer's address on the socket.</summary>
        public byte[]? Remote { get; } = remote;

        /// <summary>Accepted by the listener, rather than dialled.</summary>
        public bool Inbound { get; } = inbound;

        public async Task WriteAsync(byte[] payload)
        {
            await _write.WaitAsync().ConfigureAwait(false);
            try { await WriteFrameAsync(Stream, payload).ConfigureAwait(false); }
            finally { _write.Release(); }
        }

        /// <summary>What waits to be written to this peer, a queue per lane.</summary>
        public SendLanes Lanes { get; } = new();

        private readonly CancellationTokenSource _closing = new();
        private int _writing;

        /// <summary>Cancelled when the link closes: its writer stops.</summary>
        public CancellationToken Closing => _closing.Token;

        /// <summary>Start this link's one writer, once.</summary>
        public void StartWriting(Func<Task> writer)
        {
            if (Interlocked.Exchange(ref _writing, 1) == 0) _ = Task.Run(writer);
        }

        public long Sent() => Interlocked.Increment(ref _sent);

        public long Received() => Interlocked.Increment(ref _received);

        public void Close()
        {
            try { _closing.Cancel(); } catch { /* already closed */ }
            try { client.Dispose(); } catch { /* already closed */ }
        }
    }

    // ── Speech and pictures as datagrams ──────────────────────────────────────

    /// <summary>
    /// A call's speech and pictures as datagrams beside each link's connection, on UDP <see cref="TcpPort"/>, to a peer
    /// that has shown it hears them (<see cref="AetherNet.Transport.Datagrams.MediaDatagramChannel"/> says why). Opened
    /// with the first link, on either side; let go with the radio.
    /// </summary>
    private AetherNet.Transport.Datagrams.MediaDatagramChannel? _media;

    /// <summary>Each listening path's own network, by the peer's address on it: a link the peer dialled in over finds its network here.</summary>
    private readonly ConcurrentDictionary<string, Network> _listenNetworks = new(StringComparer.Ordinal);

    private AetherNet.Transport.Datagrams.MediaDatagramChannel? Media()
    {
        if (Volatile.Read(ref _media) is { } open) return open;
        if (_disposed) return null;

        var media = new AetherNet.Transport.Datagrams.MediaDatagramChannel(TcpPort, L);
        media.Received += (peer, packet) => DataReceived?.Invoke(peer, packet);
        if (!media.Open())
        {
            media.Dispose();
            return null;
        }

        if (Interlocked.CompareExchange(ref _media, media, null) is { } raced)
        {
            media.Dispose();
            return raced;
        }

        return media;
    }

    /// <summary>
    /// A peer's link is up: carry its speech and pictures as datagrams too, once it shows it hears them — to its address
    /// on the path, from a socket on the path's own network, as the connection's own dial goes out (<see cref="DialAsync"/>).
    /// </summary>
    private void CarryMedia(string peer, TcpClient client, DataPath? path)
    {
        if (client.Client.RemoteEndPoint is not IPEndPoint remote) return;
        if (Media() is not { } media) return;

        var network = path?.Network;
        if (network is null && remote.Address.GetAddressBytes() is { Length: 16 } bytes)
            _listenNetworks.TryGetValue(Convert.ToHexString(bytes), out network);

        media.Add(peer, new IPEndPoint(remote.Address, TcpPort), MediaSocketOn(network));
    }

    /// <summary>A datagram socket on the path's network, or null to send from the listening socket when it will not go there.</summary>
    private Socket? MediaSocketOn(Network? network)
    {
        if (network is null) return null;

        var socket = new Socket(AddressFamily.InterNetworkV6, System.Net.Sockets.SocketType.Dgram, ProtocolType.Udp);
        if (TryBindSocket(network, socket, out var why)) return socket;

        socket.Dispose();
        L($"could not put the datagram socket on the Aware network ({why}); speech and pictures try the listening socket");
        return null;
    }

    // ── Sending ───────────────────────────────────────────────────────────────

    public Task<bool> SendAsync(byte[] data)
        => Task.FromResult(_peers.First is { } peer && Queue(peer, data, SendLane.Interactive));

    /// <summary>
    /// Every phone linked over Aware right now, by the address its hello gave. Aware links to every phone near it that
    /// runs this radio, so the mesh has to see all of them to send a packet to the one it is for.
    /// </summary>
    public IReadOnlyCollection<string> Peers => _peers.Peers;

    /// <summary>To one linked phone, not to whichever linked first, in the packet's own lane.</summary>
    /// <remarks>
    /// Queued, not written: the send returns at once and the link's writer takes it in lane order. Each send used to be
    /// written to the socket here and waited for, the lane ignored, so voice waited behind pictures and a call that
    /// allows two pictures in flight threw the rest away (PixieDust over Wi-Fi Aware, 2026-12-11).
    /// </remarks>
    public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane)
        => Task.FromResult(Queue(peerAddress, data, lane));

    private bool Queue(string peer, byte[] data, SendLane lane)
    {
        if (!_peers.TryGet(peer, out var link))
        {
            Quality.Record(data.Length, TimeSpan.Zero, sent: false);
            return false;
        }

        // Speech and pictures as datagrams to a peer that has shown it hears them: nothing waits behind a lost one and
        // nothing is acknowledged. What the datagrams will not take goes into its lane as before.
        if (lane is SendLane.RealTime or SendLane.Video && Volatile.Read(ref _media) is { } media && media.CanSend(peer))
        {
            var started = Stopwatch.GetTimestamp();
            if (media.Send(peer, data, speech: lane == SendLane.RealTime))
            {
                Quality.Record(data.Length, Stopwatch.GetElapsedTime(started), sent: true);
                return true;
            }
        }

        var dropped = link.Lanes.Enqueue(data, lane);
        if (dropped > 0 && lane == SendLane.Video)
        {
            // The pictures backed up: the whole lane goes, the far side waits for the next keyframe, and the strain
            // says so, so the picture is made smaller and the call asks the camera for that keyframe now.
            L($"▶ video to {peer} backed up — dropped {dropped} frames to the next keyframe");
            Quality.RecordDropped(dropped);
        }
        else if (dropped > 0 && lane == SendLane.RealTime)
        {
            // Speech backed up: its oldest went, as it is too late to hear. Said for the first and every fiftieth, a
            // second's worth, as a link that stalls drops one with every frame the microphone makes. Not counted as a
            // picture lost: that asks the camera for a keyframe, which speech does not need.
            var total = Interlocked.Add(ref _speechDropped, dropped);
            if (total == dropped || total / 50 != (total - dropped) / 50)
                L($"▶ speech to {peer} backed up — {total} frames too old to hear dropped so far");
        }

        return true;
    }

    /// <summary>Speech frames dropped for being too old to hear, on every link, since the radio started.</summary>
    private long _speechDropped;

    /// <summary>
    /// The one writer of a link: the next frame owed, in lane order, until the link closes. Each write is timed into the
    /// link's quality, which is how long the wire takes to accept a frame: the measure everything sizes itself from.
    /// </summary>
    private async Task WriteLanesAsync(string peer, PeerLink link)
    {
        while (!link.Closing.IsCancellationRequested)
        {
            try { await link.Lanes.Ready.WaitAsync(TimeSpan.FromSeconds(5), link.Closing).ConfigureAwait(false); }
            catch (System.OperationCanceledException) { return; }

            if (!link.Lanes.TryTake(out var frame)) continue;

            var started = Stopwatch.GetTimestamp();
            try
            {
                await link.WriteAsync(frame).ConfigureAwait(false);
                Quality.Record(frame.Length, Stopwatch.GetElapsedTime(started), sent: true);

                // Counted, and said now and then, because a packet that leaves one phone and never appears on
                // the other is otherwise indistinguishable from one that was never sent.
                var count = link.Sent();
                if (count <= 3 || count % 100 == 0) L($"▶ frame {count} to {peer}, {frame.Length}B");
            }
            catch (Exception ex)
            {
                // A write that fails means the socket is gone. Closing it ends its reader, which lets the peer
                // go, rather than leaving a dead link that every later send is offered to.
                Quality.Record(frame.Length, Stopwatch.GetElapsedTime(started), sent: false);
                L($"could not send to {peer}: {ex.Message}");
                link.Close();
                return;
            }
        }
    }

    /// <summary>
    /// A small send buffer, so a write waits while the radio is genuinely behind and the wait is measured, rather than
    /// the kernel taking a megabyte and every write looking instant (the Wi-Fi Direct transport says how that was
    /// found). NoDelay, because frames are already whole.
    /// </summary>
    private static void Tighten(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            client.SendBufferSize = 16 * 1024;
        }
        catch (Exception)
        {
            // A refinement only; the link works without it.
        }
    }

    // ── Framing: [4-byte little-endian length][payload] ───────────────────────

    private static async Task WriteFrameAsync(NetworkStream s, byte[] payload)
    {
        var header = new byte[4];
        BitConverter.TryWriteBytes(header, payload.Length);
        await s.WriteAsync(header).ConfigureAwait(false);
        await s.WriteAsync(payload).ConfigureAwait(false);
        await s.FlushAsync().ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadFrameAsync(NetworkStream s)
    {
        var header = new byte[4];
        if (!await FillAsync(s, header).ConfigureAwait(false)) return null;

        var length = BitConverter.ToInt32(header);

        // A length that could not be real is a corrupt or hostile stream, and allocating on it is how
        // one bad frame becomes an out-of-memory kill. Four megabytes is far above any packet this
        // mesh sends.
        if (length <= 0 || length > 4 * 1024 * 1024) return null;

        var payload = new byte[length];
        return await FillAsync(s, payload).ConfigureAwait(false) ? payload : null;
    }

    private static async Task<bool> FillAsync(NetworkStream s, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(read)).ConfigureAwait(false);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    // ── Going away ────────────────────────────────────────────────────────────

    /// <summary>
    /// Take Aware down: every data path released, every connection closed, the sessions left. Not the end
    /// of the radio: a later <see cref="Link()"/> attaches again. <see cref="Dispose"/> is the end.
    /// </summary>
    public void Stop() => TearDown("stopped");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TearDown(null);
    }

    /// <summary>
    /// Android ended a session on its own, as it does when Aware is switched off. Everything goes, so the
    /// next link attaches afresh instead of finding a radio that believes it is still attached.
    /// </summary>
    private void SessionEnded(int attempt, string doing)
    {
        if (!_attach.IsCurrent(attempt)) return;
        TearDown($"Android ended the Aware session while {doing}; the next link attaches again");
    }

    private void TearDown(string? why)
    {
        CancellationTokenSource lifetime;
        WifiAwareSession? session;
        PublishDiscoverySession? publish;
        SubscribeDiscoverySession? subscribe;
        TcpListener? server;

        lock (_gate)
        {
            // Every answer from before this point is now stale, so nothing still in flight can bring a part
            // of the old session back.
            _attach.Reset();

            lifetime = _lifetime;
            _lifetime = new CancellationTokenSource();

            (session, publish, subscribe, server) = (_session, _publish, _subscribe, _server);
            (_session, _publish, _subscribe, _server) = (null, null, null, null);
            _advertised = null;
        }

        // The retries due go with the lifetime that was waiting on them, and what was said about links with it.
        _retriesDue.Clear();
        _alreadyLinkedSaid.Clear();

        // And the datagrams: no links, nothing to send them to; the next link opens them again.
        Interlocked.Exchange(ref _media, null)?.Dispose();
        _listenNetworks.Clear();

        // Ends every dial, accept, read and pending retry; each connection closes as it does.
        try { lifetime.Cancel(); } catch (ObjectDisposedException) { /* already cancelled */ }

        foreach (var path in _paths.RemoveAll()) Release(path);
        foreach (var link in _peers.RemoveAll()) link.Close();
        foreach (var link in _links.Keys) link.Close();
        _found.Clear();

        try { server?.Stop(); } catch { /* already stopped */ }
        try { publish?.Close(); } catch { /* already closed */ }
        try { subscribe?.Close(); } catch { /* already closed */ }
        try { session?.Close(); } catch { /* already closed */ }

        if (why is not null) L(why);
    }
}
#endif
