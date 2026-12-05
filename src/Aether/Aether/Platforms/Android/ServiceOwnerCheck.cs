// SPDX-License-Identifier: MIT
using Android.App;
using Android.Content;
using AetherNetNodeService;
using AetherNetNodeService.Client;

namespace Aether.Platforms.Android;

/// <summary>
/// The owner check that AetherNetService counts: its own see-through screen puts up the phone's own prompt — the PIN,
/// pattern, password, or a strong fingerprint or face — over this app, and AetherNetService itself records that the
/// person confirmed, for that one thing, for a minute. The 24 recovery words are handed out only after that, whichever
/// app asks, so a check in this app's own process would not open them.
/// </summary>
/// <remarks>
/// Started for a result from the screen the person is on, so the prompt comes up over it and they never leave it. The
/// answer comes back through the activity (<see cref="OnActivityResult"/>).
/// </remarks>
internal sealed class ServiceOwnerCheck : IOwnerCheck
{
    /// <summary>The activity result code AetherNetService's prompt answers on. Distinct from the app's other ones.</summary>
    public const int RequestCode = 0x4F43;

    private const string AskActivity = "com.bhengubv.aethernetservice.AskActivity";
    private const string RadioExtra = "radio";

    private static TaskCompletionSource<OwnerCheck>? _waiting;

    private readonly Func<Activity?> _screen;
    private readonly string _servicePackage;

    /// <param name="screen">The screen the person is on, which the prompt comes up over.</param>
    /// <param name="servicePackage">AetherNetService's package name.</param>
    public ServiceOwnerCheck(Func<Activity?> screen, string servicePackage)
    {
        _screen = screen ?? throw new ArgumentNullException(nameof(screen));
        _servicePackage = servicePackage;
    }

    public Task<OwnerCheck> ConfirmAsync(string reason, CancellationToken cancellationToken = default)
    {
        var screen = _screen() ?? throw new InvalidOperationException("There is no screen to ask on.");
        var answer = new TaskCompletionSource<OwnerCheck>(TaskCreationOptions.RunContinuationsAsynchronously);

        // One check at a time; a second one replaces the first, which then counts as not confirmed.
        Interlocked.Exchange(ref _waiting, answer)?.TrySetResult(OwnerCheck.NotConfirmed);
        cancellationToken.Register(() => answer.TrySetResult(OwnerCheck.NotConfirmed));

        screen.RunOnUiThread(() =>
        {
            try
            {
                var intent = new Intent().SetComponent(new ComponentName(_servicePackage, AskActivity))
                    .PutExtra(RadioExtra, NodeLockWords.AskConfirm)
                    .PutExtra(NodeLockWords.ReasonExtra, reason);
                screen.StartActivityForResult(intent, RequestCode);
            }
            catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException)
            {
                // An AetherNetService from before it could confirm: nothing to ask with.
                answer.TrySetResult(OwnerCheck.NotConfirmed);
            }
        });

        return answer.Task;
    }

    /// <summary>Hand the activity's result here. True when it was this check's result.</summary>
    public static bool OnActivityResult(int requestCode, Result resultCode)
    {
        if (requestCode != RequestCode) return false;
        Interlocked.Exchange(ref _waiting, null)
            ?.TrySetResult(resultCode == Result.Ok ? OwnerCheck.Confirmed : OwnerCheck.NotConfirmed);
        return true;
    }
}
