// SPDX-License-Identifier: MIT

using AetherNet.Transport.Android;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// One chain of retries per Wi-Fi Aware data path.
/// </summary>
/// <remarks>
/// PixieDust, 2026-12-12: a path that failed was due a retry in three seconds when the radio was linked again and asked
/// for it afresh. That ask failed too and scheduled its own retry, and from then on two chains ran side by side to the
/// end — retry 1, 2 and 3, each twice.
/// </remarks>
public class WifiAwareRetriesDueTests
{
    private const string Path = "subscribe:266";

    [Fact]
    public void A_retry_scheduled_is_due_until_it_is_taken()
    {
        var due = new WifiAwareRetriesDue();
        var ticket = due.Schedule(Path);

        Assert.True(due.IsDue(Path));
        Assert.True(due.TryTake(Path, ticket));
        Assert.False(due.IsDue(Path));
    }

    /// <summary>A retry due for one path holds back no other: a fresh ask for a path with nothing due goes ahead.</summary>
    [Fact]
    public void Nothing_is_due_for_a_path_never_retried()
    {
        var due = new WifiAwareRetriesDue();
        due.Schedule("subscribe:1");

        Assert.False(due.IsDue(Path));
    }

    /// <summary>A retry scheduled in place of another is the one that asks; the one it replaced asks nothing.</summary>
    [Fact]
    public void A_retry_replaced_by_a_later_one_asks_nothing()
    {
        var due = new WifiAwareRetriesDue();
        var first = due.Schedule(Path);
        var second = due.Schedule(Path);

        Assert.False(due.TryTake(Path, first));
        Assert.True(due.TryTake(Path, second));
    }

    [Fact]
    public void A_retry_is_taken_once()
    {
        var due = new WifiAwareRetriesDue();
        var ticket = due.Schedule(Path);

        Assert.True(due.TryTake(Path, ticket));
        Assert.False(due.TryTake(Path, ticket));
    }

    [Fact]
    public void Going_down_forgets_every_retry_due()
    {
        var due = new WifiAwareRetriesDue();
        var ticket = due.Schedule(Path);

        due.Clear();

        Assert.False(due.IsDue(Path));
        Assert.False(due.TryTake(Path, ticket));
    }
}
