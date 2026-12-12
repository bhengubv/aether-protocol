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

    // ── One data path per pair of phones ─────────────────────────────────────

    /// <summary>
    /// A peer linked already, over the path the other way round, needs no second one.
    /// </summary>
    /// <remarks>
    /// The second never came up on these phones: PixieDust asked for its half every thirty seconds and timed out, while
    /// AngelDust's half came up and had every connection over it refused, all while the first path carried the call
    /// (2026-12-12).
    /// </remarks>
    [Fact]
    public void A_peer_linked_already_needs_no_second_path()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        links.Set(Peer, new Connection("first"));

        Assert.False(links.NeedsPath(Peer));
    }

    [Fact]
    public void A_peer_not_linked_needs_a_path()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        links.Set("ERID-OTHER", new Connection("someone else"));

        Assert.True(links.NeedsPath(Peer));
    }

    /// <summary>A peer that gave no address is asked for as before: there is nothing to look it up by.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_peer_that_gave_no_address_is_asked_for_as_before(string? address)
    {
        var links = new WifiAwarePeerLinks<Connection>();
        links.Set(Peer, new Connection("first"));

        Assert.True(links.NeedsPath(address));
    }

    /// <summary>Once its link ends, a peer needs a path again.</summary>
    [Fact]
    public void A_peer_whose_link_ended_needs_a_path_again()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var only = new Connection("only");
        links.Set(Peer, only);

        Assert.True(links.RemoveIfCurrent(Peer, only));

        Assert.True(links.NeedsPath(Peer));
    }

    // ── A linked peer whose address rotates ──────────────────────────────────

    private const string Rotated = "ERID-ROTATED";

    /// <summary>
    /// A linked peer whose address rotated, and said so over its link, is still a peer linked already: its advert and its
    /// hellos carry the new address from then on, and every phone's address rotates every fifteen minutes on the same
    /// clock. Without this, a link a quarter of an hour old looks like a new phone to ask a second data path of.
    /// </summary>
    [Fact]
    public void A_peer_that_said_its_new_address_needs_no_second_path_under_it()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        links.Set(Peer, new Connection("first"));
        Assert.True(links.NeedsPath(Rotated));

        Assert.True(links.AlsoKnownAs(Peer, Rotated));

        Assert.False(links.NeedsPath(Rotated));
        Assert.False(links.NeedsPath(Peer));
    }

    [Fact]
    public void Saying_the_same_address_twice_is_news_once()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        links.Set(Peer, new Connection("first"));

        Assert.True(links.AlsoKnownAs(Peer, Rotated));
        Assert.False(links.AlsoKnownAs(Peer, Rotated));
        Assert.False(links.AlsoKnownAs(Peer, Peer));
    }

    /// <summary>Only a linked peer can go by another address: a phone that is not linked has nothing to answer to it.</summary>
    [Fact]
    public void A_peer_not_linked_cannot_go_by_another_address()
    {
        var links = new WifiAwarePeerLinks<Connection>();

        Assert.False(links.AlsoKnownAs(Peer, Rotated));
        Assert.True(links.NeedsPath(Rotated));
    }

    /// <summary>The addresses a peer went by end with its link, so a path under any of them is worth asking for again.</summary>
    [Fact]
    public void The_addresses_a_peer_went_by_end_with_its_link()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        var only = new Connection("only");
        links.Set(Peer, only);
        links.AlsoKnownAs(Peer, Rotated);

        Assert.True(links.RemoveIfCurrent(Peer, only));

        Assert.True(links.NeedsPath(Rotated));
    }

    [Fact]
    public void A_teardown_forgets_every_address_too()
    {
        var links = new WifiAwarePeerLinks<Connection>();
        links.Set(Peer, new Connection("first"));
        links.AlsoKnownAs(Peer, Rotated);

        links.RemoveAll();
        links.Set("ERID-SOMEONE-ELSE", new Connection("second"));

        Assert.True(links.NeedsPath(Rotated));
    }
}
