// SPDX-License-Identifier: MIT
using Android.App;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.Nfc;
using Android.OS;
using AetherNet.Transport.Android;
using AetherNetNodeService;
using AetherNetNodeService.Android;
using AetherNetNodeService.Client;
using AndroidSettings = Android.Provider.Settings;
using AndroidUri = Android.Net.Uri;
using Log = Android.Util.Log;

namespace AetherNetService;

/// <summary>
/// The phone's own prompt, put up over the app the person is using, for one of the radios, for Aware or Quiet help, or
/// for one of AetherNetService's permissions as an app's settings list them (<see cref="RadioAsk"/>): Android's
/// "Allow?" for a permission still missing, its "turn on Bluetooth?", or its panel for NFC, Wi-Fi or the internet.
/// Nothing of ours is drawn — the screen is see-through, and it closes as soon as the phone's prompt does.
/// </summary>
/// <remarks>
/// <para>
/// It has to be AetherNetService's own: the phone keeps a permission per app, and puts up its prompt only for the app
/// whose screen asks. With no screen at all, Allow on Aether's welcome did nothing (1.4, 1.5), and then opened
/// AetherNetService's App info for the person to find the switch in (1.6 as first built, 2026-10-23).
/// </para>
/// <para>
/// One radio or permission at a time is answered only for an app signed like this one — Aether, which starts this for a
/// result so the phone says who asked. Two things still leave the app, because the phone has no prompt for them: a
/// permission the person told it never to ask about again (it would answer no by itself, so its App info page is
/// opened, the one place left), and Location switched off (no prompt without Google's services, so its page is
/// opened). Location "all the time" is asked for like any other, and from Android 11 the phone answers by taking the
/// person to its own page for that one choice.
/// </para>
/// <para>
/// Everything at once is answered for anyone, because it is how a person installing AetherNetService is asked: this is
/// AetherNetService's one place in the phone's app list, and its notification opens it too, so on a watch, where Aether
/// does not run, the person still gets the phone's own prompts. Aether asks for everything as well, the first time it
/// reaches AetherNetService. The most another app can do with it is put up AetherNetService's own prompts, which the
/// person can refuse.
/// </para>
/// </remarks>
[Activity(
    Name = "com.bhengubv.aethernetservice.AskActivity",
    Label = "AetherNetService",
    Exported = true,
    ExcludeFromRecents = true,
    Theme = "@android:style/Theme.Translucent.NoTitleBar",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode
        | ConfigChanges.Density)]
[IntentFilter(new[] { Intent.ActionMain }, Categories = new[] { Intent.CategoryLauncher })]
public sealed class AskActivity : Activity
{
    /// <summary>
    /// What to ask for: a radio, by the name AetherNetService gives it ("BLE", "Wi-Fi Direct", "NFC", "Internet"),
    /// "Aware", "Quiet help", or a permission by the name the phone gives it ("Location", "Nearby devices"). Called
    /// "radio" because radios came first, and an Aether that asks for one still says it so.
    /// </summary>
    public const string RadioExtra = "radio";

    private const int Prompt = 1;
    private const string Tag = "AetherNetService";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        // Made again while the phone's prompt was up (the person turned the phone): the answer still comes here, and
        // asking for everything carries on from the step it was at.
        if (savedInstanceState is not null)
        {
            _everything = savedInstanceState.GetBoolean(EverythingState);
            _step = savedInstanceState.GetInt(StepState);
            return;
        }

        var radio = Intent?.GetStringExtra(RadioExtra);

        // AetherNet's own lock: the phone's lock prompt to unlock it, the phone's screen for setting a lock, or the
        // phone's prompt to confirm it is the owner for one thing. Answered for anyone — a tap on the locked
        // notification has no caller to check — because only the owner passes the phone's own prompt.
        if (radio is NodeLockWords.AskUnlock or NodeLockWords.AskScreenLock or NodeLockWords.AskConfirm)
        {
            AskLock(radio, Intent?.GetStringExtra(NodeLockWords.ReasonExtra));
            return;
        }

        if (FromItsPlaceInTheAppList(Intent) || radio == RadioAsk.Everything)
        {
            // Locked: unlocked first, and everything asked for once it is.
            if (AndroidNode.Lock is { State: not LockState.Open })
            {
                _thenEverything = true;
                AskLock(NodeLockWords.AskUnlock, null);
                return;
            }

            AskForEverything();
            return;
        }

        var caller = CallingPackage;
        if (caller is null || PackageManager!.CheckSignatures(caller, PackageName!) != SignatureResult.Match)
        {
            Log.Warn(Tag, $"ask: not answered — {caller ?? "an app that did not say who it is"} is not signed like AetherNetService");
            Finish();
            return;
        }

        if (!AskPermission(radio) && !AskSwitch(radio))
        {
            Log.Info(Tag, $"ask: {radio} — nothing on this phone to ask for");
            Finish();
        }
    }

    // ── A permission ─────────────────────────────────────────────────────────────

    private bool AskPermission(string? radio)
    {
        var missing = RadioAsk.Missing(radio, (int)Build.VERSION.SdkInt, p => CheckSelfPermission(p) == Permission.Granted);
        if (missing.Length == 0) return false;

        var asked = GetSharedPreferences("ask", FileCreationMode.Private)!;
        var askedBefore = missing.Any(p => asked.GetBoolean(p, false));
        if (!RadioAsk.PhoneWillAsk(askedBefore, missing.Any(ShouldShowRequestPermissionRationale)))
        {
            Log.Info(Tag, $"ask: {radio} — the phone will not ask about {string.Join(", ", missing)} again; its App info instead");
            return Open(new Intent(AndroidSettings.ActionApplicationDetailsSettings, AndroidUri.FromParts("package", PackageName, null)));
        }

        Remember(missing);
        Log.Info(Tag, $"ask: {radio} — the phone's prompt for {string.Join(", ", missing)}");
        RequestPermissions(missing, Prompt);
        return true;
    }

    /// <summary>Which permissions the phone has been asked about, so a later ask knows whether it will ask again.</summary>
    private void Remember(IEnumerable<string> permissions)
    {
        var edit = GetSharedPreferences("ask", FileCreationMode.Private)!.Edit()!;
        foreach (var permission in permissions) edit.PutBoolean(permission, true);
        edit.Apply();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        Log.Info(Tag, $"ask: answered {string.Join(", ", permissions.Zip(grantResults, (p, g) => $"{p} {g}"))}");
        if (_everything) Next(_step + 1);
        else Finish();
    }

    // ── Everything ───────────────────────────────────────────────────────────────

    private const int FirstStep = 1;     // every permission not allowed yet, in one go
    private const int ThenStep = 2;      // location all the time, once a location is allowed
    private const int BatteryStep = 3;   // the phone's "let it always run in the background?"
    private const string EverythingState = "everything";
    private const string StepState = "step";

    private bool _everything;
    private int _step;

    /// <summary>Opened from AetherNetService's place in the phone's app list — or its notification, which opens the same.</summary>
    private static bool FromItsPlaceInTheAppList(Intent? intent)
        => intent?.Action == Intent.ActionMain && intent.HasCategory(Intent.CategoryLauncher);

    /// <summary>
    /// The phone's own prompts for everything AetherNetService needs, one after another, then closed: every permission
    /// not allowed yet, then location all the time, then the phone's battery limits. The person asked, with the phone's
    /// screen in front — the moment a service with no screen of its own may start its foreground service — so the
    /// node's link is started here too, and a watch that was only just installed is on the mesh from now on.
    /// </summary>
    private void AskForEverything()
    {
        _everything = true;
        try
        {
            AetherLinkService.Start();
        }
        catch (Exception ex)
        {
            Log.Warn(Tag, $"ask: everything — the mesh link did not start: {ex.Message}");
        }

        Next(FirstStep);
    }

    /// <summary>The next step that has something to ask, from <paramref name="step"/> on; closed once none has.</summary>
    private void Next(int step)
    {
        var sdk = (int)Build.VERSION.SdkInt;
        for (_step = step; _step <= BatteryStep; _step++)
        {
            switch (_step)
            {
                case FirstStep when RadioAsk.EverythingFirst(sdk, Granted) is { Length: > 0 } first:
                    AskEverything(first);
                    return;

                case ThenStep when RadioAsk.EverythingThen(sdk, Granted) is { Length: > 0 } then:
                    AskEverything(then);
                    return;

                case BatteryStep when !FreeOfBatteryLimits && Open(new Intent(
                    AndroidSettings.ActionRequestIgnoreBatteryOptimizations, AndroidUri.FromParts("package", PackageName, null))):
                    Log.Info(Tag, "ask: everything — the phone's prompt to let it run in the background");
                    return;
            }
        }

        Log.Info(Tag, "ask: everything — nothing left to ask");
        Finish();
    }

    private void AskEverything(string[] permissions)
    {
        Remember(permissions);
        Log.Info(Tag, $"ask: everything — the phone's prompt for {string.Join(", ", permissions)}");
        RequestPermissions(permissions, Prompt);
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(EverythingState, _everything);
        outState.PutInt(StepState, _step);
    }

    private bool Granted(string permission) => CheckSelfPermission(permission) == Permission.Granted;

    private bool FreeOfBatteryLimits =>
        (GetSystemService(PowerService) as PowerManager)?.IsIgnoringBatteryOptimizations(PackageName!) == true;

    // ── A switch ─────────────────────────────────────────────────────────────────

    private bool AskSwitch(string? radio)
    {
        var phone = new PhoneNow((int)Build.VERSION.SdkInt, BluetoothOn, LocationOn, WifiOn, NfcOn, HasNetwork);
        if (RadioAsk.SwitchFor(radio, phone) is not { } which) return false;

        Log.Info(Tag, $"ask: {radio} — the phone's {which} switch ({phone})");
        return which switch
        {
            // Its own "turn on Bluetooth?"; its page where a phone will not put that up.
            PhoneSwitch.Bluetooth => Open(new Intent(BluetoothAdapter.ActionRequestEnable))
                || Open(new Intent(AndroidSettings.ActionBluetoothSettings)),
            PhoneSwitch.Location => Open(new Intent(AndroidSettings.ActionLocationSourceSettings)),
            PhoneSwitch.Wifi => Panel("android.settings.panel.action.WIFI")
                || Open(new Intent(AndroidSettings.ActionWifiSettings)),
            PhoneSwitch.Nfc => Panel("android.settings.panel.action.NFC")
                || Open(new Intent(AndroidSettings.ActionNfcSettings)),
            PhoneSwitch.Internet => Panel("android.settings.panel.action.INTERNET_CONNECTIVITY")
                || Open(new Intent(AndroidSettings.ActionWirelessSettings)),
            _ => false,
        };
    }

    /// <summary>One of the phone's panels (Settings.Panel), which sit over the app; Android 10 and later.</summary>
    private bool Panel(string action) => OperatingSystem.IsAndroidVersionAtLeast(29) && Open(new Intent(action));

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        // The lock screen's own confirm screen, on Android 7 to 9: its answer goes to the check that put it up.
        if (AndroidOwnerCheck.OnActivityResult(requestCode, resultCode)) return;

        // Back from the phone's screen for setting a screen lock: unlocked with it, if one was set.
        if (requestCode == ScreenLockSet)
        {
            if (AndroidNodeSeal.Secured) Unlock(UnlockReason);
            else Done(opened: false);
            return;
        }

        if (_everything) Next(_step + 1);
        else Finish();
    }

    // ── AetherNet's lock ─────────────────────────────────────────────────────────

    private const int ScreenLockSet = 2;
    private const string UnlockReason = "Unlock AetherNet";

    private string? _lockAsk;
    private string? _reason;
    private bool _thenEverything;

    /// <summary>
    /// The phone's own lock prompt for AetherNet's lock: to unlock it, to set a screen lock first where there is none,
    /// or to confirm it is the owner for one thing (the 24 recovery words). Its answer goes back to the app that asked:
    /// OK when unlocked or confirmed.
    /// </summary>
    private void AskLock(string ask, string? reason)
    {
        _lockAsk = ask;
        _reason = reason;
        var nodeLock = AndroidNode.Lock;

        if (!AndroidNodeSeal.Secured)
        {
            Log.Info(Tag, "lock: no screen lock — the phone's screen for setting one");
            if (!OpenFor(new Intent(global::Android.App.Admin.DevicePolicyManager.ActionSetNewPassword), ScreenLockSet))
                Done(opened: false);
            return;
        }

        if (nodeLock?.State == LockState.KeyLost)
        {
            // The 24 words are typed in Aether, not here.
            Log.Info(Tag, "lock: the key is gone — the 24 words are asked for in Aether");
            Done(opened: false);
            return;
        }

        if (ask == NodeLockWords.AskUnlock && nodeLock is { State: LockState.Open })
        {
            Done(opened: true);
            return;
        }

        Unlock(ask == NodeLockWords.AskConfirm ? reason ?? "Confirm it's you" : UnlockReason);
    }

    private void Unlock(string reason)
    {
        Log.Info(Tag, $"lock: the phone's own prompt — {reason}");
        new AndroidOwnerCheck(() => this, strong: true).ConfirmAsync(reason).ContinueWith(answer =>
            RunOnUiThread(() => Answered(answer.IsCompletedSuccessfully ? answer.Result : OwnerCheck.NotConfirmed)));
    }

    private void Answered(OwnerCheck said)
    {
        if (said != OwnerCheck.Confirmed)
        {
            Log.Info(Tag, $"lock: the prompt answered {said}");
            Done(opened: false);
            return;
        }

        if (_lockAsk == NodeLockWords.AskConfirm && _reason is { Length: > 0 } purpose)
            AndroidNode.Confirmations.Confirmed(purpose);

        var opened = AndroidNode.Lock?.TryOpen() == true;
        Log.Info(Tag, $"lock: confirmed — AetherNet is {(opened ? "unlocked" : $"still {AndroidNode.Lock?.State}")}");
        Done(opened || _lockAsk == NodeLockWords.AskConfirm);
    }

    private void Done(bool opened)
    {
        SetResult(opened ? Result.Ok : Result.Canceled);
        if (opened && _thenEverything)
        {
            _thenEverything = false;
            AskForEverything();
            return;
        }

        Finish();
    }

    /// <summary>Started for a result under its own code.</summary>
    private bool OpenFor(Intent intent, int requestCode)
    {
        try
        {
            StartActivityForResult(intent, requestCode);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;
        }
        catch (Java.Lang.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Started for a result, so this closes the moment the person is back from it.</summary>
    private bool Open(Intent intent)
    {
        try
        {
            StartActivityForResult(intent, Prompt);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;   // not on this phone — the caller tries the next
        }
        catch (Java.Lang.SecurityException)
        {
            return false;   // there, but not ours to open
        }
    }

    // ── The phone's switches, read as the radios read them ───────────────────────

    private bool BluetoothOn => (GetSystemService(BluetoothService) as BluetoothManager)?.Adapter?.IsEnabled == true;

    private bool LocationOn => GetSystemService(LocationService) is global::Android.Locations.LocationManager m
        && (m.IsProviderEnabled(global::Android.Locations.LocationManager.GpsProvider)
            || m.IsProviderEnabled(global::Android.Locations.LocationManager.NetworkProvider));

    private bool WifiOn => (GetSystemService(WifiService) as global::Android.Net.Wifi.WifiManager)?.IsWifiEnabled == true;

    private bool NfcOn => NfcAdapter.GetDefaultAdapter(this)?.IsEnabled == true;

    private bool HasNetwork => GetSystemService(ConnectivityService) is ConnectivityManager c
        && c.GetNetworkCapabilities(c.ActiveNetwork)?.HasCapability(NetCapability.Internet) == true;
}
