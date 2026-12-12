// SPDX-License-Identifier: MIT

namespace AetherNetNodeService.Android;

/// <summary>
/// What the call's foreground service (<c>AetherCallService</c>) does each time it is started, by the node or by Aether.
/// </summary>
/// <remarks>
/// <para>
/// Android lets a call's service record only while an app on the screen is the one that started it. AetherNetService never
/// has the screen, so a hold it starts itself is refused the microphone (from Android 14 the refusal is said; before that
/// the recording only goes quiet), and the call was silent whenever Aether was not in front: 17 seconds of nothing from
/// PixieDust with Aether sent to the home screen (2026-12-12), and a call on 10 December silent for 19 minutes. So Aether
/// starts the same service while it is on the screen, and from then the call keeps the microphone wherever the person goes.
/// </para>
/// <para>
/// Once the call holds the microphone it is never given back mid-call. Android grants it with the start that came from the
/// screen and no later start takes it away (ActiveServices.setFgsRestrictionLocked replaces only a reason that was
/// denied), so starting the service again, or asking for less, could only ever lose it.
/// </para>
/// </remarks>
internal static class CallHoldRule
{
    /// <summary>What one start of the service does.</summary>
    internal enum Step
    {
        /// <summary>The call holds no microphone yet: ask for the microphone and the link together.</summary>
        HoldTheMicrophone,

        /// <summary>The call holds the microphone already: the notification is told who the call is with, and nothing else.</summary>
        KeepIt,

        /// <summary>There is no call to hold: into the foreground if Android is waiting for that, and then let go.</summary>
        LetGo,
    }

    /// <summary>What a start does, from whether the node has a call and whether the call holds the microphone.</summary>
    public static Step OnStart(bool callIsOn, bool holdsMicrophone) =>
        !callIsOn ? Step.LetGo
        : holdsMicrophone ? Step.KeepIt
        : Step.HoldTheMicrophone;

    /// <summary>
    /// When the phone refuses the microphone: whether to take the link alone. Only when the service is not in the
    /// foreground yet, which Android requires of a service started as a foreground one; a service already holding the
    /// link keeps it as it is.
    /// </summary>
    public static bool TakeTheLinkAlone(bool inForeground) => !inForeground;

    /// <summary>
    /// Whether the node's own hold, as its call connects, has Android start the service: not when the call already holds
    /// the microphone, which Aether's start gave it. The notification is told who the call is with instead.
    /// </summary>
    public static bool NodeStarts(bool holdsMicrophone) => !holdsMicrophone;
}
