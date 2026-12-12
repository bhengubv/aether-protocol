// SPDX-License-Identifier: MIT
#if ANDROID
using Android.Content;
using Android.Net.Wifi.P2p;
using Android.Net.Wifi.P2p.Nsd;
using Android.OS;
using AetherNet.Mesh;
using AetherNet.Transport.Abstractions;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace AetherNet.Transport.Android;

/// <summary>
/// Real Wi-Fi Direct (Wi-Fi P2P) transport for AetherNet on Android — a native C#
/// <see cref="ITransportService"/>, not a bridge to any other app. One APK: this radio
/// ships inside the AetherNet app itself.
///
/// Flow: discover peers → the higher-addressed device deterministically calls connect()
/// (so both sides don't race) → the framework forms a group and elects a Group Owner →
/// GO opens a TCP server on 8888, the client dials it → a one-line UHID handshake tells
/// each side who the peer is → thereafter every frame is [4-byte LE length][payload] and
/// surfaces on <see cref="DataReceived"/> as (peerUhid, bytes).
/// </summary>
public sealed class AndroidWifiDirectTransportService
    : ITransportService, IRadio, AetherNet.Mesh.IWifiDirectGroup, IDisposable
{
    /// <inheritdoc />
    bool AetherNet.Mesh.IWifiDirectGroup.IsSupported => IsAvailable;

    private const int TcpPort = 8888;
    private const string ServiceInstance = AetherNet.Transport.OnTheAirNames.WifiDirectInstance;
    private const string ServiceType = "_aethernet._tcp";

    private readonly Context _context;
    private readonly string _localUhid;
    private readonly byte[] _routingKey;
    private readonly ILogger _logger;

    private readonly WifiP2pManager? _manager;
    private WifiP2pManager.Channel? _channel;
    private Receiver? _receiver;

    /// <summary>
    /// How long a connect() attempt may sit before we assume it will never complete and try again.
    /// Android reports connect() as "succeeded" the moment the invitation is sent, so a peer that
    /// never answers leaves the attempt outstanding with no callback of any kind.
    /// </summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How often the search is re-issued — <b>often</b>, and a different interval on every phone.
    ///
    /// <para>
    /// A find is short-lived. It runs a bounded scan/listen cycle and stops, after which the phone is
    /// neither looking nor findable. So the search has to be restarted briskly to stay discoverable at
    /// all: measured on these two phones, restarting every few seconds found the other handset within
    /// seconds, and backing off to twenty left them both idle — two minutes side by side, both radios
    /// healthy, each repeatedly finding the same printer and never each other.
    /// </para>
    ///
    /// <para>
    /// (A printer is an autonomous group owner and beacons continuously, so it turns up in any brief
    /// scan. That is exactly why it kept appearing while the phones did not, and why its presence in
    /// the log is not evidence that discovery is working.)
    /// </para>
    ///
    /// <para>
    /// The per-device skew stays, so two phones do not scan and listen in lockstep — but it is small,
    /// because the restart itself is what keeps each phone visible.
    /// </para>
    /// </summary>
    // A DNS-SD cycle takes far longer than a peer scan — the responses come back well after the first
    // peers do. Three seconds restarted the search before a single service response could land, which
    // is why the peer list was the only thing this radio ever saw.


    /// <summary>Who this phone already knows. Nobody else is ever dialled.</summary>
    private readonly AetherNet.Mesh.CircleDirectory? _circle;

    /// <summary>When the framework last told us anything about peers — proof the search is alive.</summary>
    private DateTime _lastPeerNewsUtc = DateTime.MinValue;

    /// <summary>Set once, so a second <see cref="Link"/> cannot start a second rediscovery loop.</summary>
    private int _linkStarted;

    private string _thisDeviceAddress = string.Empty;
    private volatile bool _connecting;
    private DateTime _connectStartedUtc;
    private DateTime _nextConnectUtc = DateTime.MinValue;
    private volatile bool _groupFormed;
    private volatile bool _disposed;
    private Role _role = Role.None;

    private enum Role { None, Host, Join }

    // Live peer links, keyed by the peer UHID learned from the handshake.
    private readonly ConcurrentDictionary<string, PeerLink> _peers = new(StringComparer.Ordinal);
    private TcpListener? _server;

    public AndroidWifiDirectTransportService(Context context, string localUhid, ILogger logger,
        byte[]? routingKey = null, AetherNet.Mesh.CircleDirectory? circle = null)
    {
        _circle = circle;
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _localUhid = localUhid ?? throw new ArgumentNullException(nameof(localUhid));
        // Must come from the identity secret. The tag is public, so an address derived from it could
        // be computed by anyone holding it — private in appearance only.
        _routingKey = routingKey ?? throw new ArgumentNullException(nameof(routingKey),
            "A rotating wire address needs a key derived from the identity secret, not the public tag.");
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _manager = context.GetSystemService(Context.WifiP2pService) as WifiP2pManager;

        // Said out loud because the alternative is a screen that reads "Wi-Fi Direct wouldn't start"
        // over a log that says nothing at all. Measured: exactly that, and it cost an hour of guessing
        // at permissions and location settings that were all fine.
        L(_manager is null
            ? "⚠ this phone did not hand over a Wi-Fi Direct manager — hosting is impossible"
            : "Wi-Fi Direct manager in hand");

        // Ask now, while the answer is still true.
        //
        // The channel is needed at the moment we start hosting, and that is precisely the moment it
        // cannot be read: taking the radio puts the station down, so the phone reports -1 and we wait
        // out an eight-second timeout for a number that will never come. Worse, the wrong answer then
        // decides the band, which is what dragged the group onto 2.4GHz and cost the other phone its
        // network. Read at startup it costs nothing and is correct.
        var now = StationFrequencyMhz();
        L(now > 0
            ? $"this phone's Wi-Fi is on {now}MHz — the group will stay in that band"
            : "this phone's Wi-Fi channel is not readable yet");
    }

    /// <summary>
    /// A delay this phone will always choose and another phone almost certainly won't — derived from
    /// its own id rather than from a clock or a random source, so it is stable across restarts and
    /// still differs between any two devices. Android masks the local MAC, so the id is what we have.
    /// </summary>
    private static TimeSpan SkewFor(string uhid)
    {
        var hash = 0;
        foreach (var c in uhid) hash = unchecked(hash * 31 + c);
        return TimeSpan.FromMilliseconds(Math.Abs(hash % 2500));
    }

    // ── ITransportService metadata ───────────────────────────────────────────
    public string Name => "Wi-Fi Direct";

    /// <summary>
    /// Available means <b>this radio can actually carry traffic right now</b> — not merely that the
    /// silicon is present.
    ///
    /// <para>
    /// Found on merlin, 2026-08-16: with the hardware present and Wi-Fi on, every
    /// <c>addLocalService</c> and <c>discoverServices</c> came back <c>reason=0</c> — the framework's
    /// bare "internal error", which is what it returns when the app lacks location permission. It
    /// never mentions permissions. So the chip read as available, the user picked it, and nothing
    /// happened, forever, with the only clue buried in logcat.
    /// </para>
    ///
    /// <para>
    /// A radio that reports itself available and then does nothing is worse than one that reports
    /// itself unavailable, because there is nothing for the person holding the phone to do about it.
    /// </para>
    /// </summary>
    public bool IsAvailable =>
        HasFeature && _manager is not null && !_disposed && Blocker is null;

    /// <inheritdoc />
    public string? UnavailableReason =>
        !HasFeature ? "this phone has no Wi-Fi Direct"
        : _manager is null ? "Wi-Fi Direct is unavailable"
        : Blocker;

    /// <inheritdoc />
    /// <remarks>The hardware being absent is final; a permission or a settings toggle is not.</remarks>
    public bool IsFixable => HasFeature && _manager is not null && Blocker is not null;

    /// <inheritdoc />
    public bool NeedsPermission => HasFeature && _manager is not null && !RadioPermissions.NearbyWifi;

    /// <summary>
    /// What is stopping this radio from working, in the words of someone holding the phone — or null
    /// when nothing is.
    /// </summary>
    private static string? Blocker
    {
        get
        {
            if (!RadioPermissions.NearbyWifi)
                return RadioPermissions.Missing;

            // Below API 33 the discovery stack returns nothing at all unless Location is switched on
            // — not an error, just silence, which is the hardest kind of failure to find.
            if (global::Android.OS.Build.VERSION.SdkInt < global::Android.OS.BuildVersionCodes.Tiramisu &&
                !RadioPermissions.LocationServicesOn)
                return "Android needs Location switched on to find phones over Wi-Fi";

            return null;
        }
    }

    private static bool HasFeature =>
        global::Android.App.Application.Context.PackageManager?
            .HasSystemFeature(global::Android.Content.PM.PackageManager.FeatureWifiDirect) == true;
    public long MaxBandwidthBps => 250_000_000;   // ~250 Mbps practical
    public int MaxRangeMeters => 200;
    public int PowerCostRelative => 6;             // higher than BLE, lower than cellular
    public int MaxConcurrentPeers => 8;

    public event Action<string, byte[]>? DataReceived;

    /// <summary>Raised with the peer UHID once a peer completes the handshake and is linked.</summary>
    public event Action<string>? PeerLinked;

    /// <summary>Raised with a human-readable status line for the UI's radio log.</summary>
    public event Action<string>? Status;

    /// <summary>The group is gone. Whoever brought it up decides whether to bring it back.</summary>
    public event Action? GroupLost;

    /// <summary>
    /// This node''s address for the current epoch. A rotating id, not an identity: unlinkable across
    /// epochs to anyone without the routing key, so a scanner sitting in a room cannot build a list
    /// of who was there.
    /// </summary>
    private string CurrentAddress() =>
        AetherNet.Identity.EphemeralRoutingId.Derive(_routingKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    private void EnsureInitialized()
    {
        if (_channel is not null) return;
        if (_manager is null) { L("⚠ no Wi-Fi Direct manager to initialise"); return; }

        _channel = _manager.Initialize(_context, Looper.MainLooper, null);
        if (_channel is null) { L("⚠ Wi-Fi Direct refused to open a channel"); return; }

        _receiver = new Receiver(this);
        var filter = new IntentFilter();
        filter.AddAction(WifiP2pManager.WifiP2pStateChangedAction);
        filter.AddAction(WifiP2pManager.WifiP2pPeersChangedAction);
        filter.AddAction(WifiP2pManager.WifiP2pConnectionChangedAction);
        filter.AddAction(WifiP2pManager.WifiP2pThisDeviceChangedAction);
        _context.RegisterReceiver(_receiver, filter);
        L("radio initialised");
    }

    /// <summary>
    /// Bring the radio up, advertise the AetherNet DNS-SD service, and discover it. When a peer
    /// advertising our service is found (never a printer/router), connect(). Both phones do
    /// exactly this, so they mutually invite each other and the framework forms a group with no
    /// system dialog and no wrong-device pairing — and no fragile autonomous Group Owner.
    /// </summary>
    public void Link()
    {
        if (_manager is null) { L("Wi-Fi Direct unavailable on this device"); return; }

        // Say why, rather than calling into a framework that will refuse every request with a bare
        // "internal error" and leave the radio looking merely broken.
        if (Blocker is { } blocker) { L($"can't link — {blocker}"); return; }

        // Linking twice is not linking harder. Every call used to start another rediscovery loop, and
        // two loops restart the find twice as often — which is how the app ended up interrupting its
        // own search before it could finish. Picking the radio and then tapping Connect was enough to
        // do it.
        if (Interlocked.Exchange(ref _linkStarted, 1) == 1)
        {
            L("already linking");
            return;
        }

        // Nothing is discovered and nothing is advertised. The group's name and passphrase are worked
        // out from the contact list by FastRadioService — both phones reach the same answer with
        // nothing passing between them — so all this has to do is make sure the radio is awake and not
        // still sitting in a group from a previous run.
        //
        // Four measured attempts went the other way first. Service discovery never completed between
        // these handsets: both answered queries and neither received the reply, because both ends
        // free-run p2p_find and every query landed while the other was mid-search. The supplicant said
        // so plainly — "Service Discovery Query TX callback: success=0". Sending the credentials over
        // the link instead only moved the problem, since they needed the radio they were for.
        EnsureInitialized();
        _ = LeaveAnyStaleGroupAsync();
        L("radio up — the group comes from the Circle, not from a search");
    }

    public async Task<WifiDirectCredentials?> HostAsync(CancellationToken cancellationToken = default) =>
        await HostAsync(null, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Create the group, using the credentials the whole Circle can already work out.
    /// </summary>
    /// <param name="wanted">
    ///   The name and passphrase to host under, or null to let the framework choose.
    ///   <para>
    ///   Choosing them is what removes discovery from the problem entirely. When the framework picks,
    ///   the credentials exist only on this phone and have to reach the others somehow — which needs a
    ///   radio, which is the thing being brought up. Naming them ourselves means the other phones
    ///   derived the same answer before anybody switched a radio on.
    ///   </para>
    /// </param>
    public Task<WifiDirectCredentials?> HostAsync(WifiDirectCredentials? wanted,
        CancellationToken cancellationToken = default) => HostAsync(wanted, cancellationToken, rung: 0, busy: 0);

    /// <param name="rung">
    ///   How far down the channel ladder we are. Advances only when the radio refuses the CHANNEL.
    /// </param>
    /// <param name="busy">
    ///   How many times the radio has said "not yet". Advances only on Busy, and must NOT cost a rung:
    ///   a busy refusal says nothing whatever about the channel that was asked for.
    /// </param>
    /// <remarks>
    /// These were one counter, and that was a bug with a visible symptom. Measured: 5180, 5240 and
    /// 5745 were each refused with Busy — the framework still tidying up the previous operation — and
    /// every one of those refusals burned a channel. The group ended on 2.4GHz, which costs the other
    /// phone its Wi-Fi, having never had a clean attempt at 5GHz at all.
    /// </remarks>
    private async Task<WifiDirectCredentials?> HostAsync(WifiDirectCredentials? wanted,
        CancellationToken cancellationToken, int rung, int busy)
    {
        if (_manager is null) { L("can't host — this phone has no Wi-Fi Direct manager"); return null; }
        if (Blocker is { } blocker) { L($"can't host — {blocker}"); return null; }

        EnsureInitialized();
        if (_channel is null) { L("can't host — no channel to the radio"); return null; }

        // A group already open here is the wrong one — it may be from a previous run, with credentials
        // nobody has. Start clean.
        await LeaveAsync().ConfigureAwait(false);

        // Searching while creating is a collision, and there is nothing left to search for. Awaited,
        // because issuing createGroup while this is still in flight is what BUSY means.
        await P2pAsync("stopPeerDiscovery", l => _manager.StopPeerDiscovery(_channel, l)).ConfigureAwait(false);

        // BUSY is the framework saying "not yet", not "no".
        //
        // Android serialises every Wi-Fi P2P operation on the channel, and issuing the next before the
        // last has finished is refused with reason 2. Tearing down an old group, stopping discovery
        // and creating a group all in a row is exactly that sequence — measured here as
        // "cancelConnect failed (Busy)", "removeGroup failed (Busy)", "stopPeerDiscovery failed
        // (Busy)", "createGroup failed reason=2", one after another, and the group never formed.
        //
        // So it waits and asks again. A transient refusal treated as a permanent one is how a radio
        // that works looks broken.

        bool created;
        if (WifiDirectCredentials.IsUsable(wanted) && CanNameTheGroup)
        {
            // Ask for as much of the channel as the radio will accept, stepping DOWN rather than
            // giving up.
            //
            // This used to ask once and then drop every preference, and that is what cost the friend
            // joining their internet. Measured: this phone's Wi-Fi was on 5500MHz — a radar channel a
            // group owner is barred from — so we asked for the 5GHz band, the radio refused, and the
            // retry asked for nothing at all. The group landed on 2.4GHz against a 5GHz house network,
            // and a phone has one radio, so theirs had to leave the network to follow us.
            //
            // Each rung down costs the other phone more: the same channel costs nothing, the same band
            // costs a channel change, the other band costs them their Wi-Fi.
            var ladder = GroupChannel.Ladder(_station.Known > 0
                ? _station.Known
                : await WaitForStationAsync(cancellationToken).ConfigureAwait(false));

            var chosen = ladder[Math.Min(rung, ladder.Length - 1)];

            var builder = new WifiP2pConfig.Builder()
                .SetNetworkName(wanted!.NetworkName)
                .SetPassphrase(wanted.Passphrase);

            // Past the last channel, ask for the BAND and let the radio pick within it.
            //
            // Some drivers refuse an exact 5GHz frequency for a group owner while still accepting the
            // band — measured here, 5180, 5240 and 5745 each came back Error while 2437 was accepted,
            // so the API works and the refusals are about the value. This is the last thing to try
            // before concluding the phone cannot host in the other phone's band.
            if (rung >= ladder.Length)
            {
                L("no single channel was accepted — asking for the band and letting the radio choose");
                builder.SetGroupOperatingBand((global::Android.Net.Wifi.P2p.Frequency)GroupOwnerBand5Ghz);
            }
            else
            {
                L($"hosting on {GroupChannel.Describe(chosen, _station.Known)}");
                builder.SetGroupOperatingFrequency(chosen);
            }

            L($"creating {wanted.NetworkName} — the name this Circle already knows");
            var config = builder.Build();
            created = await P2pAsync("createGroup", l => _manager.CreateGroup(_channel, config, l)).ConfigureAwait(false);
        }
        else
        {
            L("creating a group to host");
            created = await P2pAsync("createGroup", l => _manager.CreateGroup(_channel, l)).ConfigureAwait(false);
        }

        if (!created)
        {
            // A plain refusal is most likely the channel we asked for, so step DOWN the ladder rather
            // than abandoning the preference altogether.
            //
            // Dropping it outright is what cost the joining phone its internet: one refusal and the
            // group went wherever the framework liked, which was the other band. Each rung is still a
            // preference, and every one of them is better for the other phone than no preference.
            // Busy is about pace. Anything else is about the channel. They are handled separately
            // because conflating them walks the ladder for reasons that have nothing to do with it.
            if (LastFailure == BusyReason)
            {
                if (busy >= BusyRetries) return null;

                L($"the radio is still busy — asking again in a moment ({busy + 1}/{BusyRetries})");
                await Task.Delay(BusyBackoff * (busy + 1), cancellationToken).ConfigureAwait(false);
                return await HostAsync(wanted, cancellationToken, rung, busy + 1).ConfigureAwait(false);
            }

            // One past the last channel is the band-level attempt; only give up after that.
            if (rung <= GroupChannel.Ladder(_station.Known).Length - 1)
            {
                // Wait before asking again, because the refusal may be about pace rather than channel.
                //
                // Android serialises every P2P operation and answers "Busy" when the last one has not
                // finished. Measured: the whole ladder ran in 100ms — four attempts about 15ms apart,
                // each preceded by "removeGroup failed (Busy)" — so every rung was refused by a
                // framework still tidying up the previous one, and the channel it was refusing had
                // nothing to do with it. Walking the ladder without pacing turned one retry into four
                // and made the radio worse, not better.
                await Task.Delay(BusyBackoff, cancellationToken).ConfigureAwait(false);

                L("the radio refused that channel — trying the next one down");
                return await HostAsync(wanted, cancellationToken, rung + 1, busy).ConfigureAwait(false);
            }

            return null;
        }

        // The group exists but its details are not immediately readable; ask until they are.
        for (var read = 0; read < 20 && !cancellationToken.IsCancellationRequested; read++)
        {
            if (await ReadGroupAsync(cancellationToken).ConfigureAwait(false) is { } credentials)
            {
                _groupFormed = true;
                L($"hosting {credentials.NetworkName}");

                // Start listening HERE, rather than waiting to be told.
                //
                // The server used to start only from the CONNECTION_CHANGED broadcast, and that
                // broadcast is not guaranteed to arrive for a group this process did not watch form.
                // Reinstalling is exactly that case: the previous process is killed while it owns a
                // group, the new one adopts or recreates it and reads its credentials perfectly well —
                // and never hears the announcement, so it hosts a group it is not listening on. The
                // other phone joins, dials, and is refused every few seconds while both ends agree
                // they are in the same group. Restarting the app "fixed" it purely because that made
                // the broadcast fire again.
                //
                // RunServerAsync is guarded by an Interlocked flag, so being called from both places
                // starts one server and no more.
                _ = Task.Run(RunServerAsync);
                return credentials;
            }
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        L("created a group but could not read its credentials");
        return null;
    }

    /// <inheritdoc />
    public LinkQuality Quality { get; } = new();

    private static TimeSpan Since(long timestamp) =>
        System.Diagnostics.Stopwatch.GetElapsedTime(timestamp);

    /// <summary>
    /// The channel this phone's ordinary Wi-Fi is on, or 0 when it is not associated to anything.
    /// </summary>
    /// <remarks>
    /// Zero is the right answer for "not on Wi-Fi": with no access point to share a radio with there
    /// is nothing to match, and pinning the group to a channel for no reason only takes away the
    /// framework's freedom to pick a good one.
    /// </remarks>
    private int StationFrequencyMhz()
    {
        try
        {
            if (_context.GetSystemService(Context.WifiService) is not global::Android.Net.Wifi.WifiManager wifi)
                return 0;

            // Through the remembered channel, always. The clamp below turns a disconnected radio's
            // -1 into a 0 that reads like an answer, and 0 at this call site means "put the group
            // wherever you like" — which is how a guest ends up losing the network they were on.
            return _station.Best(wifi.ConnectionInfo?.Frequency ?? 0);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read the station channel");
            return 0;
        }
    }

    /// <summary>
    /// Give the phone's own Wi-Fi a moment to reassociate, and report the channel it lands on.
    /// </summary>
    /// <remarks>
    /// Returns 0 when it does not come back — a phone genuinely not on Wi-Fi has no channel to share,
    /// and waiting longer for one would only delay a group that is going to form anyway.
    /// </remarks>
    /// <summary>
    /// The channel this phone's Wi-Fi was last genuinely on.
    /// </summary>
    /// <remarks>
    /// Held for the life of the service so a reading taken before we own the radio survives being
    /// asked again after we do — which is every time we host.
    /// </remarks>
    private readonly StationChannel _station = new();

    private async Task<int> WaitForStationAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + StationWait;
        var announced = false;

        while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
        {
            var frequency = StationFrequencyMhz();
            if (frequency > 0) return frequency;

            if (!announced)
            {
                L("waiting for this phone's Wi-Fi to come back before choosing a channel");
                announced = true;
            }
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }

        // Out of time. If this phone was ever seen on a real channel, that is a far better answer
        // than none — asking for nothing puts the group on a default channel, and the phone that
        // joins it has to leave whatever network it was on to follow.
        var remembered = StationFrequencyMhz();
        if (remembered > 0) L($"station still down — using the {remembered}MHz it was last on");
        return remembered;
    }

    /// <summary>
    /// How long to wait for the station. Long enough for a reassociation, short enough that a phone
    /// with no Wi-Fi at all is not kept waiting for one.
    /// </summary>
    private static readonly TimeSpan StationWait = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Whether Wi-Fi Direct is allowed to host a group on this channel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 2.4GHz is always fine. In 5GHz, the band from 5260 to 5720MHz — channels 52 through 144 — is
    /// shared with weather and military radar, and regulators require a device to listen for radar
    /// before transmitting and to vacate if it hears any. A Wi-Fi Direct group owner cannot do that,
    /// so it is simply not permitted there.
    /// </para>
    /// <para>
    /// Worth checking rather than just asking: the framework does not refuse an illegal channel, it
    /// ignores the request and puts the group wherever it likes — which is how a request for 5500MHz
    /// became a group on 2437MHz with nothing said about it.
    /// </para>
    /// </remarks>
    /// <summary>WifiP2pConfig.GROUP_OWNER_BAND_5GHZ. Named rather than left as a bare 2.</summary>
    private const int GroupOwnerBand5Ghz = 2;

    private static bool CanHostOn(int frequencyMhz) =>
        frequencyMhz is (>= 2400 and <= 2500) or (>= 5000 and < 5260) or (> 5720 and <= 5900);

    /// <summary>
    /// Whether this phone can own a group without giving up the Wi-Fi it is on.
    /// </summary>
    /// <remarks>
    /// Off Wi-Fi (station channel 0) there is nothing to lose. On a channel a group owner may use, the
    /// group follows the station onto it and both live on one radio — <see cref="StationFrequencyMhz"/>
    /// and <see cref="WaitForStationAsync"/> are the whole of that. It is only when the station sits on a
    /// channel no owner may use — a DFS/radar channel like the 5580MHz this pair was measured on — that
    /// hosting has to move the group away and, on hardware without cross-band station+P2P concurrency,
    /// drops the station with it. Then this is the wrong phone to host, and
    /// <see cref="FastRadioService"/> hands the role to a peer that can keep its Wi-Fi.
    /// </remarks>
    public bool CanHostWithoutLosingWifi
    {
        get
        {
            var sta = StationFrequencyMhz();
            return sta <= 0 || CanHostOn(sta);
        }
    }

    /// <summary>
    /// Whether this Android lets the group be named. <c>createGroup(config)</c> arrived at API 29, and
    /// below it the framework picks — which puts that phone back to needing the credentials delivered.
    /// </summary>
    /// <summary>How long to wait for a group to actually form after connect() has been accepted.</summary>
    /// <summary>
    /// Run one Wi-Fi P2P operation and wait for the framework to finish it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Android serialises every P2P operation on the channel. Issuing the next before the last has
    /// called back is refused with BUSY — and because we then issue another, and another, the refusals
    /// never stop. Measured on the P30: <c>removeGroup</c>, <c>stopPeerDiscovery</c> and
    /// <c>createGroup</c> all returned Busy on every attempt for fifty seconds straight, through four
    /// retries, while the app kept firing them over the top of each other.
    /// </para>
    /// <para>
    /// That looked like a radio refusing to work and was the app jamming itself. Everything goes
    /// through here now: one at a time, each waited for, with a timeout so a callback the framework
    /// never delivers cannot wedge the queue behind it.
    /// </para>
    /// </remarks>
    private async Task<bool> P2pAsync(string op, Action<WifiP2pManager.IActionListener> issue,
        TimeSpan? timeout = null)
    {
        if (_manager is null || _channel is null) return false;

        await _p2p.WaitAsync().ConfigureAwait(false);
        try
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failed = 0;

            issue(new ActionListener(op, _logger,
                onFailure: r => { failed = r; done.TrySetResult(false); },
                onSuccess: () => done.TrySetResult(true)));

            var ok = await done.Task.WaitAsync(timeout ?? OperationTimeout).ConfigureAwait(false);
            LastFailure = ok ? 0 : failed;
            return ok;
        }
        catch (TimeoutException)
        {
            // The framework never answered. Carrying on is better than never issuing anything again,
            // and the operation may well have taken effect anyway.
            L($"{op} did not answer in {(timeout ?? OperationTimeout).TotalSeconds:0}s");
            LastFailure = 0;
            return false;
        }
        finally
        {
            _p2p.Release();
        }
    }

    /// <summary>Why the last operation failed, or 0. Read straight after a P2pAsync that returned false.</summary>
    private int LastFailure { get; set; }

    /// <summary>One P2P operation at a time, across the whole radio.</summary>
    private readonly SemaphoreSlim _p2p = new(1, 1);

    /// <summary>
    /// How long to wait for a callback before deciding the framework has swallowed it.
    /// </summary>
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(8);

    /// <summary>WifiP2pManager.BUSY. The framework is mid-operation, not refusing.</summary>
    private const int BusyReason = 2;

    /// <summary>How many times to wait out a busy radio before giving up on this round.</summary>
    private const int BusyRetries = 4;

    /// <summary>Grows with each attempt, so a radio that needs a moment gets one.</summary>
    private static readonly TimeSpan BusyBackoff = TimeSpan.FromMilliseconds(1200);

    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan JoinPoll = TimeSpan.FromMilliseconds(500);

    /// <summary>Whether this phone is in a Wi-Fi Direct group right now.</summary>
    public bool IsInGroup => _groupFormed;

    private static bool CanNameTheGroup =>
        global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.Q;

    private Task<WifiDirectCredentials?> ReadGroupAsync(CancellationToken cancellationToken)
    {
        if (_manager is null || _channel is null) return Task.FromResult<WifiDirectCredentials?>(null);

        var read = new TaskCompletionSource<WifiDirectCredentials?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _manager.RequestGroupInfo(_channel, new GroupInfoListener(group =>
        {
            var credentials = group is { NetworkName: { } ssid, Passphrase: { } pass }
                ? new WifiDirectCredentials(ssid, pass)
                : null;
            read.TrySetResult(WifiDirectCredentials.IsUsable(credentials) ? credentials : null);
        }));

        return read.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken)
            .ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null, TaskScheduler.Default);
    }

    /// <summary>
    /// Join a named group directly.
    ///
    /// <para>
    /// Naming the network and its passphrase is what makes this dialog-free: Android has nothing to ask
    /// the user about, because nothing is being negotiated. It also needs no discovery at all, which is
    /// the other half of what made the old path unreliable.
    /// </para>
    /// </summary>
    public async Task<bool> JoinAsync(WifiDirectCredentials credentials, CancellationToken cancellationToken = default)
    {
        if (_manager is null || !WifiDirectCredentials.IsUsable(credentials)) return false;
        if (Blocker is { } blocker) { L($"can't join — {blocker}"); return false; }

        EnsureInitialized();
        if (_channel is null) return false;

        await LeaveAsync().ConfigureAwait(false);

        // Searching and joining at the same time is the collision the old path kept losing to. Nothing
        // here needs discovery, so stop it.
        await P2pAsync("stopPeerDiscovery", l => _manager.StopPeerDiscovery(_channel, l)).ConfigureAwait(false);

        var config = new WifiP2pConfig.Builder()
            .SetNetworkName(credentials.NetworkName)
            .SetPassphrase(credentials.Passphrase)
            .Build();

        L($"joining {credentials.NetworkName}");
        if (!await P2pAsync("joinGroup", l => _manager.Connect(_channel, config, l),
                TimeSpan.FromSeconds(15)).ConfigureAwait(false))
        {
            if (LastFailure != 0) L($"join failed reason={LastFailure}");
            return false;
        }

        // Accepted is not joined.
        //
        // connect() answers as soon as the framework has taken the request, which it will happily do
        // for a group that does not exist yet — and then report groupFormed=False a few seconds later
        // with no further comment. Returning true there told the caller it was done, so the retry loop
        // above stopped retrying, and two phones sat four seconds out of step forever. Measured: one
        // joined at :28, the other created the group at :32.
        //
        // So wait for the group to actually form. The connection broadcast is what says so.
        for (var waited = TimeSpan.Zero; waited < JoinTimeout; waited += JoinPoll)
        {
            if (_groupFormed) return true;

            // Ask, rather than only wait. The broadcast is the usual way this arrives and it is not
            // the only way it can be known — and when it does not come, waiting for it is waiting
            // forever.
            AskWhereWeStand();
            await Task.Delay(JoinPoll, cancellationToken).ConfigureAwait(false);
        }

        L($"{credentials.NetworkName} did not form — it is probably not up yet");
        return false;
    }

    /// <summary>
    /// Ask the framework what this phone is currently part of, instead of waiting to be told.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything about connection state arrived on a single broadcast, and a broadcast is not
    /// guaranteed for a group this process did not watch form. Reinstalling is exactly that: the old
    /// process is killed owning a group, the new one adopts or recreates it, and never hears the
    /// announcement. The host then hosts a group it is not listening on, and the client sits in a
    /// group it never dials into — both perfectly convinced they are connected.
    /// </para>
    /// <para>
    /// Asking is cheap and it is idempotent: the server and the client loops are both guarded, so a
    /// repeated answer starts nothing twice.
    /// </para>
    /// </remarks>
    private void AskWhereWeStand()
    {
        if (_manager is null || _channel is null) return;

        try { _manager.RequestConnectionInfo(_channel, new ConnectionInfo(this)); }
        catch (Exception ex) { L($"could not ask about the connection ({ex.Message})"); }
    }

    /// <summary>Leave whatever group this phone is in, and wait for it to actually be gone.</summary>
    public async Task LeaveAsync()
    {
        if (_manager is null || _channel is null) return;

        // A failure here is usually "there is no group", which is the goal anyway.
        await P2pAsync("removeGroup", l => _manager.RemoveGroup(_channel, l),
            TimeSpan.FromSeconds(4)).ConfigureAwait(false);
    }

    /// <summary>
    /// Walk out of any Wi-Fi Direct group this phone is still in before trying to form a new one.
    /// <para>
    /// A group survives the app that made it. Both test phones were sitting in leftover groups from
    /// earlier runs, which is why each saw the other as <c>Connected</c> rather than <c>Available</c>
    /// — and a peer that already belongs to a group cannot be invited into another. Discovery looked
    /// perfectly healthy the whole time; there was simply nobody free to invite.
    /// </para>
    /// <para>
    /// Any outstanding invitation is cancelled for the same reason: a half-finished connect leaves
    /// the framework unwilling to start a new one.
    /// </para>
    /// </summary>
    /// <summary>
    /// Put the radio back to a clean state before doing anything with it.
    /// </summary>
    /// <remarks>
    /// Strictly in order and each awaited. Firing these together is what produced fifty seconds of
    /// BUSY on every operation — the framework was never given the chance to finish one.
    /// </remarks>
    private async Task LeaveAnyStaleGroupAsync()
    {
        if (_manager is null || _channel is null) return;

        await P2pAsync("cancelConnect", l => _manager.CancelConnect(_channel, l),
            TimeSpan.FromSeconds(4)).ConfigureAwait(false);

        var group = await ReadGroupAsync(CancellationToken.None).ConfigureAwait(false);
        if (group is not null)
            L($"leaving a leftover group ({group.NetworkName}) so this phone starts clean");

        await P2pAsync("removeGroup", l => _manager.RemoveGroup(_channel, l),
            TimeSpan.FromSeconds(4)).ConfigureAwait(false);
    }

    private sealed class GroupInfoListener(Action<WifiP2pGroup?> onGroup)
        : Java.Lang.Object, WifiP2pManager.IGroupInfoListener
    {
        public void OnGroupInfoAvailable(WifiP2pGroup? group) => onGroup(group);
    }


    /// <summary>
    /// Claim the right to start a connect attempt. Only one may be outstanding at a time, but an
    /// attempt that produced no outcome must not block every future one: Android calls connect()
    /// "successful" as soon as the invitation is sent, so if the peer never answers there is no
    /// callback at all and the flag would otherwise stay set for the life of the app — which is
    /// exactly why discovery kept reporting the peer while nothing ever tried to connect again.
    /// </summary>
    private bool TryBeginConnect()
    {
        lock (_peers)
        {
            if (DateTime.UtcNow < _nextConnectUtc) return false;      // backing off after a collision
            if (_connecting)
            {
                if (DateTime.UtcNow - _connectStartedUtc < ConnectTimeout) return false;
                L($"previous connect() went unanswered after {ConnectTimeout.TotalSeconds:0}s — retrying");
            }
            _connecting = true;
            _connectStartedUtc = DateTime.UtcNow;
            return true;
        }
    }

    /// <summary>
    /// Both phones invite at once and one of them gets BUSY, every time, because they are doing the
    /// same thing at the same moment. Back off by an amount derived from this device's own tag: the
    /// delay is fixed for a given phone but different between any two, so the symmetry breaks on its
    /// own without needing a MAC address — which Android masks anyway.
    /// </summary>
    /// <summary>
    /// Invite a peer — <b>without stopping the search first</b>.
    ///
    /// <para>
    /// This code used to call <c>stopPeerDiscovery()</c> before connecting, on the reasoning that
    /// Android refuses connect() while a find is running. It does not, and the stop was the thing
    /// breaking it. <c>WifiP2pService</c> validates the invitation against its own peer list:
    /// </para>
    /// <code>
    /// if (isConfigInvalid(config)) { loge("Dropping connect request " + config); … }
    /// // isConfigInvalid → true when mPeers.get(config.deviceAddress) == null
    /// </code>
    /// <para>
    /// and stopping the find <b>empties that list</b>. Our own log said so plainly and it took a while
    /// to read: <c>stopPeerDiscovery ok</c> was always followed by <c>0 peer(s) discovered</c>. So we
    /// were deleting the peer and then asking to connect to it, and being told <c>reason=0</c> —
    /// Android's anonymous "internal error", which here meant "who?".
    /// </para>
    /// <para>
    /// The framework stops the find itself as part of connecting. Ours was never needed, and racing it
    /// was the only reason a connection ever succeeded at all.
    /// </para>
    /// </summary>
    private void ConnectTo(string deviceAddress)
    {
        if (_manager is null || _channel is null || _groupFormed || _disposed) return;

        L($"inviting {deviceAddress}");
        var config = new WifiP2pConfig { DeviceAddress = deviceAddress };
        _manager.Connect(_channel, config, new ActionListener("connect", _logger,
            onFailure: r => BackOffAfterCollision($"failed reason={r}")));
    }

    private void BackOffAfterCollision(string reason)
    {
        var hash = 0;
        foreach (var c in _localUhid) hash = unchecked(hash * 31 + c);
        var wait = TimeSpan.FromMilliseconds(1500 + Math.Abs(hash % 4000));

        lock (_peers)
        {
            _connecting = false;
            _nextConnectUtc = DateTime.UtcNow + wait;
        }

        // Stopping the search to invite has emptied the peer list, so there is nothing left to retry
        // against. Treat the search as dead rather than waiting out a silence timer that is only
        // measuring our own teardown.
        _lastPeerNewsUtc = DateTime.MinValue;
        L($"connect() {reason} — standing off {wait.TotalMilliseconds:0}ms so we are not both calling at once");
    }




    /// <summary>
    /// Which of two phones creates the group.
    ///
    /// <para>
    /// The same shape of rule the app uses everywhere else: one both sides can evaluate alone, with no
    /// round trip and no way to disagree. Each advertises its rotating address and sees the other's,
    /// so ordering the two strings gives opposite answers on the two handsets, every time.
    /// </para>
    /// </summary>


    // ── Broadcast handling ─────────────────────────────────────────────────────

    /// <summary>Trace to logcat (tag AetherWFD), the ILogger, and the UI status line at once.</summary>
    private void L(string m)
    {
        global::Android.Util.Log.Info("AetherWFD", m);
        _logger.LogInformation("{Msg}", m);
        Status?.Invoke(m);
    }

    private void OnThisDeviceChanged(WifiP2pDevice? self)
    {
        if (self?.DeviceAddress is { } addr) { _thisDeviceAddress = addr; L($"this device address = {addr}"); }
    }

    private void OnConnectionChanged(WifiP2pInfo? info)
    {
        L($"connection changed: groupFormed={info?.GroupFormed} isGO={info?.IsGroupOwner}");
        if (info is null || !info.GroupFormed)
        {
            // The invitation came to nothing. Release the latch immediately rather than waiting out
            // the timeout, so the next service sighting can try again.
            _connecting = false;
            if (_groupFormed) OnGroupLost();
            return;
        }
        _groupFormed = true;
        _connecting = false;
        if (info.IsGroupOwner)
        {
            L("role: Group Owner — starting TCP server");
            _ = Task.Run(RunServerAsync);
        }
        else
        {
            var go = info.GroupOwnerAddress?.HostAddress ?? "192.168.49.1";
            L($"role: Client — dialing GO {go}");
            _ = Task.Run(() => RunClientAsync(go));
        }
    }

    /// <summary>
    /// The group we were in has gone. Put the radio back to how it was before it formed.
    ///
    /// <para>
    /// This was missing entirely, and it is why a single bad group formation ended the radio for the
    /// rest of the app's life. <see cref="_groupFormed"/> was set when the group came up and never
    /// cleared, and the search loop runs <c>while (!_groupFormed)</c> — so the moment a group formed
    /// and collapsed, this phone stopped looking for anyone, permanently and silently. Watched on
    /// device 2026-08-17: the group formed, the TCP server started, it was gone 160ms later, and
    /// neither phone ever searched again. The radio looked idle because it <b>was</b> idle.
    /// </para>
    ///
    /// <para>
    /// A group collapsing is ordinary — the other phone walks away, sleeps, or the negotiation loses a
    /// race. It has to be survivable, not terminal.
    /// </para>
    /// </summary>
    private void OnGroupLost()
    {
        _groupFormed = false;

        try { _server?.Stop(); } catch { }
        _server = null;

        foreach (var link in _peers.Values)
            try { link.Client.Dispose(); } catch { }
        _peers.Clear();

        L("the group went away");

        // Nothing to restart. The group is derived, not found, so FastRadioService simply hosts or
        // joins it again — and it does not need this radio's help to work out which.
        GroupLost?.Invoke();
    }

    /// <summary>
    /// Accept clients, for as long as this phone owns the group.
    /// </summary>
    /// <remarks>
    /// Guarded, because the connection broadcast fires more than once for the same group and each
    /// firing used to start another server. The second bind fails — the port is already ours — and in
    /// failing it overwrote the field the first accept loop was reading from, so the working server
    /// exited and the group owner stopped listening inside a group it was still hosting. The client on
    /// the other side saw "Connection refused" every three seconds while both phones agreed they were
    /// in the same group.
    /// </remarks>
    private async Task RunServerAsync()
    {
        if (Interlocked.Exchange(ref _serverRunning, 1) == 1) return;

        try
        {
            _server = new TcpListener(IPAddress.Any, TcpPort);
            _server.Start();
            L($"GO: TCP server listening on {TcpPort}");
            while (!_disposed)
            {
                var client = await _server.AcceptTcpClientAsync().ConfigureAwait(false);
                Tighten(client);
                _ = Task.Run(async () =>
                {
                    using (client) await HandleSocketAsync(client).ConfigureAwait(false);
                });
            }
        }
        catch (Exception ex) when (!_disposed) { L($"GO: server stopped ({ex.Message})"); }
        finally
        {
            Interlocked.Exchange(ref _serverRunning, 0);
        }
    }

    /// <summary>
    /// Dial the group owner, and keep dialling for as long as we are in its group.
    ///
    /// <para>
    /// A group and a connection are not the same thing, and this is where that bites. Android keeps
    /// the group up perfectly happily while the TCP socket across it dies — the owner restarts its
    /// server, the client's socket goes with it, and the group reports itself formed throughout. One
    /// dial attempt meant the client then sat inside a healthy group with nowhere to send: measured as
    /// "app→radio 149B on Wi-Fi Direct linked=False sent=False" while both phones agreed they were in
    /// DIRECT-RYZ4HH1Y9.
    /// </para>
    ///
    /// <para>
    /// So it redials. The owner's server may not be listening the instant the group forms — it is
    /// starting at the same moment we are connecting — and it may restart later; neither is a reason
    /// to give up on a group we are still in.
    /// </para>
    /// </summary>
    private async Task RunClientAsync(string goAddress)
    {
        if (Interlocked.Exchange(ref _clientRunning, 1) == 1) return;

        try
        {
            while (!_disposed && _groupFormed)
            {
                try
                {
                    using var client = new TcpClient();
                    Tighten(client);
                    await client.ConnectAsync(IPAddress.Parse(goAddress), TcpPort).ConfigureAwait(false);
                    L("client: TCP connected to GO");
                    await HandleSocketAsync(client).ConfigureAwait(false);
                    if (!_disposed && _groupFormed) L("client: connection to GO ended — redialling");
                }
                catch (Exception ex) when (!_disposed)
                {
                    L($"client: could not reach the GO ({ex.Message}) — retrying");
                }

                if (!_disposed && _groupFormed)
                    await Task.Delay(RedialAfter).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _clientRunning, 0);
        }
    }

    /// <summary>How long to wait before dialling the group owner again.</summary>
    private static readonly TimeSpan RedialAfter = TimeSpan.FromSeconds(3);

    private int _clientRunning;
    private int _serverRunning;

    private async Task HandleSocketAsync(TcpClient client)
    {
        var stream = client.GetStream();
        // Handshake: announce our rotating address. Who we are arrives later, inside the session.
        await WriteFrameAsync(stream, System.Text.Encoding.UTF8.GetBytes("ERID:" + CurrentAddress())).ConfigureAwait(false);
        string? peerUhid = null;
        var heard = 0L;
        try
        {
            while (!_disposed)
            {
                var frame = await ReadFrameAsync(stream).ConfigureAwait(false);
                if (frame is null) break;
                if (peerUhid is null && frame.Length > 5 &&
                    System.Text.Encoding.UTF8.GetString(frame, 0, 5) == "ERID:")
                {
                    peerUhid = System.Text.Encoding.UTF8.GetString(frame, 5, frame.Length - 5);
                    var link = new PeerLink(client, stream);
                    _peers[peerUhid] = link;

                    // One sender per peer, draining its lanes for as long as the socket lives.
                    var who = peerUhid;
                    _ = Task.Run(() => PumpLanesAsync(who, link));
                    L($"linked with {peerUhid}");
                    CarryMedia(peerUhid, client);
                    PeerLinked?.Invoke(peerUhid);
                    continue;
                }
                if (peerUhid is null) continue;

                // Counted, and said now and then, because a packet that leaves one phone and never appears
                // on the other is otherwise indistinguishable from one that was never sent — and both ends
                // reported success while a message quietly went nowhere. Not every frame: each line is this
                // radio's Status, which the mesh passes on to every app as a change, and fifty frames a
                // second in a call drowned Aether's screens (AngelDust, 2026-12-10). The first few and every
                // hundredth, as the Wi-Fi Aware link says its own.
                heard++;
                if (heard <= 3 || heard % 100 == 0) L($"◀ frame {heard}: {frame.Length}B from {peerUhid}");
                DataReceived?.Invoke(peerUhid, frame);
            }
        }
        catch (Exception ex) when (!_disposed) { L($"socket to {peerUhid ?? "a peer"} closed: {ex.Message}"); }
        finally
        {
            // The caller owns the socket. It disposed it here as well, which on the client path meant
            // the redial loop's `using` disposed something already gone.
            if (peerUhid is not null)
            {
                _peers.TryRemove(peerUhid, out _);

                // No connection, no datagrams: media to this peer waits for its next link.
                Volatile.Read(ref _media)?.Remove(peerUhid);
            }
        }
    }

    // ── Speech and pictures as datagrams ───────────────────────────────────────

    /// <summary>
    /// A call's speech and pictures as datagrams beside each link's connection, on UDP <see cref="TcpPort"/>, to a peer
    /// that has shown it hears them (<see cref="AetherNet.Transport.Datagrams.MediaDatagramChannel"/> says why). Opened
    /// with the first link, on the owner and the clients alike; let go with the radio.
    /// </summary>
    private AetherNet.Transport.Datagrams.MediaDatagramChannel? _media;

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

    /// <summary>A peer's link is up: carry its speech and pictures as datagrams too, to its address in the group, once it shows it hears them.</summary>
    private void CarryMedia(string peer, TcpClient client)
    {
        if (client.Client.RemoteEndPoint is not IPEndPoint remote) return;
        Media()?.Add(peer, new IPEndPoint(remote.Address, TcpPort));
    }

    // ── ITransportService send/query ────────────────────────────────────────────

    public Task<bool> SendAsync(string peerUhid, byte[] data, CancellationToken cancellationToken = default) =>
        SendAsync(peerUhid, data, SendLane.Interactive, cancellationToken);

    /// <summary>
    /// Put a packet in its lane. The sender drains real-time first, then interactive, then bulk.
    /// </summary>
    public Task<bool> SendAsync(string peerUhid, byte[] data, SendLane lane,
        CancellationToken cancellationToken = default)
    {
        if (!_peers.TryGetValue(peerUhid, out var link))
        {
            L($"▶ nowhere to send {data.Length}B — {peerUhid} is not one of the {_peers.Count} linked");
            Quality.Record(data.Length, TimeSpan.Zero, sent: false);
            return Task.FromResult(false);
        }

        // Speech and pictures as datagrams to a peer that has shown it hears them: nothing waits behind a lost one and
        // nothing is acknowledged. What the datagrams will not take goes into its lane as before.
        if (lane is SendLane.RealTime or SendLane.Video && Volatile.Read(ref _media) is { } media && media.CanSend(peerUhid))
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (media.Send(peerUhid, data, speech: lane == SendLane.RealTime))
            {
                Quality.Record(data.Length, Since(started), sent: true);
                return Task.FromResult(true);
            }
        }

        var queue = link.Lanes[(int)lane];
        queue.Enqueue(data);

        // Video and bulk are bounded; speech and everything a person is waiting on are not.
        //
        // Video was in the unbounded real-time lane, on the reasoning that real-time traffic is small
        // and rare. Voice is. Video is 3.6 to 4.8 kilobytes twenty times a second in both directions,
        // and on a link that cannot carry that, an unbounded queue does not drop a single frame — it
        // delivers all of them late, and the lateness grows for as long as the call lasts. Dropping
        // the oldest is the only answer that keeps a picture current, and it costs nothing: a frame
        // whose moment has passed is discarded by the far side anyway.
        if (PacketPriority.MayDropOldest(lane))
        {
            if (lane == SendLane.Video)
            {
                // Video drops in WHOLE GOPs, never one frame at a time.
                //
                // H.264 without temporal layering is a chain: every P-frame is decoded against the
                // one before it. Discarding the oldest frame and keeping the rest hands the far side
                // a chain with a link missing, and its decoder then accepts every subsequent frame
                // and produces NOTHING from them — silently, with no error to react to, until the
                // next keyframe. Dropping one frame at a time therefore keeps the chain permanently
                // broken while the queue keeps overflowing.
                //
                // Measured over a three-minute call: frames arriving fell 11.6/s to 4/s while frames
                // drawn fell 10.8/s to ZERO, with decodeErrors 0 throughout. The receiver was being
                // fed continuously and could not use any of it.
                //
                // Clearing the lane instead costs at most one keyframe interval — a second — and the
                // far side comes back cleanly rather than staying broken.
                if (queue.Count > PeerLink.VideoDepth)
                {
                    var dropped = 0;
                    while (queue.TryDequeue(out _)) dropped++;
                    L($"▶ video backed up — dropped {dropped} frames to the next keyframe");

                    // And counted as strain, so the picture is made smaller, and seen by the call, so it asks the camera
                    // for that keyframe now. Neither happened: the lane emptied itself again and again while the bitrate
                    // stayed at the top (PixieDust to AngelDust, 2026-12-11).
                    Quality.RecordDropped(dropped);
                }
            }
            else if (lane == SendLane.RealTime)
            {
                // Speech keeps its newest: what is older than PacketPriority.SpeechDepth frames is too late to hear.
                while (queue.Count > PacketPriority.SpeechDepth && queue.TryDequeue(out _)) { }
            }
            else
            {
                while (queue.Count > PeerLink.BulkDepth && queue.TryDequeue(out _)) { }
            }
        }

        link.Ready.Release();
        return Task.FromResult(true);
    }

    /// <summary>
    /// Drain one peer's lanes for as long as it is linked, strictly in priority order.
    /// </summary>
    /// <remarks>
    /// Deliberately not fair. A file has nobody waiting on any particular chunk and resumes if it is
    /// interrupted; speech has a deadline measured in tens of milliseconds and is worthless past it.
    /// Starving bulk while a call is in progress is the correct outcome, not a bug — the transfer
    /// carries on the moment the call ends.
    /// </remarks>
    /// <summary>
    /// Stop the kernel hiding congestion from us.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A TCP write returns as soon as the kernel has taken a copy, not when the radio has sent
    /// anything. With a default send buffer of a megabyte or more and video frames of ten kilobytes,
    /// a hundred frames can be sitting in the kernel — several seconds of video — while every write
    /// looks instant and the link reports no strain at all. The lane bound above is then meaningless:
    /// it keeps six frames, and the kernel keeps a hundred behind it.
    /// </para>
    /// <para>
    /// A small send buffer makes the write block when the radio is actually behind, which is what
    /// turns congestion into a measurement instead of a delay. NoDelay stops Nagle adding its own
    /// wait on top of frames that are already whole.
    /// </para>
    /// </remarks>
    private static void Tighten(TcpClient client)
    {
        try
        {
            client.NoDelay = true;

            // 16KB, and the number is a LATENCY budget rather than a throughput one.
            //
            // Whatever the kernel accepts, it will deliver — in order, eventually. So the send buffer
            // is exactly how much video is allowed to be in flight, and therefore how far behind the
            // far end is permitted to fall. Measured: video frames run about 4.5KB, so the 64KB this
            // started at held roughly fourteen of them, and at fifteen frames a second that is nine
            // tenths of a second of delay — which is precisely what a person watching described.
            //
            // 16KB is three or four frames, a quarter of a second. Small enough that a write blocks
            // while the radio is genuinely behind, which is what makes strain a measurement instead
            // of a delay, and small enough that the delay it does impose is not worth naming.
            client.SendBufferSize = 16 * 1024;
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Info("AetherWFD", "could not tighten the socket: " + ex.Message);
        }
    }

    private async Task PumpLanesAsync(string peerUhid, PeerLink link)
    {
        while (!_disposed && _peers.ContainsKey(peerUhid))
        {
            try { await link.Ready.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (ObjectDisposedException) { return; }

            byte[]? frame = null;
            for (var lane = 0; lane < PacketPriority.Lanes && frame is null; lane++)
                link.Lanes[lane].TryDequeue(out frame);
            if (frame is null) continue;

            // Timed across the whole write, because how long the wire takes to accept a frame is the
            // congestion signal everything else sizes itself from.
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                await WriteFrameAsync(link.Stream, frame).ConfigureAwait(false);
                Quality.Record(frame.Length, Since(started), sent: true);
            }
            catch (Exception ex)
            {
                L($"▶ send to {peerUhid} failed: {ex.Message}");
                Quality.Record(frame.Length, Since(started), sent: false);
                return;   // the socket is gone; the redial loop will build a new one
            }
        }
    }

    public async Task<bool> SendStreamAsync(string peerUhid, Stream stream, CancellationToken cancellationToken = default)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        return await SendAsync(peerUhid, ms.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    public bool IsConnected(string peerUhid) => _peers.ContainsKey(peerUhid);

    /// <summary>UHIDs of peers currently linked over this radio.</summary>
    public IReadOnlyCollection<string> ConnectedPeers => _peers.Keys.ToArray();

    // ── IRadio ──────────────────────────────────────────────────────────────────

    public bool IsLinked => !_peers.IsEmpty;
    public string? PeerTag => _peers.Keys.FirstOrDefault();

    /// <inheritdoc />
    /// <remarks>
    /// A group has one owner and several clients, so this radio genuinely holds several links at once
    /// — it is the one radio here that can be a relay.
    /// </remarks>
    public IReadOnlyCollection<string> Peers => _peers.Keys.ToArray();

    /// <inheritdoc />
    public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane)
        => SendAsync(peerAddress, data, lane);
    public Task<bool> SendAsync(byte[] data)
        => SendAsync(data, SendLane.Interactive);

    /// <inheritdoc />
    public Task<bool> SendAsync(byte[] data, SendLane lane)
        => PeerTag is { } p ? SendAsync(p, data, lane) : Task.FromResult(false);
    public void Stop() => Dispose();

    // ── Framing: [4-byte little-endian length][payload] ─────────────────────────

    private static async Task WriteFrameAsync(NetworkStream s, byte[] payload)
    {
        var header = new byte[4];
        BitConverter.TryWriteBytes(header, payload.Length); // little-endian on all supported platforms
        await s.WriteAsync(header).ConfigureAwait(false);
        await s.WriteAsync(payload).ConfigureAwait(false);
        await s.FlushAsync().ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadFrameAsync(NetworkStream s)
    {
        var header = await ReadExactAsync(s, 4).ConfigureAwait(false);
        if (header is null) return null;
        var len = BitConverter.ToInt32(header, 0);
        if (len <= 0 || len > 64 * 1024 * 1024) return null;
        return await ReadExactAsync(s, len).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadExactAsync(NetworkStream s, int count)
    {
        var buf = new byte[count];
        var off = 0;
        while (off < count)
        {
            var n = await s.ReadAsync(buf.AsMemory(off, count - off)).ConfigureAwait(false);
            if (n <= 0) return null;
            off += n;
        }
        return buf;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_receiver is not null) _context.UnregisterReceiver(_receiver); } catch { }
        try { _server?.Stop(); } catch { }
        foreach (var link in _peers.Values) link.Client.Dispose();
        _peers.Clear();
        Interlocked.Exchange(ref _media, null)?.Dispose();
        if (_manager is not null && _channel is not null)
            _manager.RemoveGroup(_channel, null);
    }

    /// <summary>
    /// One peer's socket, and the lock that keeps frames on it whole.
    ///
    /// <para>
    /// A frame is a length followed by a payload, written with three separate awaits. Two sends
    /// running at once interleave those writes, and the far side then reads a length out of the
    /// middle of somebody else's payload — so it closes the connection, and this side sees "Broken
    /// pipe" on a socket that was perfectly healthy a moment ago.
    /// </para>
    /// <para>
    /// It looked like a flaky radio, and it was not. Attachments send their chunks concurrently, so
    /// the moment anything larger than a text message crossed, the link tore itself down and rebuilt,
    /// over and over. Nothing about it was visible from either end except the reconnects.
    /// </para>
    /// </summary>
    private sealed record PeerLink(TcpClient Client, NetworkStream Stream)
    {
        public SemaphoreSlim Write { get; } = new(1, 1);

        /// <summary>
        /// One queue per lane, so speech never waits behind a file.
        /// </summary>
        /// <remarks>
        /// A single queue meant a 36KB attachment chunk held the wire for about a third of a second
        /// while every voice frame offered during it sat behind it. The call broke up for as long as
        /// anything was transferring, and no bitrate was low enough to help — the problem was the
        /// order, not the volume.
        /// </remarks>
        public System.Collections.Concurrent.ConcurrentQueue<byte[]>[] Lanes { get; } =
            [.. Enumerable.Range(0, PacketPriority.Lanes).Select(_ => new System.Collections.Concurrent.ConcurrentQueue<byte[]>())];

        /// <summary>Wakes the sender when something is queued.</summary>
        public SemaphoreSlim Ready { get; } = new(0);

        /// <summary>
        /// How much may wait in the bulk lane before the oldest is dropped. Attachments resume, so a
        /// dropped chunk is asked for again; an unbounded queue on a slow link is a phone running out
        /// of memory instead.
        /// </summary>
        public const int BulkDepth = 64;

        /// <summary>
        /// How many video frames may wait before the oldest is thrown away.
        /// </summary>
        /// <remarks>
        /// Six, which at twenty frames a second is about a third of a second of slack. Enough to ride
        /// out a brief stall in the radio; far too little to accumulate the delay that made a call
        /// feel like a recording. The alternative to dropping here is not a smoother picture — it is
        /// the same frames arriving later and later.
        /// </remarks>
        public const int VideoDepth = 6;
    }

    // ── Android listener/receiver adapters ──────────────────────────────────────

    private sealed class Receiver(AndroidWifiDirectTransportService owner) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            switch (intent?.Action)
            {
                case WifiP2pManager.WifiP2pConnectionChangedAction:
                    owner.OnConnectionChanged(
                        intent.GetParcelableExtra(WifiP2pManager.ExtraWifiP2pInfo) as WifiP2pInfo);
                    break;
                case WifiP2pManager.WifiP2pThisDeviceChangedAction:
                    owner.OnThisDeviceChanged(
                        intent.GetParcelableExtra(WifiP2pManager.ExtraWifiP2pDevice) as WifiP2pDevice);
                    break;
            }
        }
    }

    /// <summary>
    /// The framework answering "where do I actually stand", when asked rather than when it feels like
    /// announcing it.
    /// </summary>
    private sealed class ConnectionInfo(AndroidWifiDirectTransportService owner)
        : Java.Lang.Object, WifiP2pManager.IConnectionInfoListener
    {
        public void OnConnectionInfoAvailable(WifiP2pInfo? info)
        {
            // ONLY good news. A poll that comes back "no group" is not evidence a group has been
            // lost — it is routinely what the framework says a moment before it says otherwise, and
            // acting on it would tear down a working link. Loss stays the broadcast's job.
            if (info is { GroupFormed: true }) owner.OnConnectionChanged(info);
        }
    }

    private sealed class ActionListener(
        string op, ILogger logger, Action<int>? onFailure = null, Action? onSuccess = null)
        : Java.Lang.Object, WifiP2pManager.IActionListener
    {
        public void OnSuccess()
        {
            global::Android.Util.Log.Info("AetherWFD", $"{op} ok");
            onSuccess?.Invoke();
        }

        public void OnFailure(WifiP2pFailureReason reason)
        {
            global::Android.Util.Log.Warn("AetherWFD", $"{op} failed ({reason})");
            onFailure?.Invoke((int)reason);
        }
    }

}
#endif
