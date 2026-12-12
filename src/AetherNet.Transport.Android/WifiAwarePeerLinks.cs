// SPDX-License-Identifier: MIT
using System.Diagnostics.CodeAnalysis;

namespace AetherNet.Transport.Android;

/// <summary>
/// The connection each peer is linked over, by wire address. A newer connection replaces an older one, and an older one
/// closing never takes the newer one with it.
/// </summary>
/// <remarks>
/// Two phones that both publish and subscribe can bring up two data paths to each other, and a peer that drops and comes
/// back connects again before its old connection has noticed it is dead. Each connection used to remove its peer's
/// entry when it closed, whatever that entry had become since. So the old connection's late goodbye took out the new
/// link: the peer looked gone with a live socket to it sitting unused, and sends failed until something reconnected.
/// </remarks>
/// <typeparam name="TLink">One connection. Compared by reference: the same connection, not an equal-looking one.</typeparam>
internal sealed class WifiAwarePeerLinks<TLink> where TLink : class
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TLink> _links = new(StringComparer.Ordinal);

    /// <summary>The addresses a linked peer has said it goes by since it linked, each to the address its link is kept under.</summary>
    private readonly Dictionary<string, string> _alsoKnownAs = new(StringComparer.Ordinal);

    /// <summary>Whether no peer is linked.</summary>
    public bool IsEmpty
    {
        get { lock (_gate) return _links.Count == 0; }
    }

    /// <summary>The wire address of the peer linked longest, or null.</summary>
    public string? First
    {
        get { lock (_gate) return _links.Keys.FirstOrDefault(); }
    }

    /// <summary>Every linked peer's wire address.</summary>
    public IReadOnlyCollection<string> Peers
    {
        get { lock (_gate) return _links.Keys.ToArray(); }
    }

    /// <summary>
    /// Make this the connection a peer is reached over.
    /// </summary>
    /// <returns>
    /// The connection it replaced, if any. That one is left open: it may still deliver what it was carrying, and it
    /// closes on its own schedule without disturbing this one.
    /// </returns>
    public TLink? Set(string peer, TLink link)
    {
        ArgumentNullException.ThrowIfNull(link);

        lock (_gate)
        {
            _links.TryGetValue(peer, out var replaced);
            _links[peer] = link;
            return replaced;
        }
    }

    /// <summary>The connection a peer is reached over now.</summary>
    public bool TryGet(string peer, [MaybeNullWhen(false)] out TLink link)
    {
        lock (_gate) return _links.TryGetValue(peer, out link);
    }

    /// <summary>
    /// Whether a data path to this peer is worth asking for: not while it is linked already.
    /// </summary>
    /// <param name="peer">
    ///   The wire address the peer gave — in its discovery info or its hello — or null when it gave none.
    /// </param>
    /// <remarks>
    /// Two phones that both publish and subscribe ask for two data paths to each other, and on these phones the second
    /// never came up: PixieDust asked for its half every thirty seconds and timed out, while AngelDust's half came up and
    /// had every connection over it refused, all while the first path carried the call (2026-12-12). A peer that gave no
    /// address is asked for as before: there is nothing to look it up by.
    /// </remarks>
    public bool NeedsPath(string? peer)
    {
        if (string.IsNullOrEmpty(peer)) return true;
        lock (_gate)
        {
            if (_links.ContainsKey(peer)) return false;
            return !(_alsoKnownAs.TryGetValue(peer, out var linkedAs) && _links.ContainsKey(linkedAs));
        }
    }

    /// <summary>
    /// A linked peer now also goes by <paramref name="address"/>: its link stays kept under the address it linked with,
    /// and <see cref="NeedsPath"/> knows it by either.
    /// </summary>
    /// <returns>True when this is news: the peer is linked and had not said this address before.</returns>
    /// <remarks>
    /// Every phone's address rotates every fifteen minutes, on the same clock, while a link is kept under the address the
    /// peer gave when it linked. Its advert and its hellos carry the new address from then on, so without this a phone
    /// linked for a quarter of an hour looks like a new one to ask a second data path of — the churn
    /// <see cref="NeedsPath"/> is there to stop. A peer says its new address over its link as it rotates.
    /// </remarks>
    public bool AlsoKnownAs(string peer, string address)
    {
        if (string.IsNullOrEmpty(address) || string.Equals(peer, address, StringComparison.Ordinal)) return false;

        lock (_gate)
        {
            if (!_links.ContainsKey(peer)) return false;
            if (_alsoKnownAs.TryGetValue(address, out var was) && string.Equals(was, peer, StringComparison.Ordinal))
                return false;

            _alsoKnownAs[address] = peer;
            return true;
        }
    }

    /// <summary>
    /// Let go of a peer when its connection closes, but only if that connection is still the one it is reached over.
    /// </summary>
    /// <returns>True when the peer is no longer linked. False when a newer connection had already replaced this one.</returns>
    public bool RemoveIfCurrent(string peer, TLink link)
    {
        lock (_gate)
        {
            if (!_links.TryGetValue(peer, out var current) || !ReferenceEquals(current, link))
                return false;

            _links.Remove(peer);

            // The other addresses it went by go with it.
            foreach (var address in _alsoKnownAs.Where(a => string.Equals(a.Value, peer, StringComparison.Ordinal))
                         .Select(a => a.Key).ToArray())
                _alsoKnownAs.Remove(address);

            return true;
        }
    }

    /// <summary>Every connection, removed in one go, for a teardown to close each one.</summary>
    public IReadOnlyList<TLink> RemoveAll()
    {
        lock (_gate)
        {
            var all = _links.Values.ToArray();
            _links.Clear();
            _alsoKnownAs.Clear();
            return all;
        }
    }
}
