// SPDX-License-Identifier: MIT

using Xunit;
using PushBackoff = AetherNetNodeService.Android.PushBackoff;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// AetherNetService leaves an app that Android has frozen alone instead of pushing into it on every event
/// (<see cref="PushBackoff"/>): five seconds after the first failed push, twice as long after each one after, up to a
/// minute — and not at all once the app calls in. On AngelDust it pushed about 160 a minute into a frozen TxtMe, every
/// one failing, and was aborted every two to three hours (2026-12-02); a fixed five seconds still failed a push every
/// twelve seconds into an app frozen for hours (PixieDust, 2026-12-03).
/// </summary>
public class PushBackoffTests
{
    [Fact]
    public void An_app_is_pushed_to_until_a_push_fails()
    {
        var backoff = new PushBackoff();

        Assert.True(backoff.MayTry(0));
        Assert.True(backoff.MayTry(long.MaxValue));
    }

    [Fact]
    public void After_a_failed_push_the_app_is_left_alone_for_five_seconds()
    {
        var backoff = new PushBackoff();

        backoff.Failed(1_000);

        Assert.False(backoff.MayTry(1_000));
        Assert.False(backoff.MayTry(5_999));
        Assert.True(backoff.MayTry(6_000));
    }

    [Fact]
    public void Each_failure_after_the_first_doubles_the_wait_up_to_a_minute()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), PushBackoff.WaitAfter(1));
        Assert.Equal(TimeSpan.FromSeconds(10), PushBackoff.WaitAfter(2));
        Assert.Equal(TimeSpan.FromSeconds(40), PushBackoff.WaitAfter(4));
        Assert.Equal(TimeSpan.FromMinutes(1), PushBackoff.WaitAfter(5));
        Assert.Equal(TimeSpan.FromMinutes(1), PushBackoff.WaitAfter(1_000));
    }

    [Fact]
    public void A_push_that_gets_through_puts_the_app_back_on_every_push()
    {
        var backoff = new PushBackoff();

        backoff.Failed(1_000);
        backoff.Failed(6_000);
        backoff.Delivered();

        Assert.True(backoff.MayTry(6_001));
        backoff.Failed(7_000);
        Assert.True(backoff.MayTry(12_000));   // the first wait again, not the doubled one
    }

    [Fact]
    public void An_app_that_calls_in_is_awake_and_is_pushed_to_at_once()
    {
        var backoff = new PushBackoff();

        backoff.Failed(1_000);
        backoff.Failed(6_000);
        backoff.Woke();

        Assert.True(backoff.MayTry(6_001));
    }

    [Fact]
    public void A_frozen_app_is_tried_about_once_a_minute_not_on_every_push()
    {
        var backoff = new PushBackoff();
        var tried = 0;

        // AngelDust's rate: a push every 375 ms, for an hour, and every one into a frozen app fails.
        for (long now = 0; now < 3_600_000; now += 375)
        {
            if (!backoff.MayTry(now)) continue;
            tried++;
            backoff.Failed(now);
        }

        // 5 + 10 + 20 + 40 seconds, then once a minute: 63 tries in the hour, where it was 9,600.
        Assert.InRange(tried, 60, 64);
    }
}
