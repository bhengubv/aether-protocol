// SPDX-License-Identifier: MIT
#if ANDROID
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.Net.Wifi;
using Android.OS;
using AetherNet.Aware;
using AetherNetNodeService;
using AetherNetNodeService.Help;
using Java.Util;
using Microsoft.Extensions.Logging;
using AndroidApp = Android.App.Application;
using AndroidScanResult = Android.Bluetooth.LE.ScanResult;
using JavaPeers = AetherNet.Transport.Android.JavaPeers;
using WifiScanResult = Android.Net.Wifi.ScanResult;
// Aware and the node contract each name these, and MAUI brings its own Location: say which is meant.
using HelpAdvertForm = AetherNetNodeService.HelpAdvertForm;
using Location = Android.Locations.Location;

namespace AetherNetService;

/// <summary>
/// What this phone's radios hear, and the one thing Quiet help puts back on the air — both off a single Bluetooth
/// scan, because a second scan would cost the battery twice and tell us nothing more.
///
/// <para>
/// Listening only, except for Quiet help: the scan never connects, never pairs and never answers. It takes every
/// advert in the air rather than only AetherNet's, which is what lets Aware name a finder tag or a drone — and it
/// keeps a match-all filter in its filter list so Android goes on delivering results with the screen off.
/// </para>
/// </summary>
internal sealed class AndroidAwareRadio : IHelpRadio, AetherNetNodeService.Host.INodeAwareSource, IDisposable
{
    /// <summary>Android allows an app four Wi-Fi scans in two minutes; ask for one every half minute and stay inside it.</summary>
    private const int WifiEverySeconds = 30;

    /// <summary>Adverts arrive in bursts; hand them over in batches rather than one call per packet.</summary>
    private const int PumpEveryMs = 2_000;

    private readonly ILogger? _log;
    private readonly DeviceStore _devices;
    private readonly OperatorPath _walk = new();
    private readonly IReadOnlyList<Fleet> _fleets = StockSignatures.Fleets;
    private readonly object _gate = new();
    private readonly List<Observation> _heard = [];

    private BluetoothAdapter? _adapter;
    private BluetoothLeScanner? _scanner;
    private Scan? _scanCallback;
    private IList<ScanFilter>? _scanFilters;
    private ScanSettings? _scanSettings;
    private System.Threading.Timer? _restartScan;

    /// <summary>The scan, its restart and its stop, one at a time: the restart runs on a timer of its own.</summary>
    private readonly object _scanGate = new();
    private BluetoothLeAdvertiser? _advertiser;
    private LegacyAdvert? _legacy;
    private ExtendedAdvert? _extended;
    private BluetoothSwitch? _bluetoothSwitch;
    private WifiManager? _wifi;
    private LocationManager? _locations;
    private Fix? _fix;
    private System.Threading.Timer? _pump;
    private long _lastWifiAt;
    private long _said;
    private bool _running;
    private bool _disposed;

    public AndroidAwareRadio(ILogger? log = null, AetherNetNodeService.Host.WifiScanHold? scanHold = null)
    {
        _log = log;
        _scanHold = scanHold;
        _devices = new DeviceStore();
    }

    /// <summary>Asked before every Wi-Fi scan: while a call holds the radio, the scan waits (WifiScanHold says why).</summary>
    private readonly AetherNetNodeService.Host.WifiScanHold? _scanHold;

    /// <summary>Whether the last scan due was put off for a hold, so the log says it once when it starts and once when it ends.</summary>
    private bool _scanHeld;

    /// <summary>What this phone has heard around it.</summary>
    public DeviceStore Devices => _devices;

    /// <summary>This phone's own walk, which is what "moving with you" measures a radio's trail against.</summary>
    public OperatorPath Walk => _walk;

    /// <summary>Where this phone was when it last knew, for a help message it hears to be pinned to somewhere.</summary>
    public GpsSample? Here { get; private set; }

    /// <summary>The battery, as a help message would report it.</summary>
    public int? Battery { get; private set; }

    /// <inheritdoc />
    public event Action<RadioFacts, int?, GpsSample?>? Heard;

    /// <summary>Raised when what was heard changed enough for a screen to redraw.</summary>
    public event Action? Changed;

    /// <summary>
    /// Raised when Bluetooth is switched on or off — at the phone's prompt from a "Put it right", or anywhere else. What
    /// Quiet help can put on the air changes with it, and nothing in Quiet help hears that by itself.
    /// </summary>
    public event Action? Switched;

    /// <summary>Start listening. Says plainly when it cannot, rather than looking as though it is working.</summary>
    public void Start()
    {
        if (_running || _disposed)
        {
            return;
        }

        if (!Allowed(global::Android.Manifest.Permission.AccessFineLocation))
        {
            // Android hands out neither Bluetooth scan results nor Wi-Fi results without it, on every version the
            // service runs on. AetherNetService has no screen, so the person grants it in the phone's own settings.
            _log?.LogWarning("Aether Aware is not listening: it needs permission to find devices nearby");
            return;
        }

        _adapter = (AndroidApp.Context.GetSystemService(Context.BluetoothService) as BluetoothManager)?.Adapter;
        _wifi = AndroidApp.Context.GetSystemService(Context.WifiService) as WifiManager;
        _running = true;

        WatchBluetooth();
        StartBluetooth();
        StartPosition();
        ReadBattery();
        _pump = new System.Threading.Timer(_ => Pump(), null, PumpEveryMs, PumpEveryMs);
        _log?.LogInformation("Aether Aware is listening — every advert in the air, not only AetherNet's");

        // And say plainly what this phone can put back on the air for Quiet help, because that differs by phone and
        // decides whether a guardian standing next to the person hears them at all.
        foreach (var form in Enum.GetValues<HelpAdvertForm>())
        {
            _log?.LogInformation(
                "Quiet help on the air as {Form}: {Answer}", form, Can(form) ? "yes" : Why(form) ?? "no");
        }
    }

    /// <summary>
    /// Stop listening, and the help advert with it: the service's own shutdown. A Quiet help session that ends takes
    /// only its advert off the air (<see cref="IHelpRadio.Stop"/> below).
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }

            _running = false;
        }

        UnwatchBluetooth();
        StopBluetooth();
        StopPosition();
        _pump?.Dispose();
        _pump = null;
        _log?.LogInformation("Aether Aware has stopped listening");
    }

    // ── Quiet help on the air ────────────────────────────────────────────────

    /// <inheritdoc />
    public bool Can(HelpAdvertForm form)
    {
        var advertiser = Advertiser();
        if (advertiser is null || !Allowed(AdvertisePermission))
        {
            return false;
        }

        return form != HelpAdvertForm.AetherNet128 || Extended;
    }

    /// <inheritdoc />
    public string? Why(HelpAdvertForm form)
    {
        if (!Allowed(AdvertisePermission))
        {
            return "needs permission to find devices nearby";
        }

        if (Advertiser() is null)
        {
            return "Bluetooth is off, or this phone cannot advertise";
        }

        if (form == HelpAdvertForm.AetherNet128 && !Extended)
        {
            return "this phone's Bluetooth is too old for the longer advert (Bluetooth 5)";
        }

        return null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A permission to allow and a switched-off Bluetooth are both the person's to put right, on this phone's own
    /// pages. A phone with no Bluetooth advertising at all is not, and an app should not send anyone looking for it.
    /// </remarks>
    public bool CanBeAllowed => !Allowed(AdvertisePermission) || _adapter?.IsEnabled == false;

    /// <inheritdoc />
    public void Advertise(byte[] message, HelpAdvertForm form, ushort? registeredId = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var advertiser = Advertiser() ?? throw new InvalidOperationException("this phone cannot advertise");
        var uuid = form == HelpAdvertForm.Registered16
            ? Sig(registeredId ?? throw new InvalidOperationException("the standard advert needs a registered 16-bit service id"))
            : HelpAdvert.ServiceUuid;

        // Android composes the advert itself: a SIG-base UUID goes out as 2 bytes, ours as 16. The 23-byte payload
        // is the same either way, which is why a guardian reads both.
        var data = Advert(uuid, form == HelpAdvertForm.AetherNet128Pair ? message[..HelpAdvert.FirstHalf] : message);

        StopAdvertising();
        if (form == HelpAdvertForm.AetherNet128Pair)
        {
            // The rest goes in the scan response, which has its own 31 bytes. A listening phone asks for it as part
            // of an ordinary scan and is handed both halves as one reading, so this fits a phone with no Bluetooth 5.
            var rest = Advert(HelpAdvert.ServiceUuidRest, message[HelpAdvert.FirstHalf..]);
            var settings = new AdvertiseSettings.Builder()!
                .SetAdvertiseMode(AdvertiseMode.Balanced)!
                .SetConnectable(false)!
                .SetTxPowerLevel(AdvertiseTx.PowerHigh)!
                .Build()!;
            _legacy = new LegacyAdvert(this);
            advertiser.StartAdvertising(settings, data, rest, _legacy);
        }
        else if (form == HelpAdvertForm.AetherNet128)
        {
            // Past the 31 bytes a standard advert holds, so it needs Bluetooth 5's longer one.
            var parameters = new AdvertisingSetParameters.Builder()!
                .SetLegacyMode(false)!
                .SetConnectable(false)!
                .SetScannable(true)!
                .SetInterval(AdvertisingSetParameters.IntervalMedium)!
                .SetTxPowerLevel(AdvertiseTxPower.Medium)!
                .Build()!;
            _extended = new ExtendedAdvert(this);
            advertiser.StartAdvertisingSet(parameters, data, null, null, null, _extended);
        }
        else
        {
            var settings = new AdvertiseSettings.Builder()!
                .SetAdvertiseMode(AdvertiseMode.Balanced)!
                .SetConnectable(false)!
                .SetTxPowerLevel(AdvertiseTx.PowerHigh)!
                .Build()!;
            _legacy = new LegacyAdvert(this);
            advertiser.StartAdvertising(settings, data, _legacy);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Only the advert. Quiet help calls this once the person is safe, and Aware listens on: the same scan is how this
    /// phone hears anyone else's call for help, and what it names around the person. This used to be Aware's own Stop,
    /// so a session that ended left the phone deaf to both until the service started again.
    /// </remarks>
    void IHelpRadio.Stop()
    {
        var onAir = _legacy is not null || _extended is not null;
        StopAdvertising();
        if (onAir)
        {
            _log?.LogInformation("Quiet help is off the air; Aether Aware listens on");
        }
    }

    /// <summary>One lot of service data under one id, with nothing else in it — every byte is needed.</summary>
    private static AdvertiseData Advert(Guid uuid, byte[] data)
        => new AdvertiseData.Builder()!
            .SetIncludeDeviceName(false)!
            .SetIncludeTxPowerLevel(false)!
            .AddServiceData(new ParcelUuid(UUID.FromString(uuid.ToString())!), data)!
            .Build()!;

    private void StopAdvertising()
    {
        var advertiser = _advertiser;
        try
        {
            if (_legacy is not null)
            {
                advertiser?.StopAdvertising(_legacy);
            }

            if (_extended is not null)
            {
                advertiser?.StopAdvertisingSet(_extended);
            }
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "stopping the help advert");
        }

        _legacy = null;
        _extended = null;
    }

    /// <summary>Bluetooth 5's longer advert, which ours needs and an older phone does not have.</summary>
    private bool Extended =>
        OperatingSystem.IsAndroidVersionAtLeast(26) && (_adapter?.IsLeExtendedAdvertisingSupported ?? false);

    private BluetoothLeAdvertiser? Advertiser()
    {
        _adapter ??= (AndroidApp.Context.GetSystemService(Context.BluetoothService) as BluetoothManager)?.Adapter;
        if (_adapter is null || !_adapter.IsEnabled)
        {
            return null;
        }

        try
        {
            return _advertiser ??= _adapter.BluetoothLeAdvertiser;
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "no advertiser on this phone");
            return null;
        }
    }

    private static string AdvertisePermission => OperatingSystem.IsAndroidVersionAtLeast(31)
        ? global::Android.Manifest.Permission.BluetoothAdvertise
        : global::Android.Manifest.Permission.AccessFineLocation;

    /// <summary>A 16-bit id as the Bluetooth SIG's base UUID, which Android sends back as 2 bytes on the air.</summary>
    private static Guid Sig(ushort id) =>
        Guid.Parse($"0000{id:X4}-0000-1000-8000-00805F9B34FB");

    // ── listening ───────────────────────────────────────────────────────────

    private void StartBluetooth()
    {
        if (_adapter is null || !_adapter.IsEnabled)
        {
            _log?.LogInformation("Aether Aware: Bluetooth is off, so nothing is heard over it");
            return;
        }

        if (!Allowed(ScanPermission))
        {
            _log?.LogWarning("Aether Aware: no permission to scan Bluetooth");
            return;
        }

        try
        {
            _scanner = _adapter.BluetoothLeScanner;
            if (_scanner is null)
            {
                return;
            }

            var settings = new ScanSettings.Builder()!.SetScanMode(global::Android.Bluetooth.LE.ScanMode.Balanced)!;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                // Take the longer adverts too — a drone's Remote ID and our own Quiet help ride in them.
                settings = settings.SetLegacy(false)!.SetPhy((global::Android.Bluetooth.BluetoothPhy)ScanSettingsPhy.AllSupported)!;
            }

            // Every advert in the air, with the screen off too. A blank filter matches everything, but Android pauses a
            // scan whose filters are all blank whenever the screen is off; the real ones beside it keep it running
            // (AwareScanPlan says why, and which).
            var filters = AwareScanPlan.ServiceData
                .Select(id => id is { } uuid
                    ? new ScanFilter.Builder()!.SetServiceData(new ParcelUuid(UUID.FromString(uuid.ToString())!), [])!.Build()!
                    : new ScanFilter.Builder()!.Build()!)
                .ToList();
            var built = settings.Build()!;
            lock (_scanGate)
            {
                _scanFilters = filters;
                _scanSettings = built;
                _scanCallback = new Scan(this);
                _scanner.StartScan(filters, built, _scanCallback);

                // Started afresh before Android's scan timeout slows it down (AwareScanPlan.RestartEvery says why).
                _restartScan?.Dispose();
                _restartScan = new System.Threading.Timer(
                    _ => RestartScan(), null, AwareScanPlan.RestartEvery, AwareScanPlan.RestartEvery);
            }

            _log?.LogInformation(
                "Aether Aware: listening to Bluetooth, started afresh every {Seconds} s",
                (int)AwareScanPlan.RestartEvery.TotalSeconds);
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Aether Aware could not listen to Bluetooth");
        }
    }

    /// <summary>
    /// The scan and the advert let go of, and forgotten. Android ends both when Bluetooth goes off and never starts
    /// them again, so new ones are made when it is back.
    /// </summary>
    private void StopBluetooth()
    {
        Scan? scan;
        BluetoothLeScanner? scanner;
        lock (_scanGate)
        {
            _restartScan?.Dispose();
            _restartScan = null;
            scan = _scanCallback;
            scanner = _scanner;
            _scanCallback = null;
            _scanner = null;
            _scanFilters = null;
            _scanSettings = null;
        }

        try
        {
            if (scan is not null)
            {
                scanner?.StopScan(scan);
            }
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "stopping the Aware scan");
        }

        StopAdvertising();
        _advertiser = null;
    }

    /// <summary>
    /// The same scan, stopped and started again, so that no one scan runs long enough for Android to slow it down
    /// (<see cref="AwareScanPlan.RestartEvery"/>). Nothing to do once the scan has been let go.
    /// </summary>
    private void RestartScan()
    {
        lock (_scanGate)
        {
            if (_scanner is not { } scanner || _scanCallback is not { } scan
                || _scanFilters is not { } filters || _scanSettings is not { } settings)
            {
                return;
            }

            try
            {
                scanner.StopScan(scan);
                scanner.StartScan(filters, settings, scan);
            }
            catch (Exception ex)
            {
                _log?.LogWarning(ex, "Aether Aware could not start its Bluetooth scan afresh; it goes on as Android leaves it");
            }
        }
    }

    /// <summary>
    /// Hear Bluetooth being switched, as the mesh's own Bluetooth does. Without it, Aware went on saying it was
    /// listening once Bluetooth was off, and heard nothing over Bluetooth after it was back on (P30, 2026-10-24: not one
    /// Bluetooth device for minutes, where there had been a dozen).
    /// </summary>
    private void WatchBluetooth()
    {
        if (_bluetoothSwitch is not null)
        {
            return;
        }

        try
        {
            _bluetoothSwitch = new BluetoothSwitch(this);
            AndroidApp.Context.RegisterReceiver(_bluetoothSwitch, new IntentFilter(BluetoothAdapter.ActionStateChanged));
        }
        catch (Exception ex)
        {
            _bluetoothSwitch = null;
            _log?.LogWarning(ex, "Aether Aware will not hear Bluetooth being switched back on");
        }
    }

    private void UnwatchBluetooth()
    {
        var watching = _bluetoothSwitch;
        _bluetoothSwitch = null;
        if (watching is null)
        {
            return;
        }

        try
        {
            AndroidApp.Context.UnregisterReceiver(watching);
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "no longer hearing Bluetooth being switched");
        }
    }

    private void OnBluetooth(global::Android.Bluetooth.State state)
    {
        switch (state)
        {
            // Let go while it is going, as the mesh's Bluetooth does: by the time it is off, the stack is already gone.
            case global::Android.Bluetooth.State.TurningOff:
                StopBluetooth();
                return;

            case global::Android.Bluetooth.State.Off:
                StopBluetooth();
                _log?.LogInformation("Aether Aware: Bluetooth is off, so nothing is heard over it");
                break;

            case global::Android.Bluetooth.State.On:
                if (_running && !_disposed && _scanCallback is null)
                {
                    _log?.LogInformation("Aether Aware: Bluetooth is back");
                    StartBluetooth();
                }

                break;

            default:
                return;
        }

        // Said at once rather than at the next pump, so a screen showing Aware or Quiet help redraws as it happens.
        Changed?.Invoke();
        Switched?.Invoke();
    }

    private static string ScanPermission => OperatingSystem.IsAndroidVersionAtLeast(31)
        ? global::Android.Manifest.Permission.BluetoothScan
        : global::Android.Manifest.Permission.AccessFineLocation;

    private void StartPosition()
    {
        try
        {
            if (!Allowed(global::Android.Manifest.Permission.AccessFineLocation))
            {
                _log?.LogWarning(
                    "Aether Aware does not know where this phone is: it needs permission to use your location. "
                    + "Quiet help will still reach your guardians, but without where you are, and nothing can be "
                    + "noticed as moving with you.");
                return;
            }

            // Allowed is not enough off-screen. Without "all the time" Android hands this service no position at
            // all, and says so once in its own log and never again — so say it here, where somebody will read it.
            if (OperatingSystem.IsAndroidVersionAtLeast(31)
                && !Allowed(global::Android.Manifest.Permission.AccessBackgroundLocation))
            {
                _log?.LogWarning(
                    "Aether Aware will lose this phone's position whenever nothing is on screen: your location is "
                    + "allowed, but not \"all the time\". On the service's own page, choose Allow all the time.");
            }

            _locations = AndroidApp.Context.GetSystemService(Context.LocationService) as LocationManager;
            if (_locations is null)
            {
                return;
            }

            _fix = new Fix(this);

            // Where the fixes are delivered, and it must be said. Asking for them builds a Handler on the calling
            // thread, and Aware starts on an ordinary background thread, which has no Looper — so the overload
            // without this throws "Can't create handler inside thread ... that has not called Looper.prepare()"
            // and this phone has no position at all. It threw on every Android version, and the only sign was a
            // line in the log nobody was reading, because the position simply stayed empty.
            var where = Looper.MainLooper!;

            // The phone's own GPS, never a network lookup: no Google Play services here.
            if (_locations.IsProviderEnabled(LocationManager.GpsProvider))
            {
                _locations.RequestLocationUpdates(LocationManager.GpsProvider, 2_000L, 8f, _fix, where);
            }

            if (_locations.IsProviderEnabled(LocationManager.NetworkProvider))
            {
                _locations.RequestLocationUpdates(LocationManager.NetworkProvider, 4_000L, 15f, _fix, where);
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Aether Aware: no position on this phone");
        }
    }

    private void StopPosition()
    {
        try
        {
            if (_fix is not null)
            {
                _locations?.RemoveUpdates(_fix);
            }
        }
        catch (Exception ex)
        {
            _log?.LogDebug(ex, "stopping position updates");
        }

        _fix = null;
    }

    /// <summary>When the battery was last read. It moves a percent in minutes, so once a minute is plenty.</summary>
    private long _batteryReadAt;

    private void ReadBattery()
    {
        var now = System.Environment.TickCount64;
        if (_batteryReadAt != 0 && now - _batteryReadAt < 60_000)
        {
            return;
        }

        _batteryReadAt = now;
        try
        {
            // Two Java objects a read, each let go here (JavaPeers says why). This ran every two seconds.
            using var wanted = new IntentFilter(Intent.ActionBatteryChanged);
            using var status = AndroidApp.Context.RegisterReceiver(null, wanted);
            var level = status?.GetIntExtra(BatteryManager.ExtraLevel, -1) ?? -1;
            var scale = status?.GetIntExtra(BatteryManager.ExtraScale, -1) ?? -1;
            if (level >= 0 && scale > 0)
            {
                Battery = (int)Math.Round(level * 100.0 / scale);
            }
        }
        catch (Exception ex)
        {
            // Not cosmetic: the battery goes out inside a cry for help, and is how a guardian judges how long the
            // person stays findable. Missing, it simply is not in the message, and nothing says it should have been.
            Trouble(ref _unreadableBattery, ex, "the battery could not be read");
        }
    }

    /// <summary>Hand over what was heard, ask for a Wi-Fi scan when it is allowed again, and forget what is old.</summary>
    private void Pump()
    {
        try
        {
            if (!_running)
            {
                return;
            }

            Observation[] batch;
            lock (_gate)
            {
                batch = [.. _heard];
                _heard.Clear();
            }

            if (batch.Length > 0)
            {
                _devices.IngestBatch(batch, _fleets);
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (now - _lastWifiAt >= WifiEverySeconds * 1000L)
            {
                _lastWifiAt = now;
                ScanWifi(now);
            }

            _devices.Refresh(_fleets, staleSec: 45);
            ReadBattery();
            Changed?.Invoke();

            // A line a minute, so a log says what the radios are actually hearing without drowning it.
            if (now - _said >= 60_000L)
            {
                _said = now;
                var stats = _devices.Stats;
                var withYou = WithYou().Count;
                _log?.LogInformation(
                    "Aether Aware hears {Total} ({Wifi} Wi-Fi, {Ble} Bluetooth), {Named} named, {WithYou} moving with me; walked {Walk:F0} m",
                    stats.DevicesSeen, stats.WifiNow, stats.BleNow, stats.NamedNow, withYou, _walk.LengthM);
                if (Named() is { Length: > 0 } named)
                {
                    _log?.LogInformation("Aether Aware names: {Named}", named);
                }
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Aether Aware stumbled while taking in what it heard");
        }
    }

    /// <summary>How many adverts arrived and could not be read. Counted, because nothing else would show it.</summary>
    private int _unreadable;

    /// <summary>How many positions arrived and could not be used. Counted, because a trail cannot report its own gaps.</summary>
    private int _unusablePositions;

    /// <summary>How many times the battery could not be read.</summary>
    private int _unreadableBattery;

    /// <summary>
    /// Say that something went wrong the first time, and then rarely, with a count. A thing that fails once is
    /// noise; a thing that fails every single time is a dead feature, and the count is what tells them apart. This
    /// is the whole lesson of a day spent finding three of them hidden behind LogDebug.
    /// </summary>
    private void Trouble(ref int count, Exception ex, string what)
    {
        var failed = System.Threading.Interlocked.Increment(ref count);
        if (failed == 1 || failed % 500 == 0)
        {
            _log?.LogWarning(ex, "Aether Aware: {What} ({Count} so far)", what, failed);
        }
    }

    /// <summary>Whether this phone has ever handed over an access point. Until it has, silence needs explaining.</summary>
    private bool _heardWifi;

    /// <summary>Whether that explanation has been given. Once is telling; every thirty seconds is noise.</summary>
    private bool _saidAboutWifi;

    /// <summary>Say something about Wi-Fi once, however many times the reason comes round again.</summary>
    private void SayOnce(string line)
    {
        if (_saidAboutWifi)
        {
            return;
        }

        _saidAboutWifi = true;
        _log?.LogWarning("{Line}", line);
    }

    /// <summary>What the signature pack called the things around this phone, so a log shows its work.</summary>
    private string Named()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fleet in _fleets)
        {
            names[fleet.Id] = fleet.Name;
        }

        var seen = new List<string>();
        foreach (var device in _devices.Devices)
        {
            foreach (var id in device.FleetIds)
            {
                if (names.TryGetValue(id, out var name) && !seen.Contains(name))
                {
                    seen.Add(name);
                }
            }
        }

        return string.Join(", ", seen.Take(12));
    }

    /// <summary>
    /// What is around this phone, as a person is shown it. Worked out here rather than in an app, so that every app
    /// is told the same thing and none of them has to know what a signature pack or a decibel is.
    /// </summary>
    public AwareReport Current
    {
        get
        {
            // A scan Android is still running, not one that was asked for once: Android ends it when Bluetooth goes
            // off, and that read as listening, with nothing heard and nothing offered to put it right.
            var bluetoothOff = _adapter?.IsEnabled == false;
            var listening = _running && _scanCallback is not null && !bluetoothOff;
            if (listening)
            {
                return Report(null, fixable: false);
            }

            var why = bluetoothOff
                ? "Bluetooth is off, so nothing is heard over it"
                : Why(HelpAdvertForm.AetherNet128Pair) ?? "Aether Aware is not listening";
            return Report(why, CanBeAllowed);
        }
    }

    private AwareReport Report(string? why, bool fixable)
    {
        var stats = _devices.Stats;
        var withYou = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in WithYou())
        {
            withYou.Add(tag.Key);
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fleet in _fleets)
        {
            names[fleet.Id] = fleet.Name;
        }

        var things = new List<AwareThing>();
        foreach (var device in _devices.Devices)
        {
            string? what = null;
            foreach (var id in device.FleetIds)
            {
                if (names.TryGetValue(id, out var named))
                {
                    what = named;
                    break;
                }
            }

            things.Add(new AwareThing
            {
                Id = device.Key,
                Name = Called(device, what),
                What = what,
                Radio = device.Kind == RadioKind.Wifi ? AwareRadio.WiFi : AwareRadio.Bluetooth,
                Closeness = Close(device.Rssi),
                MovingWithYou = withYou.Contains(device.Key),
                FinderTag = TrackerMatch.IsTracker(device, names),
                FirstHeard = DateTimeOffset.FromUnixTimeMilliseconds(device.FirstSeen),
                LastHeard = DateTimeOffset.FromUnixTimeMilliseconds(device.LastSeen),
                Gone = device.Gone,
            });
        }

        // Loudest first, and whatever has gone to the bottom whatever it was: a person looks at what is here.
        things.Sort((a, b) => a.Gone != b.Gone
            ? a.Gone.CompareTo(b.Gone)
            : a.Closeness != b.Closeness ? a.Closeness.CompareTo(b.Closeness) : b.LastHeard.CompareTo(a.LastHeard));

        return new AwareReport
        {
            On = why is null,
            Why = why,
            Fixable = fixable,
            Things = things,
            Heard = stats.DevicesSeen,
            Named = stats.NamedNow,
            MovingWithYou = withYou.Count,
            WalkedM = _walk.LengthM,
            At = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// What to call a thing: what it calls itself, else what the pack calls it, else "Unnamed" and the last of its
    /// address — because a list of bare MAC addresses is a list a person cannot read, and a list of identical
    /// "Unnamed" rows is one they cannot tell apart. The tail is four characters, which is enough for both.
    /// </summary>
    private static string Called(Sighting device, string? what)
    {
        if (!string.IsNullOrWhiteSpace(device.Name))
        {
            return device.Name;
        }

        if (!string.IsNullOrWhiteSpace(what))
        {
            return what;
        }

        var mac = device.Mac ?? string.Empty;
        var tail = mac.Replace(":", string.Empty, StringComparison.Ordinal);
        return tail.Length >= 4 ? $"Unnamed · {tail[^4..]}" : "Unnamed";
    }

    /// <summary>
    /// Loudness as three steps. A radio's decibels are a poor ruler — a wall, a pocket or a body moves them more
    /// than a few paces do — so three is about as much as they can honestly carry.
    /// </summary>
    private static AwareCloseness Close(int rssi) => !Rssi.Measured(rssi)
        ? AwareCloseness.Far
        : rssi >= -60 ? AwareCloseness.Here : rssi >= -80 ? AwareCloseness.Near : AwareCloseness.Far;

    /// <summary>The finder tags that have stayed with this phone while it moved.</summary>
    public IReadOnlyList<Sighting> WithYou()
    {
        var travel = CoTravel.Ctx.Of(_walk.Copy());
        if (!travel.Ready)
        {
            return [];
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fleet in _fleets)
        {
            names[fleet.Id] = fleet.Name;
        }

        var output = new List<Sighting>();
        foreach (var device in _devices.Devices)
        {
            if (CoTravel.WithYou(device, travel, now) && TrackerMatch.IsTracker(device, names))
            {
                output.Add(device);
            }
        }

        return output;
    }

    private void ScanWifi(long now)
    {
        var wifi = _wifi;
        if (wifi is null)
        {
            return;
        }

        if (!wifi.IsWifiEnabled)
        {
            // Said once a minute at most, with the count, so a log showing no access points explains itself.
            _log?.LogInformation("Aether Aware: Wi-Fi is off on this phone, so no access points are heard");
            return;
        }

        try
        {
            // The list, every access point in it and everything read off one are Java objects made for this one
            // read: each is let go here, as it is finished with (JavaPeers says why).
            var results = wifi.ScanResults;
            try
            {
                if (results is { Count: > 0 })
                {
                    _heardWifi = true;
                    var batch = new List<Observation>(results.Count);
                    foreach (var result in results)
                    {
                        using (result)
                        {
                            batch.Add(FromWifi(result, now, Here));
                        }
                    }

                    _devices.IngestBatch(batch, _fleets);
                }
                else if (!_heardWifi)
                {
                    // An empty list, not a refusal: a phone that will not hand over the access points says so by
                    // giving none, and the log reads as a quiet room. It is not. The list of access points around you
                    // is a map of where you are, so a phone gives it only to an app that may use your location — and
                    // a service with no screen is always in the background, where "while using the app" counts for
                    // nothing.
                    SayOnce(
                        "Aether Aware hears no access points, though Wi-Fi is on. A phone hands over the ones around you "
                        + "only when it may use your location, and this service has no screen, so it is always in the "
                        + "background — where allowing location \"while using the app\" counts for nothing. On the "
                        + "service's own page, choose Allow all the time. Bluetooth is unaffected either way.");
                }
            }
            finally
            {
                JavaPeers.Release(results);
            }

            // A call holds the radio on its channels: a scan takes it off them for about nine seconds, and a Wi-Fi Aware
            // link on it drops to 4 of its 32 slots for all of that time (WifiScanHold says what that did to a call). The
            // list above is the last scan's, read without asking for a new one; asking starts again when the call ends.
            if (_scanHold?.HeldFor is { } heldFor)
            {
                if (!_scanHeld)
                {
                    _scanHeld = true;
                    _log?.LogInformation("Aether Aware: not asking for Wi-Fi scans while {HeldFor} needs the radio", heldFor);
                }

                return;
            }

            if (_scanHeld)
            {
                _scanHeld = false;
                _log?.LogInformation("Aether Aware: asking for Wi-Fi scans again, nothing needs the radio held now");
            }

            // Deprecated since Android 9 and throttled since 10, but it is still the only way an app asks; without
            // it the list only changes when something else on the phone scans.
            wifi.StartScan();
        }
        catch (Exception ex)
        {
            // Never Debug. Silence here is indistinguishable from a quiet room, and that is how a dead half of a
            // feature goes unnoticed for as long as nobody happens to read a debug log.
            if (!_saidAboutWifi)
            {
                _saidAboutWifi = true;
                _log?.LogWarning(ex, "Aether Aware could not read the access points around this phone");
            }
        }
    }

    private static bool Allowed(string permission) =>
        AndroidApp.Context.CheckSelfPermission(permission) == Permission.Granted;

    // ── turning what a radio gave us into what Aware reads ──────────────────

    /// <remarks>
    /// Runs for every advert in the air, dozens a second, and every Java object it reads is new for that advert: the
    /// record, its list of service ids and each id in it, and the device. Each is let go here, as it is finished with
    /// (JavaPeers says why).
    /// </remarks>
    private Observation FromBle(AndroidScanResult result, long at)
    {
        using var record = result.ScanRecord;
        var raw = record?.GetBytes();
        var parsed = BleAdParser.Parse(raw);
        var name = parsed.LocalName;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = record?.DeviceName;
        }

        var uuids = new List<string>(parsed.Uuids);
        var advertised = record?.ServiceUuids;
        try
        {
            foreach (var uuid in advertised ?? [])
            {
                using (uuid)
                {
                    var text = uuid?.ToString()?.ToUpperInvariant();
                    if (!string.IsNullOrEmpty(text) && !uuids.Contains(text))
                    {
                        uuids.Add(text);
                    }
                }
            }
        }
        finally
        {
            JavaPeers.Release(advertised);
        }

        int? txPower = parsed.TxPower;
        bool? connectable = null;
        string? primaryPhy = null;
        double? periodic = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            if ((int)result.TxPower != AndroidScanResult.TxPowerNotPresent)
            {
                txPower = (int)result.TxPower;
            }

            connectable = result.IsConnectable;
            primaryPhy = Phy(result.PrimaryPhy);
            if (result.PeriodicAdvertisingInterval > 0)
            {
                periodic = result.PeriodicAdvertisingInterval * 1.25;
            }
        }

        var facts = new RadioFacts
        {
            TxPowerDbm = txPower,
            AdvFlags = parsed.Flags,
            Appearance = parsed.Appearance,
            AdvertisingIntervalMs = parsed.AdvertisingIntervalMs,
            PeriodicIntervalMs = periodic,
            Connectable = connectable,
            PrimaryPhy = primaryPhy,
            DeviceClass = parsed.DeviceClass,
            MfgRecords = parsed.Mfg,
            ServiceData = parsed.ServiceData,
        };

        var first = parsed.Mfg.Count > 0 ? parsed.Mfg[0] : null;
        using var device = result.Device;
        return new Observation
        {
            Kind = AetherNet.Aware.RadioKind.Ble,
            Mac = device?.Address ?? string.Empty,
            Name = name ?? string.Empty,
            Rssi = result.Rssi,
            FrequencyMhz = 2402,
            ServiceUuids = uuids,
            ManufacturerId = first?.CompanyId,
            ManufacturerDataHex = first?.DataHex ?? string.Empty,
            RawHex = raw is null ? string.Empty : Convert.ToHexString(raw),
            At = at,
            Latitude = Here?.Lat,
            Longitude = Here?.Lon,
            Facts = facts,
        };
    }

    private static Observation FromWifi(WifiScanResult result, long at, GpsSample? here)
    {
        var ssid = result.Ssid ?? string.Empty;
        var hidden = string.IsNullOrEmpty(ssid) || ssid == "<unknown ssid>";
        var parsed = ReadIes(result);
        var vendorOuis = new List<string>(parsed.VendorIes.Count);
        foreach (var ie in parsed.VendorIes)
        {
            vendorOuis.Add(ie.Oui);
        }

        return new Observation
        {
            Kind = AetherNet.Aware.RadioKind.Wifi,
            Mac = result.Bssid ?? string.Empty,
            Name = hidden ? string.Empty : ssid,
            Rssi = result.Level,
            Channel = parsed.ChannelFromDs ?? Channel(result.Frequency),
            FrequencyMhz = result.Frequency,
            HiddenSsid = hidden,
            At = at,
            Latitude = here?.Lat,
            Longitude = here?.Lon,
            VendorIeOuis = vendorOuis,
            Facts = new RadioFacts
            {
                Capabilities = result.Capabilities,
                Security = parsed.Security,
                SupportedRates = parsed.Rates,
                VendorIes = parsed.VendorIes,
            },
        };
    }

    /// <summary>
    /// A beacon's own information elements, which Android only hands over from 11 onwards. Before that there is the
    /// capability string and nothing else — so on an older phone Aware names an access point by its address and its
    /// name, and not by what its beacon carries.
    /// </summary>
    private static WifiIeParser.Parsed ReadIes(WifiScanResult result)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return new WifiIeParser.Parsed { Security = Blank(result.Capabilities) };
        }

        // Four Java objects for every element of every access point — the list, the element, its bytes and the copy they
        // are read through — all new for this read and each let go here (JavaPeers says why).
        IList<WifiScanResult.InformationElement>? elements = null;
        try
        {
            elements = result.InformationElements;
            if (elements is null or { Count: 0 })
            {
                return new WifiIeParser.Parsed { Security = Blank(result.Capabilities) };
            }

            var ies = new List<WifiIeParser.Ie>(elements.Count);
            foreach (var element in elements)
            {
                using (element)
                {
                    using var buffer = element?.Bytes;
                    if (buffer is null)
                    {
                        continue;
                    }

                    var bytes = new byte[buffer.Remaining()];
                    using var copy = buffer.Duplicate()!;
                    JavaPeers.Release(copy.Get(bytes));
                    ies.Add(new WifiIeParser.Ie(element!.Id, bytes));
                }
            }

            return WifiIeParser.ParseIes(ies, result.Capabilities);
        }
        catch (Exception)
        {
            return new WifiIeParser.Parsed { Security = Blank(result.Capabilities) };
        }
        finally
        {
            JavaPeers.Release(elements);
        }
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static int Channel(int frequencyMhz) => frequencyMhz switch
    {
        2412 => 1,
        >= 2412 and <= 2472 => ((frequencyMhz - 2412) / 5) + 1,
        2484 => 14,
        >= 5160 and <= 5885 => (frequencyMhz - 5000) / 5,
        >= 5955 and <= 7115 => (frequencyMhz - 5950) / 5,
        _ => 0,
    };

    private static string? Phy(global::Android.Bluetooth.LE.ScanSettingsPhy phy) => (int)phy switch
    {
        1 => "LE 1M",
        2 => "LE 2M",
        3 => "LE Coded",
        _ => null,
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _devices.ClearGpsTrails();
    }

    /// <summary>Every advert in the air. Collected here and handed over in batches by <see cref="Pump"/>.</summary>
    private sealed class Scan(AndroidAwareRadio owner) : ScanCallback
    {
        public override void OnScanResult(ScanCallbackType callbackType, AndroidScanResult? result)
        {
            if (result is null)
            {
                return;
            }

            try
            {
                var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var observation = owner.FromBle(result, at);
                lock (owner._gate)
                {
                    owner._heard.Add(observation);
                }

                // Quiet help listens to the same scan: a guardian reads a help message straight off the air.
                owner.Heard?.Invoke(observation.Facts, result.Rssi, owner.Here);
            }
            catch (Exception ex)
            {
                // Never Debug. This hid a total failure: 2,695 adverts arrived on a Pixel 7a, every one of them
                // threw here, and the phone cheerfully reported hearing nothing at all — no count, no warning, no
                // sign anywhere that Aware was dead. The first one is said plainly; after that a count, so that a
                // flood of them is still one line and not a flood.
                owner.Trouble(ref owner._unreadable, ex, "an advert could not be read");
            }
            finally
            {
                // A new Java object for every advert, read and finished with here (JavaPeers says why).
                result.Dispose();
            }
        }

        public override void OnBatchScanResults(IList<AndroidScanResult>? results)
        {
            try
            {
                foreach (var result in results ?? [])
                {
                    OnScanResult(ScanCallbackType.AllMatches, result);
                }
            }
            finally
            {
                JavaPeers.Release(results);
            }
        }

        public override void OnScanFailed(ScanFailure errorCode)
            => owner._log?.LogWarning("Aether Aware: Bluetooth refused the scan ({Why})", errorCode);
    }

    /// <summary>Bluetooth being switched on or off, from anywhere on the phone.</summary>
    private sealed class BluetoothSwitch(AndroidAwareRadio owner) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action != BluetoothAdapter.ActionStateChanged)
            {
                return;
            }

            owner.OnBluetooth((global::Android.Bluetooth.State)intent.GetIntExtra(
                BluetoothAdapter.ExtraState, (int)global::Android.Bluetooth.State.Off));
        }
    }

    /// <summary>This phone's own position, which "moving with you" measures against.</summary>
    private sealed class Fix(AndroidAwareRadio owner) : Java.Lang.Object, ILocationListener
    {
        public void OnLocationChanged(Location location)
        {
            try
            {
                var accuracy = location.HasAccuracy ? location.Accuracy : (float?)null;
                var at = location.Time > 0 ? location.Time : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (owner._walk.Accept(location.Latitude, location.Longitude, at, accuracy))
                {
                    owner.Here = new GpsSample(at, location.Latitude, location.Longitude);
                }
            }
            catch (Exception ex)
            {
                // The twin of the advert one above, and it was still here after that was fixed. Every position that
                // throws leaves this phone not knowing where it is, "moving with you" with nothing to measure
                // against, and a trail that is empty rather than wrong — which reads as nothing being there.
                owner.Trouble(ref owner._unusablePositions, ex, "a position could not be taken");
            }
            finally
            {
                // A new Java object every few seconds, read and finished with here (JavaPeers says why).
                location.Dispose();
            }
        }

        public void OnProviderDisabled(string provider)
        {
        }

        public void OnProviderEnabled(string provider)
        {
        }

        public void OnStatusChanged(string? provider, Availability status, Bundle? extras)
        {
        }
    }

    private sealed class LegacyAdvert(AndroidAwareRadio owner) : AdvertiseCallback
    {
        public override void OnStartFailure(AdvertiseFailure errorCode)
            => owner._log?.LogWarning("Quiet help could not go on the air ({Why})", errorCode);
    }

    private sealed class ExtendedAdvert(AndroidAwareRadio owner) : AdvertisingSetCallback
    {
        public override void OnAdvertisingSetStarted(AdvertisingSet? advertisingSet, int txPower, AdvertiseResult status)
        {
            if (status != AdvertiseResult.Success)
            {
                owner._log?.LogWarning("Quiet help could not go on the air (status {Why})", status);
            }
        }
    }
}
#endif
