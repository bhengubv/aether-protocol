// SPDX-License-Identifier: MIT
namespace AetherNet.Transport.Android;

/// <summary>
/// The Wi-Fi Aware data paths this phone has asked Android for, one per peer and role, and which of them a connection
/// currently holds.
/// </summary>
/// <remarks>
/// <para>
/// Android reports on a data path through the callback its request was made with, and it reports often. A peer that
/// greets twice, or is found twice, asks for the same path again; a path that is up has its capabilities announced
/// again whenever its signal or bandwidth changes. One field holding "the" callback lost every request but the last, so
/// none of the others could ever be released, and every re-announcement started another connection.
/// </para>
/// <para>
/// So each path is written down once, under its key, with the request that owns it. A second request for a key already
/// held is refused. Only one claim at a time may connect over a path. And a path is forgotten only by the request that
/// owns it, so a late report from a request that has since been replaced cannot remove its replacement.
/// </para>
/// </remarks>
/// <typeparam name="TRequest">What identifies one request: on a phone, the network callback it was made with.</typeparam>
internal sealed class WifiAwareDataPaths<TRequest> where TRequest : class
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _paths = new(StringComparer.Ordinal);

    private sealed class Entry(TRequest request)
    {
        public TRequest Request { get; } = request;

        /// <summary>A connection attempt, or the connection it made, is using this path.</summary>
        public bool Claimed { get; set; }
    }

    /// <summary>How many paths are requested or up.</summary>
    public int Count
    {
        get { lock (_gate) return _paths.Count; }
    }

    /// <summary>Whether a path under this key is requested or up.</summary>
    public bool Contains(string key)
    {
        lock (_gate) return _paths.ContainsKey(key);
    }

    /// <summary>
    /// Write down the request for a path, unless that path already has one.
    /// </summary>
    /// <returns>False when a request for this key is already outstanding. The caller then makes no second one.</returns>
    public bool TryAdd(string key, TRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate) return _paths.TryAdd(key, new Entry(request));
    }

    /// <summary>
    /// Claim a path for one connection.
    /// </summary>
    /// <returns>
    /// True for the first claim only. False while another claim holds the path, and false for a request that no longer
    /// owns it, which is how a callback arriving after its path was let go is turned away.
    /// </returns>
    public bool TryClaim(string key, TRequest request)
    {
        lock (_gate)
        {
            if (!_paths.TryGetValue(key, out var entry) || !ReferenceEquals(entry.Request, request) || entry.Claimed)
                return false;

            entry.Claimed = true;
            return true;
        }
    }

    /// <summary>
    /// Give a claim back without letting go of the path, so the next report about it may claim it again: for a report
    /// that arrived before it carried what the connection needs.
    /// </summary>
    public void Unclaim(string key, TRequest request)
    {
        lock (_gate)
        {
            if (_paths.TryGetValue(key, out var entry) && ReferenceEquals(entry.Request, request))
                entry.Claimed = false;
        }
    }

    /// <summary>
    /// Forget a path, if this request still owns it.
    /// </summary>
    /// <returns>
    /// True for the one call that removed it. A path lost and found unavailable reports both, and a teardown can get
    /// there first; only the call that gets true releases the request, so it is released exactly once.
    /// </returns>
    public bool TryRemove(string key, TRequest request)
    {
        lock (_gate)
        {
            if (!_paths.TryGetValue(key, out var entry) || !ReferenceEquals(entry.Request, request))
                return false;

            _paths.Remove(key);
            return true;
        }
    }

    /// <summary>
    /// Every request still outstanding, removed in one go, for a teardown to release each one.
    /// </summary>
    public IReadOnlyList<TRequest> RemoveAll()
    {
        lock (_gate)
        {
            var all = _paths.Values.Select(entry => entry.Request).ToArray();
            _paths.Clear();
            return all;
        }
    }
}
