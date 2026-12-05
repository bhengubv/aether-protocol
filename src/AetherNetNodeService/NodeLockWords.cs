// SPDX-License-Identifier: MIT

namespace AetherNetNodeService;

/// <summary>
/// What AetherNetService answers while it is locked, with <c>AetherNodeErrorCode.NodeLocked</c>: the same words on
/// every system and in every app, so an app can tell which of the three it is and offer the one thing that opens it —
/// the phone's own unlock, the phone's own screen for setting a lock, or the 24 recovery words.
/// </summary>
/// <remarks>
/// AetherNetService works only on a device with a screen lock, and opens nothing of itself — not its identity, not its
/// sessions, not its radios — until that lock has been passed since it started. Access to the device is not the gate;
/// access to AetherNet is, so a device that is taken, or left unlocked, does not hand over the person's other nodes.
/// The same file is compiled into the Aether app (linked, like the menu's <c>NodeOp</c>), so the two never disagree.
/// </remarks>
public static class NodeLockWords
{
    /// <summary>Started, and waiting for the person to unlock AetherNet.</summary>
    /// <remarks>
    /// It said "Unlock this device to start it" — and the device was unlocked: AngelDust and PixieDust, 5 December, their
    /// screens on for a day and more. What opens AetherNet is the device's PIN, password, pattern, or a strong fingerprint
    /// or face, entered: an unlocked screen is not that. An app that knew the old words still reads these as
    /// <see cref="LockReason.Locked"/> (<see cref="ReasonOf"/>).
    /// </remarks>
    public const string Locked = "AetherNet is locked. Enter this device's PIN, password, pattern, fingerprint or face to start it.";

    /// <summary>The device has no screen lock, so there is nothing to open AetherNet with.</summary>
    public const string NoScreenLock =
        "AetherNet works only on a device with a screen lock: a PIN, pattern, password, fingerprint or face.";

    /// <summary>
    /// The screen lock was removed after AetherNet was sealed with it, and the phone has destroyed the key: what was
    /// sealed is gone from this device. The 24 recovery words bring the same AetherTag back.
    /// </summary>
    public const string KeyLost =
        "This device's screen lock was removed, so AetherNet's key can no longer be opened. Restore it with your 24 recovery words, or start again.";

    /// <summary>
    /// The 24 words, adding a device, or showing this device's pairing code, asked for without the person confirming it is
    /// them just before.
    /// </summary>
    public const string ConfirmFirst = "Confirm it's you first.";

    /// <summary>What an app tells AetherNetService's prompt screen to ask for, to unlock it.</summary>
    public const string AskUnlock = "Unlock";

    /// <summary>What an app tells AetherNetService's prompt screen to ask for, to set a screen lock.</summary>
    public const string AskScreenLock = "Screen lock";

    /// <summary>What an app tells AetherNetService's prompt screen to ask for, to confirm it is the owner for one thing.</summary>
    public const string AskConfirm = "Confirm";

    /// <summary>The extra that says, in the phone's own prompt, what the confirmation is for.</summary>
    public const string ReasonExtra = "reason";

    /// <summary>What a confirmation is for: showing the 24 recovery words.</summary>
    public const string ShowRecoveryWords = "Show your 24 recovery words";

    /// <summary>What a confirmation is for: adding a device whose pairing code this device read.</summary>
    public const string AddDevice = "Add a device";

    /// <summary>
    /// What a confirmation is for: showing this device's pairing code, so a device the person already has can add it.
    /// Both ends of a pairing are confirmed, each on its own device, so neither can be paired on the quiet by whoever
    /// happens to hold it.
    /// </summary>
    public const string PairThisDevice = "Pair this device";

    /// <summary>Which of the three a NodeLocked answer is, from its words.</summary>
    public static LockReason ReasonOf(string? message) => message switch
    {
        NoScreenLock => LockReason.NoScreenLock,
        KeyLost => LockReason.KeyLost,
        ConfirmFirst => LockReason.ConfirmFirst,
        _ => LockReason.Locked,
    };
}

/// <summary>Why AetherNetService answered <c>NodeLocked</c>.</summary>
public enum LockReason
{
    /// <summary>Waiting for the device to be unlocked.</summary>
    Locked,

    /// <summary>The device has no screen lock.</summary>
    NoScreenLock,

    /// <summary>The screen lock was removed and the key went with it.</summary>
    KeyLost,

    /// <summary>The person has to confirm it is them for this one thing.</summary>
    ConfirmFirst,
}
