// SPDX-License-Identifier: MIT
#if ANDROID
using Aether.Shared.Services;
using Android.App;
using Android.Content;
using Microsoft.Extensions.Logging;
using AndroidApp = Android.App.Application;

namespace Aether.Platforms.Android;

/// <summary>
/// Android's <see cref="ICallHold"/>: AetherNetService's call service, started from here while Aether is on the screen.
/// </summary>
/// <remarks>
/// Android decides whether a service may record by who started it: one started by the app on the screen may, and keeps
/// that for as long as it runs. AetherNetService guards the service with a permission only an app signed with its key
/// holds, which this one does (its manifest).
/// </remarks>
public sealed class AndroidCallHold : ICallHold
{
    private const string ServicePackage = "com.bhengubv.aethernetservice";

    // AetherNetService's call service, by the name its manifest gives it (AetherCallService.JavaName).
    private const string CallService = "com.bhengubv.aethernetservice.AetherCallService";

    private readonly ILogger<AndroidCallHold>? _log;
    private long _backAt;

    // Aether's activity is showing: between Android's Resumed and Stopped for it.
    private volatile bool _showing;

    public AndroidCallHold(ILogger<AndroidCallHold>? log = null)
    {
        _log = log;
        Microsoft.Maui.ApplicationModel.Platform.ActivityStateChanged += (_, e) =>
        {
            switch (e.State)
            {
                case Microsoft.Maui.ApplicationModel.ActivityState.Resumed:
                    _showing = true;

                    // Resumed arrives twice for one return to the screen (see AndroidTapShare); once is enough.
                    var now = Environment.TickCount64;
                    if (now - Interlocked.Exchange(ref _backAt, now) < 500) return;
                    Back?.Invoke();
                    break;

                case Microsoft.Maui.ApplicationModel.ActivityState.Stopped:
                case Microsoft.Maui.ApplicationModel.ActivityState.Destroyed:
                    _showing = false;
                    break;
            }
        };
    }

    /// <inheritdoc />
    public event Action? Back;

    /// <inheritdoc />
    public bool Hold()
    {
        // From the screen only: started from anywhere else, the phone refuses the start or, worse, takes it without the
        // microphone.
        if (!OnScreen())
        {
            _log?.LogInformation("not asking AetherNetService to hold the call: Aether is not on the screen");
            return false;
        }

        var context = AndroidApp.Context;
        var intent = new Intent().SetComponent(new ComponentName(ServicePackage, CallService));
        try
        {
            var started = OperatingSystem.IsAndroidVersionAtLeast(26)
                ? context.StartForegroundService(intent)
                : context.StartService(intent);
            if (started is null)
            {
                _log?.LogInformation("AetherNetService has no call service for Aether to hold the call with: it is older than this Aether");
                return false;
            }

            _log?.LogInformation("asked AetherNetService to hold the call, microphone and all");
            return true;
        }
        catch (Java.Lang.SecurityException ex)
        {
            // An AetherNetService older than this Aether keeps its call service to itself.
            _log?.LogInformation("AetherNetService would not let Aether hold the call: {Why}", ex.Message);
            return false;
        }
        catch (Java.Lang.IllegalStateException ex)
        {
            // From Android 12: not on the screen after all, by the time the phone looked.
            _log?.LogInformation("the phone would not let Aether hold the call from where it is: {Why}", ex.Message);
            return false;
        }
    }

    // On the screen: the activity is showing, or the phone counts the app as the one in front. Both, because each can be a
    // moment behind the other as Aether comes back.
    private bool OnScreen()
    {
        if (_showing) return true;
        var me = new ActivityManager.RunningAppProcessInfo();
        ActivityManager.GetMyMemoryState(me);
        return me.Importance == Importance.Foreground;
    }
}
#endif
