// SPDX-License-Identifier: MIT
using AetherNetNodeService;

namespace AetherNetService;

/// <summary>
/// What AetherNet's lock watch (<c>AndroidLockWatch</c>) shows and says while AetherNet is locked: its notification's
/// words, and the lines it logs. Kept here, apart from Android, so that a test holds them to what opens the lock.
/// </summary>
/// <remarks>
/// <para>
/// AetherNet's key opens only within two minutes of the phone's PIN, pattern, password or a strong fingerprint or face
/// (<c>AndroidNodeSeal</c>). A phone that is already unlocked when AetherNetService starts, after an update say, has had
/// none of those since, and its screen can stay unlocked for days.
/// </para>
/// <para>
/// On AngelDust and PixieDust (2026-12-05) both phones were unlocked, their screens on for 35 and 53 hours, and the
/// notification said "Unlock this phone to start AetherNet": the person had nothing to do that it named. The service
/// said nothing at all, while the phone's keystore refused AetherNet's key every twenty seconds, for hours.
/// </para>
/// </remarks>
internal static class LockWatchWords
{
    /// <summary>The notification for <paramref name="state"/>: its title and text, and what a tap on it asks for.</summary>
    public static (string Title, string Text, string? Ask) Notice(LockState state) => state switch
    {
        LockState.NoScreenLock => ("AetherNet needs a screen lock",
            "Set a PIN, pattern, password, fingerprint or face to use AetherNet.", NodeLockWords.AskScreenLock),
        LockState.KeyLost => ("AetherNet's key is gone",
            "This phone's screen lock was removed. Open Aether to restore with your 24 recovery words.", null),
        _ => ("AetherNet is locked", "Tap to enter your PIN, pattern or fingerprint to start AetherNet.", NodeLockWords.AskUnlock),
    };

    /// <summary>
    /// Why AetherNet is locked, and what opens it from where the phone is now. Said as the watch starts and when the
    /// reason changes, never on the watch's own twenty-second asks.
    /// </summary>
    /// <param name="state">Where AetherNet's lock stands.</param>
    /// <param name="phoneUnlocked">Whether the phone itself is unlocked now, its screen past its lock.</param>
    /// <param name="window">How long after the screen lock was passed the phone lets AetherNet's key be used.</param>
    public static string Why(LockState state, bool phoneUnlocked, TimeSpan window) => state switch
    {
        LockState.Open => "AetherNet is unlocked.",
        LockState.NoScreenLock =>"AetherNet is locked (NoScreenLock): this phone has no screen lock, and AetherNet's key needs one. "
            + "Its notification opens the phone's screen for setting one.",
        LockState.KeyLost => "AetherNet is locked (KeyLost): this phone's screen lock was removed, and AetherNet's key with it. "
            + "Aether restores the identity from the 24 recovery words.",
        _ when phoneUnlocked => $"AetherNet is locked ({state}): this phone is unlocked, but AetherNet's key opens only within {Span(window)} "
            + "of its PIN, pattern, password or a strong fingerprint or face, and an unlocked screen is none of those. "
            + "Its notification asks for one.",
        _ => $"AetherNet is locked ({state}): it opens when this phone is unlocked with its PIN, pattern, password or a strong "
            + "fingerprint or face, or when its notification is tapped and one of those is entered.",
    };

    /// <summary>The phone was unlocked, and AetherNet's key still did not open: what the unlock was not.</summary>
    /// <summary>
    /// What AetherNetService's always-there notice says — the one that keeps its process alive. It said "Aether is
    /// connected" while AetherNet was locked, with nothing connected (AngelDust and PixieDust, 5 December).
    /// </summary>
    public static (string Title, string Text) Link(LockState state) => state == LockState.Open
        ? ("Aether is connected", "Holding a link to a phone near you.")
        : ("AetherNet is waiting", "It connects once it is unlocked.");

    public static string UnlockDidNotOpen(LockState state) => state == LockState.Locked
        ? "AetherNet is still locked: the phone was unlocked, but not with its PIN, pattern, password or a strong fingerprint or "
            + "face, the only unlocks AetherNet's key takes. A face the phone calls weak, or a trusted place or watch, leaves it shut. "
            + "Its notification asks for one."
        : $"AetherNet is still locked ({state}): unlocking the phone does not open it.";

    // "2 minutes", "a minute", "90 seconds": whole minutes where the window is whole minutes.
    private static string Span(TimeSpan window)
    {
        var seconds = (long)window.TotalSeconds;
        if (seconds == 60) return "a minute";
        return seconds % 60 == 0 ? $"{seconds / 60} minutes" : $"{seconds} seconds";
    }
}
