// SPDX-License-Identifier: MIT

using Xunit;
using LockState = AetherNetService.LockState;
using LockWatchWords = AetherNetService.LockWatchWords;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// What AetherNet's lock watch on Android shows and says while AetherNet is locked
/// (<see cref="AetherNetService.LockWatchWords"/>). On AngelDust and PixieDust (2026-12-05) both phones were unlocked,
/// their screens on for 35 and 53 hours, and the notification said "Unlock this phone to start AetherNet": there was
/// nothing to do that it named. What opens the lock is the phone's PIN, pattern, password or a strong fingerprint or face
/// within two minutes, and a tap on the notification asks for it.
/// </summary>
public class LockWatchWordsTests
{
    private static readonly TimeSpan TwoMinutes = TimeSpan.FromSeconds(120);   // AndroidNodeSeal.UnlockWindowSeconds

    private const string WhatOpensIt = "PIN, pattern, password or a strong fingerprint or face";

    [Fact]
    public void The_locked_notification_asks_for_what_opens_the_lock()
    {
        var (title, text, ask) = LockWatchWords.Notice(LockState.Locked);

        Assert.Equal("AetherNet is locked", title);
        Assert.Equal("Tap to enter your PIN, pattern or fingerprint to start AetherNet.", text);
        Assert.Equal(NodeLockWords.AskUnlock, ask);   // the tap puts up the phone's own lock prompt
    }

    [Fact]
    public void The_other_notifications_still_send_the_person_where_they_did()
    {
        Assert.Equal(NodeLockWords.AskScreenLock, LockWatchWords.Notice(LockState.NoScreenLock).Ask);
        Assert.Null(LockWatchWords.Notice(LockState.KeyLost).Ask);   // Aether, for the 24 recovery words
    }

    [Fact]
    public void A_phone_left_unlocked_is_told_that_its_unlocked_screen_does_not_open_AetherNet()
    {
        var why = LockWatchWords.Why(LockState.Locked, phoneUnlocked: true, TwoMinutes);

        Assert.StartsWith("AetherNet is locked (Locked): this phone is unlocked", why);
        Assert.Contains($"within 2 minutes of its {WhatOpensIt}", why);
        Assert.Contains("an unlocked screen is none of those", why);
        Assert.EndsWith("Its notification asks for one.", why);
    }

    [Fact]
    public void A_locked_phone_is_told_which_unlocks_open_AetherNet()
    {
        var why = LockWatchWords.Why(LockState.Locked, phoneUnlocked: false, TwoMinutes);

        Assert.StartsWith("AetherNet is locked (Locked): it opens when this phone is unlocked", why);
        Assert.Contains(WhatOpensIt, why);
        Assert.Contains("its notification is tapped", why);
    }

    [Fact]
    public void The_time_named_is_the_keys_own()
    {
        Assert.Contains("within 2 minutes", LockWatchWords.Why(LockState.Locked, true, TimeSpan.FromSeconds(120)));
        Assert.Contains("within a minute", LockWatchWords.Why(LockState.Locked, true, TimeSpan.FromSeconds(60)));
        Assert.Contains("within 90 seconds", LockWatchWords.Why(LockState.Locked, true, TimeSpan.FromSeconds(90)));
    }

    [Fact]
    public void No_screen_lock_and_a_lost_key_each_say_what_brings_AetherNet_back()
    {
        foreach (var unlocked in new[] { true, false })
        {
            var noLock = LockWatchWords.Why(LockState.NoScreenLock, unlocked, TwoMinutes);
            var lost = LockWatchWords.Why(LockState.KeyLost, unlocked, TwoMinutes);

            Assert.StartsWith("AetherNet is locked (NoScreenLock): this phone has no screen lock", noLock);
            Assert.StartsWith("AetherNet is locked (KeyLost): this phone's screen lock was removed", lost);
            Assert.Contains("24 recovery words", lost);
        }
    }

    /// <summary>
    /// The notice that keeps AetherNetService's process alive is up while AetherNet is locked too; it said "Aether is
    /// connected" there, with nothing connected (AngelDust and PixieDust, 5 December).
    /// </summary>
    [Fact]
    public void The_always_there_notice_says_connected_only_once_AetherNet_is_open()
    {
        Assert.Equal(("Aether is connected", "Holding a link to a phone near you."), LockWatchWords.Link(LockState.Open));
        foreach (var shut in new[] { LockState.Locked, LockState.NoScreenLock, LockState.KeyLost })
        {
            var (title, text) = LockWatchWords.Link(shut);
            Assert.DoesNotContain("connected", title, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("It connects once it is unlocked.", text);
        }
    }

    /// <summary>
    /// What apps are told while AetherNet is locked: it said "Unlock this device to start it" to apps on phones that were
    /// unlocked. It names what opens it, and an app still reads the old words and the new as the same reason.
    /// </summary>
    [Fact]
    public void Apps_are_told_what_opens_AetherNet_and_read_it_as_locked_either_way()
    {
        Assert.Contains("PIN, password, pattern, fingerprint or face", NodeLockWords.Locked);
        Assert.DoesNotContain("Unlock this device", NodeLockWords.Locked);
        Assert.Equal(LockReason.Locked, NodeLockWords.ReasonOf(NodeLockWords.Locked));
        Assert.Equal(LockReason.Locked, NodeLockWords.ReasonOf("AetherNet is locked. Unlock this device to start it."));
    }

    [Fact]
    public void An_unlock_that_does_not_open_AetherNet_says_which_unlocks_do()
    {
        var said = LockWatchWords.UnlockDidNotOpen(LockState.Locked);

        Assert.StartsWith("AetherNet is still locked: the phone was unlocked, but not with its " + WhatOpensIt, said);
        Assert.Contains("A face the phone calls weak, or a trusted place or watch, leaves it shut.", said);
        Assert.Equal("AetherNet is still locked (KeyLost): unlocking the phone does not open it.",
            LockWatchWords.UnlockDidNotOpen(LockState.KeyLost));
    }
}
