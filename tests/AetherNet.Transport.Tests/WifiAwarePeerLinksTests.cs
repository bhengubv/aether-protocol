// SPDX-License-Identifier: MIT

using AetherNet.Transport.Android;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// Which connection each Wi-Fi Aware peer is reached over.
///
/// <para>
/// A peer that drops and comes back connects again before its old connection notices it is dead, and two phones that
/// both publish and subscribe can hold two connections to each other. Each connection used to remove its peer when it
/// closed, whatever the entry had become: the old one's late goodbye unlinked the new one.
/// </para>
/// </summary>
public class WifiAwarePeerLinksTests
{
    /// <summary>A connection. A record on purpose: two of them can be equal and still be different connections.</summary>
    private sealed record Connection(string Name);

    private const string Peer = "ERID-AB12";

    /// <summary>The newer connection is the one a peer is reached over, and the one it replaced is handed back.</summary>
    [Fact]
    public void A_newer_connection_replaces_the_older()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var old = new Connection("old");
        var replacement = new Connection("new");

        Assert.Null(links.Set(Peer, old));
        Assert.Same(old, links.Set(Peer, replacement));

        Assert.True(links.TryGet(Peer, out var current));
        Assert.Same(replacement, current);
    }

    /// <summary>
    /// The case this exists for: the old connection closes after the new one has taken over, and the peer stays linked
    /// over the new one.
    /// </summary>
    [Fact]
    public void An_old_connection_closing_after_its_replacement_leaves_the_peer_linked()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var old = new Connection("old");
        var replacement = new Connection("new");
        links.Set(Peer, old);
        links.Set(Peer, replacement);

        Assert.False(links.RemoveIfCurrent(Peer, old));

        Assert.False(links.IsEmpty);
        Assert.Equal(Peer, links.First);
        Assert.True(links.TryGet(Peer, out var current));
        Assert.Same(replacement, current);
    }

    /// <summary>The connection a peer is reached over closing does unlink it.</summary>
    [Fact]
    public void The_current_connection_closing_unlinks_the_peer()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var only = new Connection("only");
        links.Set(Peer, only);

        Assert.True(links.RemoveIfCurrent(Peer, only));

        Assert.True(links.IsEmpty);
        Assert.Null(links.First);
        Assert.False(links.TryGet(Peer, out _));
    }

    /// <summary>
    /// The same connection, not an equal-looking one: two connections can carry the same description and still be two
    /// sockets, and the wrong one must not unlink the peer.
    /// </summary>
    [Fact]
    public void Connections_are_told_apart_by_identity_not_by_equality()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var current = new Connection("socket");
        var lookalike = new Connection("socket");
        Assert.Equal(current, lookalike);

        links.Set(Peer, current);

        Assert.False(links.RemoveIfCurrent(Peer, lookalike));
        Assert.False(links.IsEmpty);
    }

    /// <summary>One peer's connection closing leaves the others linked.</summary>
    [Fact]
    public void Peers_are_unlinked_one_at_a_time()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var a = new Connection("a");
        var b = new Connection("b");
        links.Set("ERID-A", a);
        links.Set("ERID-B", b);

        links.RemoveIfCurrent("ERID-A", a);

        Assert.Equal("ERID-B", Assert.Single(links.Peers));
    }

    /// <summary>Stopping the radio hands back every connection to be closed, and nobody is linked after it.</summary>
    [Fact]
    public void A_teardown_hands_back_every_connection()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var a = new Connection("a");
        var b = new Connection("b");
        links.Set("ERID-A", a);
        links.Set("ERID-B", b);

        var closed = links.RemoveAll();

        Assert.Equal(2, closed.Count);
        Assert.Contains(a, closed);
        Assert.Contains(b, closed);
        Assert.True(links.IsEmpty);
    }
}
