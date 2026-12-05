// SPDX-License-Identifier: MIT
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using AetherNet.Transport.Android;
using Log = Android.Util.Log;

namespace AetherNetService;

/// <summary>
/// While AetherNet is locked: waits for the phone to be unlocked, and says so where the person sees it. The phone's
/// unlock is the check — the moment it is unlocked the lock is asked again, and with the PIN, pattern, password or a
/// strong fingerprint or face just used, it opens with no prompt of ours. Until then a notification says AetherNet is
/// locked, and a tap on it puts up the phone's own lock prompt (<see cref="AskActivity"/>).
/// </summary>
/// <remarks>
/// <para>
/// Some unlocks are not checks the phone vouches for in its secure hardware — a face it calls weak, or a phone kept
/// unlocked by a trusted place or watch — and after those the lock stays shut and the notification stays up. It is also
/// asked again every twenty seconds, for a screen lock set in the phone's settings, or a prompt answered elsewhere.
/// </para>
/// <para>
/// The log says why AetherNet is locked once, as the watch starts and again only if the reason changes, and after every
/// unlock that did not open it: never on the twenty-second asks, which a phone left unlocked repeats for days
/// (<see cref="LockWatchWords"/>).
/// </para>
/// <para>
/// The notification makes no sound: it is shown on top while the phone is in use, and waits on the lock screen while
/// it is not, where the next unlock clears it.
/// </para>
/// </remarks>
internal sealed class AndroidLockWatch : BroadcastReceiver
{
    private const string Tag = "AetherNetService";
    private const string ChannelId = "aether.lock";
    private const int NotificationId = 4712;
    private const string AetherPackage = "com.bhengubv.aethernet";
    private static readonly TimeSpan AskAgainEvery = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan UnlockWindow = TimeSpan.FromSeconds(AndroidNodeSeal.UnlockWindowSeconds);

    private readonly NodeLock _lock;
    private readonly Context _context = global::Android.App.Application.Context;
    private Timer? _timer;
    private bool _registered;

    public AndroidLockWatch(NodeLock nodeLock) => _lock = nodeLock ?? throw new ArgumentNullException(nameof(nodeLock));

    /// <summary>
    /// Start waiting: why it is locked said once, the unlock heard, the lock asked again every twenty seconds, the
    /// notification up.
    /// </summary>
    public void Start()
    {
        Log.Info(Tag, LockWatchWords.Why(_lock.State, PhoneUnlocked(), UnlockWindow));
        _lock.Changed += OnChanged;
        var filter = new IntentFilter(Intent.ActionUserPresent);
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            _context.RegisterReceiver(this, filter, ReceiverFlags.NotExported);
        else
            _context.RegisterReceiver(this, filter);
        _registered = true;
        _timer = new Timer(_ => Ask("every twenty seconds"), null, AskAgainEvery, AskAgainEvery);
        Show(_lock.State);

        // The always-there notice says what is true: waiting while locked, connected once open (LockWatchWords.Link).
        AetherLinkService.Words = () => LockWatchWords.Link(_lock.State);
        AetherLinkService.Refresh();
    }

    /// <summary>Stop waiting: the lock is open.</summary>
    public void Stop()
    {
        _lock.Changed -= OnChanged;
        _timer?.Dispose();
        _timer = null;
        if (_registered)
        {
            try { _context.UnregisterReceiver(this); } catch (Java.Lang.IllegalArgumentException) { }
            _registered = false;
        }

        Manager()?.Cancel(NotificationId);
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action == Intent.ActionUserPresent) Ask("the phone was unlocked", afterUnlock: true);
    }

    // Asked again. Opened, it says so; still shut after the phone was unlocked, it says what that unlock was not; still
    // shut on the twenty-second ask, it says nothing — why was said as the watch started.
    private void Ask(string why, bool afterUnlock = false)
    {
        try
        {
            if (_lock.TryOpen()) Log.Info(Tag, $"AetherNet is unlocked ({why})");
            else if (afterUnlock) Log.Info(Tag, LockWatchWords.UnlockDidNotOpen(_lock.State));
        }
        catch (Exception ex)
        {
            Log.Warn(Tag, $"AetherNet's lock could not be asked ({why}): {ex.Message}");
        }
    }

    private void OnChanged(LockState state)
    {
        // Locked for a new reason (the screen lock removed, say): why, once more.
        Log.Info(Tag, state == LockState.Open ? "AetherNet's lock: Open" : LockWatchWords.Why(state, PhoneUnlocked(), UnlockWindow));
        if (state == LockState.Open) Manager()?.Cancel(NotificationId);
        else Show(state);
        AetherLinkService.Refresh();
    }

    private void Show(LockState state)
    {
        if (state == LockState.Open) return;
        try
        {
            var manager = Manager();
            if (manager is null) return;
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
            {
                var channel = new NotificationChannel(ChannelId, "AetherNet locked", NotificationImportance.High)
                {
                    Description = "Shown while AetherNet waits for this phone to be unlocked.",
                };
                channel.SetSound(null, null);
                channel.EnableVibration(false);
                channel.SetShowBadge(false);
                manager.CreateNotificationChannel(channel);
            }

            var (title, text, ask) = LockWatchWords.Notice(state);

            var open = ask is not null
                ? new Intent(_context, typeof(AskActivity)).PutExtra(AskActivity.RadioExtra, ask).AddFlags(ActivityFlags.NewTask)
                : _context.PackageManager?.GetLaunchIntentForPackage(AetherPackage)?.AddFlags(ActivityFlags.NewTask);

            var builder = new NotificationCompat.Builder(_context, ChannelId)
                .SetContentTitle(title)
                .SetContentText(text)
                .SetStyle(new NotificationCompat.BigTextStyle().BigText(text))
                .SetSmallIcon(global::Android.Resource.Drawable.IcLockIdleLock)
                .SetPriority((int)NotificationPriority.High)
                .SetCategory(NotificationCompat.CategoryStatus)
                .SetOnlyAlertOnce(true)
                .SetOngoing(true);
            if (open is not null)
            {
                builder.SetContentIntent(PendingIntent.GetActivity(
                    _context, NotificationId, open, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent));
            }

            manager.Notify(NotificationId, builder.Build());
        }
        catch (Exception ex)
        {
            // Not shown: the phone's next unlock still opens AetherNet, and Aether still asks.
            Log.Warn(Tag, $"the locked notification was not shown: {ex.Message}");
        }
    }

    private NotificationManager? Manager() => _context.GetSystemService(Context.NotificationService) as NotificationManager;

    /// <summary>Whether the phone itself is unlocked now, its screen past its lock, by whatever means.</summary>
    private bool PhoneUnlocked() => _context.GetSystemService(Context.KeyguardService) is KeyguardManager { IsDeviceLocked: false };
}
