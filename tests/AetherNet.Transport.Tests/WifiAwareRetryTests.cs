// SPDX-License-Identifier: MIT

using AetherNet.Transport.Android;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// When the Wi-Fi Aware radio asks again for a path that failed or went away: soon, then less often, then not until
/// something changes. Unbounded, a peer that walked away would keep the radio busy for ever.
/// </summary>
public class WifiAwareRetryTests
{
    /// <summary>Each retry waits longer than the one before.</summary>
    [Fact]
    public void Retries_wait_longer_each_time()
    {
        var first = WifiAwareRetry.Delay(1);
        var second = WifiAwareRetry.Delay(2);
        var third = WifiAwareRetry.Delay(3);

        Assert.NotNull(first);
        Assert.True(second > first);
        Assert.True(third > second);
    }

    /// <summary>The retries run out.</summary>
    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(100)]
    public void Retries_are_bounded(int retry)
    {
        Assert.Null(WifiAwareRetry.Delay(retry));
    }

    [Fact]
    public void There_is_no_retry_before_the_first()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WifiAwareRetry.Delay(0));
    }

    /// <summary>A path that never linked counts one retry more.</summary>
    [Fact]
    public void A_path_that_never_linked_counts_towards_the_limit()
    {
        Assert.Equal(1, WifiAwareRetry.Next(0, linkedFor: null));
        Assert.Equal(3, WifiAwareRetry.Next(2, linkedFor: null));
    }

    /// <summary>
    /// A link that lasted, then dropped, is a disconnection to recover from, not one more failure: the retries start
    /// over, so a phone that has been linked for an hour still reconnects after its fourth drop.
    /// </summary>
    [Fact]
    public void A_link_that_lasted_starts_the_retries_over()
    {
        Assert.Equal(1, WifiAwareRetry.Next(3, linkedFor: WifiAwareRetry.StableLink));
        Assert.Equal(1, WifiAwareRetry.Next(3, linkedFor: TimeSpan.FromHours(1)));
    }

    /// <summary>A peer that links and drops at once cannot keep the retries going for ever.</summary>
    [Fact]
    public void A_link_that_dropped_at_once_still_counts()
    {
        Assert.Equal(4, WifiAwareRetry.Next(3, linkedFor: TimeSpan.FromSeconds(1)));
        Assert.Null(WifiAwareRetry.Delay(WifiAwareRetry.Next(3, linkedFor: TimeSpan.FromSeconds(1))));
    }
}
