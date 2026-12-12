// SPDX-License-Identifier: MIT
#if ANDROID
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using AndroidApp = Android.App.Application;
using FgsType = global::Android.Content.PM.ForegroundService;
using AetherNet.Mesh;

namespace AetherNetNodeService.Android;

/// <summary>
/// Keeps a call alive while Aether is not the app on screen.
///
/// <para>
/// <see cref="AetherLinkService"/> already holds the radio link off-screen, but a call needs more
/// than a link: it needs the microphone. From Android 14 a service may only record while it declares
/// <c>ForegroundServiceType.Microphone</c>, and without one the moment the person opens anything else
/// the recording stops and the call goes silent — or the process is killed outright. A call that only
/// survives while you stare at it is not a call.
/// </para>
///
/// <para>
/// Separate from the link service rather than folded into it, because the two have different
/// lifetimes and different service types, and Android 14 will not let a running service change its
/// type. The link is held for as long as a peer is near; the microphone only for as long as someone
/// is actually talking.
/// </para>
///
/// <para>
/// Started by the node as its call connects, and by Aether while Aether is on the screen, which is the only start Android
/// lets record (<see cref="CallHoldRule"/> says why both). AetherNetService's own manifest exports it to Aether, behind
/// <see cref="HoldPermission"/>; this attribute keeps it to itself in every other app built on AetherNet, whose manifest
/// has no entry by its name.
/// </para>
/// </summary>
[Service(
    Name = JavaName,
    Exported = false,
    ForegroundServiceType = FgsType.TypeMicrophone | FgsType.TypeConnectedDevice)]
public sealed class AetherCallService : Service
{
    /// <summary>The service's name on the phone, which Aether starts it by.</summary>
    public const string JavaName = "com.bhengubv.aethernetservice.AetherCallService";

    /// <summary>
    /// What an app holds to start the service: signature-level, so only an app signed with AetherNetService's own key can,
    /// which is Aether.
    /// </summary>
    public const string HoldPermission = "com.bhengubv.aethernetservice.permission.HOLD_CALL";

    private const string ChannelId = "aether.call";
    private const int NotificationId = 4712;
    private const string LogTag = "AetherNetService";

    // Every decision is made on the main thread, where Android starts the service, so a start and a stop never cross.
    private static readonly Handler Main = new(Looper.MainLooper!);

    // The service while it runs: read and written on the main thread only.
    private static AetherCallService? _running;

    // The node's own hold, between Start and Stop.
    private static volatile bool _held;

    private int _lastStartId;
    private bool _inForeground;

    /// <summary>Who the call is with, so the notification can say. Set before <see cref="Start"/>.</summary>
    public static string? PeerTag { get; private set; }

    /// <summary>
    /// Who the node's call is with, ringing, calling or connected, or null when it has none; set by the node as it starts.
    /// Aether can ask for the hold before the node holds the call itself (it asks as the person answers), so whether the
    /// node has a call, not whether it has held one, decides whether a hold is kept. Unset, the node's own hold decides.
    /// </summary>
    public static Func<string?>? CallWith { get; set; }

    /// <summary>Hold the call. Safe to call when it is already running.</summary>
    public static void Start(string? peerTag)
    {
        PeerTag = peerTag;
        _held = true;
        Main.Post(() =>
        {
            // Held already, microphone and all, by Aether's start: only who the call is with is new.
            if (_running is { } running && !CallHoldRule.NodeStarts(running.HoldsMicrophone))
            {
                running.Tell(CallNow());
                return;
            }

            var ctx = AndroidApp.Context;
            var intent = new Intent(ctx, typeof(AetherCallService));
            try
            {
                if (OperatingSystem.IsAndroidVersionAtLeast(26)) ctx.StartForegroundService(intent);
                else ctx.StartService(intent);
            }
            catch (Exception)
            {
                // A call that cannot claim a foreground service still rings and still connects — it just
                // will not survive leaving the app. Never let this take the call down.
            }
        });
    }

    /// <summary>The call is over — release the microphone claim and the notification with it.</summary>
    public static void Stop()
    {
        PeerTag = null;
        _held = false;

        // Stopped from inside, by the last start it took: a start still on its way (Aether asking just as the call ended)
        // keeps the service for that start to find no call and let go. Stopped from outside, a service Android is still
        // waiting on to come to the foreground takes AetherNetService down with it.
        Main.Post(() => _running?.LetGo());
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override void OnCreate()
    {
        base.OnCreate();
        _running = this;
    }

    public override void OnDestroy()
    {
        if (ReferenceEquals(_running, this)) _running = null;
        base.OnDestroy();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        _lastStartId = startId;
        var with = CallNow();
        switch (CallHoldRule.OnStart(with is not null, HoldsMicrophone))
        {
            case CallHoldRule.Step.KeepIt:
                Tell(with);
                global::Android.Util.Log.Info(LogTag, "the call holds the microphone already, and keeps it");
                break;

            case CallHoldRule.Step.HoldTheMicrophone:
                Hold(BuildNotification(with));
                break;

            default:
                // Asked to hold a call that is not there: Aether asking just as the call ended. Android was told this
                // would come to the foreground, and ends AetherNetService if it does not before it stops.
                if (!_inForeground) Foreground(BuildNotification(with), FgsType.TypeConnectedDevice);
                global::Android.Util.Log.Info(LogTag, "the call's hold was asked for with no call on, so it lets go");
                LetGo();
                break;
        }

        // Deliberately NOT sticky. If Android kills this, the call is already gone — the far end has
        // no idea, the audio is dead, and restarting an empty service would leave a notification
        // claiming a call that is not happening.
        return StartCommandResult.NotSticky;
    }

    // The microphone and the link together, or the link alone when the phone refuses the microphone.
    private void Hold(Notification notification)
    {
        try
        {
            Foreground(notification, FgsType.TypeMicrophone | FgsType.TypeConnectedDevice);
            global::Android.Util.Log.Info(LogTag, "the call holds the microphone and the link");
        }
        catch (Java.Lang.SecurityException ex)
        {
            // From Android 14 the microphone needs an app on the screen behind the start. AetherNetService is never one,
            // and Aether starts this while it is (CallHoldRule): until it has, the call keeps the link and loses only the
            // microphone off the screen, never the node. Uncaught, this refusal crashed AetherNetService twice the moment a
            // video call was answered, and the call died with it (PixieDust, 2026-12-09).
            if (CallHoldRule.TakeTheLinkAlone(_inForeground)) Foreground(notification, FgsType.TypeConnectedDevice);
            else Notify(notification);
            global::Android.Util.Log.Warn(LogTag,
                $"the phone would not let the call hold the microphone yet, so it holds only the link until Aether, on the screen, asks: {ex.Message}");
        }
    }

    private void Foreground(Notification notification, FgsType types)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(NotificationId, notification, types);
        else StartForeground(NotificationId, notification);
        _inForeground = true;
    }

    // Whether the call holds the microphone, as Android says the service holds it. Before Android 10 a foreground service
    // has no kinds, and holds what it needs.
    private bool HoldsMicrophone =>
        _inForeground
        && (!OperatingSystem.IsAndroidVersionAtLeast(29) || (ForegroundServiceType & FgsType.TypeMicrophone) != 0);

    // Who the node's call is with, or null when it has none: "" for a call with nobody named.
    private static string? CallNow()
    {
        if (CallWith is { } with)
        {
            try
            {
                return with();
            }
            catch (Exception)
            {
                // Not answered: the node's own hold decides, below.
            }
        }

        return _held ? PeerTag ?? "" : null;
    }

    // The notification, told who the call is with. What the service holds stays as it is.
    private void Tell(string? with) => Notify(BuildNotification(with));

    private void Notify(Notification notification) =>
        (GetSystemService(NotificationService) as NotificationManager)?.Notify(NotificationId, notification);

    private void LetGo()
    {
        if (_inForeground)
        {
            StopForeground(StopForegroundFlags.Remove);
            _inForeground = false;
        }

        StopSelfResult(_lastStartId);
    }

    private Notification BuildNotification(string? with)
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            var channel = new NotificationChannel(ChannelId, "Calls", NotificationImportance.Low)
            {
                Description = "Shown while a call is in progress.",
            };
            channel.SetShowBadge(false);
            (GetSystemService(NotificationService) as NotificationManager)?.CreateNotificationChannel(channel);
        }

        // Back to the call is back to Aether, by name: this runs in AetherNetService, whose own launch is its
        // permission prompts. Without Aether on the device there is no call screen to go back to.
        var open = AetherApp.Open(this) is { } aether
            ? PendingIntent.GetActivity(this, 0, aether, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)
            : null;

        return new NotificationCompat.Builder(this, ChannelId)
            .SetContentTitle(with is { Length: > 0 } p ? $"On a call with {p}" : "On a call")
            .SetContentText("Tap to return to the call.")
            .SetSmallIcon(global::Android.Resource.Drawable.StatSysPhoneCall)
            .SetPriority((int)NotificationPriority.Low)
            .SetOngoing(true)
            .SetCategory(NotificationCompat.CategoryCall)
            .SetContentIntent(open)
            .Build();
    }
}
#endif
