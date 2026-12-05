// SPDX-License-Identifier: MIT
#if ANDROID
using Android.Content;

namespace AetherNetNodeService.Android;

/// <summary>
/// Aether, the app with the screens. AetherNetService runs this library, so its own package name is the service's, and
/// the service's own launch is its permission prompts: what a person taps to answer a call, or to go back to one, has to
/// open Aether by name.
/// </summary>
internal static class AetherApp
{
    /// <summary>Aether's package. The service's manifest names it in its queries, so the service can see it.</summary>
    public const string Package = "com.bhengubv.aethernet";

    /// <summary>Aether's own launch, brought to the front; null when Aether is not on this device (a watch).</summary>
    public static Intent? Open(Context context) =>
        context.PackageManager?.GetLaunchIntentForPackage(Package)?.SetFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
}
#endif
