// SPDX-License-Identifier: MIT

using AetherNet.Transport.Android;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// The data paths the Wi-Fi Aware radio has asked Android for.
///
/// <para>
/// One field used to hold "the" network callback, so each new request overwrote the last and none of the earlier ones
/// could be released; every re-announcement of a path's capabilities started another connection. On a phone the
/// request is Android's network callback; here it is any object, which is all the book needs to know.
/// </para>
/// </summary>
public class WifiAwareDataPathsTests
{
    private sealed class Request;

    private const string Peer = "subscribe:7";

    // ── Repeated callbacks ────────────────────────────────────────────────────

    /// <summary>A peer found twice, or greeting twice, asks for the path it already has: one request, not two.</summary>
    [Fact]
    public void A_second_request_for_a_path_already_asked_for_is_refused()
    {
        var paths = new WifiAwareDataPaths<Request>();

        Assert.True(paths.TryAdd(Peer, new Request()));
        Assert.False(paths.TryAdd(Peer, new Request()));
        Assert.Equal(1, paths.Count);
    }

    /// <summary>The other role to the same peer, and the same role to another peer, are paths of their own.</summary>
    [Fact]
    public void Each_peer_and_role_is_its_own_path()
    {
        var paths = new WifiAwareDataPaths<Request>();

        Assert.True(paths.TryAdd("subscribe:7", new Request()));
        Assert.True(paths.TryAdd("publish:7", new Request()));
        Assert.True(paths.TryAdd("subscribe:8", new Request()));
        Assert.Equal(3, paths.Count);
    }

    /// <summary>
    /// Capabilities are announced again whenever the signal or bandwidth changes. Only the first announcement
    /// connects; the rest find the path taken.
    /// </summary>
    [Fact]
    public void Repeated_capability_reports_connect_once()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var request = new Request();
        paths.TryAdd(Peer, request);

        Assert.True(paths.TryClaim(Peer, request));
        Assert.False(paths.TryClaim(Peer, request));
        Assert.False(paths.TryClaim(Peer, request));
    }

    /// <summary>Reports arrive on Android's thread while a retry runs on another: still exactly one connection.</summary>
    [Fact]
    public async Task Concurrent_reports_still_connect_once()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var request = new Request();
        paths.TryAdd(Peer, request);

        using var start = new ManualResetEventSlim();
        var claims = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => { start.Wait(); return paths.TryClaim(Peer, request); }))
            .ToArray();
        start.Set();

        var won = await Task.WhenAll(claims);

        Assert.Single(won, claimed => claimed);
    }

    /// <summary>A report that came before the peer's address gives its claim back, so a later report can connect.</summary>
    [Fact]
    public void A_report_with_nothing_to_dial_lets_the_next_one_connect()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var request = new Request();
        paths.TryAdd(Peer, request);

        Assert.True(paths.TryClaim(Peer, request));
        paths.Unclaim(Peer, request);

        Assert.True(paths.TryClaim(Peer, request));
    }

    // ── Cleanup, failure and teardown ─────────────────────────────────────────

    /// <summary>
    /// A path lost and then found unavailable reports both, and only one of them may release the request: releasing
    /// twice is what Android refuses, and releasing never is the leak.
    /// </summary>
    [Fact]
    public void A_path_is_let_go_exactly_once()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var request = new Request();
        paths.TryAdd(Peer, request);

        Assert.True(paths.TryRemove(Peer, request));
        Assert.False(paths.TryRemove(Peer, request));
        Assert.Equal(0, paths.Count);
    }

    /// <summary>A failed connection lets its path go, and the peer can be asked for again, rather than never.</summary>
    [Fact]
    public void A_failed_connection_does_not_stop_the_peer_being_asked_for_again()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var failed = new Request();
        paths.TryAdd(Peer, failed);
        paths.TryClaim(Peer, failed);

        Assert.True(paths.TryRemove(Peer, failed));

        var again = new Request();
        Assert.True(paths.TryAdd(Peer, again));
        Assert.True(paths.TryClaim(Peer, again));
    }

    /// <summary>
    /// The late report of a request already let go and replaced cannot remove, claim or release the request that
    /// replaced it.
    /// </summary>
    [Fact]
    public void A_late_report_from_a_replaced_request_leaves_its_replacement_alone()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var old = new Request();
        paths.TryAdd(Peer, old);
        paths.TryRemove(Peer, old);

        var replacement = new Request();
        paths.TryAdd(Peer, replacement);

        Assert.False(paths.TryClaim(Peer, old));
        Assert.False(paths.TryRemove(Peer, old));
        paths.Unclaim(Peer, old);

        Assert.True(paths.Contains(Peer));
        Assert.True(paths.TryClaim(Peer, replacement));
    }

    /// <summary>A report for a path never asked for, or already let go, claims nothing.</summary>
    [Fact]
    public void A_report_for_an_unknown_path_claims_nothing()
    {
        var paths = new WifiAwareDataPaths<Request>();

        Assert.False(paths.TryClaim(Peer, new Request()));
        Assert.False(paths.TryRemove(Peer, new Request()));
    }

    /// <summary>
    /// Stopping the radio hands back every request still outstanding to be released, and leaves the book empty and
    /// usable: a radio stopped and linked again asks for paths afresh.
    /// </summary>
    [Fact]
    public void A_teardown_releases_every_request_and_the_radio_can_ask_again()
    {
        var paths = new WifiAwareDataPaths<Request>();
        var requests = new[] { new Request(), new Request(), new Request() };
        paths.TryAdd("subscribe:1", requests[0]);
        paths.TryAdd("publish:1", requests[1]);
        paths.TryAdd("subscribe:2", requests[2]);
        paths.TryClaim("publish:1", requests[1]);

        var released = paths.RemoveAll();

        Assert.Equal(requests.Length, released.Count);
        Assert.All(requests, request => Assert.Contains(request, released));
        Assert.Equal(0, paths.Count);
        Assert.Empty(paths.RemoveAll());

        var again = new Request();
        Assert.True(paths.TryAdd("subscribe:1", again));
        Assert.True(paths.TryClaim("subscribe:1", again));
    }
}
