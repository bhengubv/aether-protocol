// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;

namespace AetherNet.Transport.Android;

/// <summary>
/// The one retry due for each data path. A path found again while a retry was due started a second chain of retries
/// beside the first, and both ran to the end (PixieDust, 2026-12-12). One chain per path now: the retry scheduled last.
/// </summary>
internal sealed class WifiAwareRetriesDue
{
    private readonly ConcurrentDictionary<string, long> _due = new(StringComparer.Ordinal);
    private long _scheduled;

    /// <summary>Schedule a retry for this path in place of any due already; what it returns is that retry's ticket.</summary>
    public long Schedule(string path)
    {
        var ticket = Interlocked.Increment(ref _scheduled);
        _due[path] = ticket;
        return ticket;
    }

    /// <summary>Whether a retry is due for this path, so a fresh ask leaves the asking to it.</summary>
    public bool IsDue(string path) => _due.ContainsKey(path);

    /// <summary>The retry holding this ticket, at its time: true only while it is still the one due for its path.</summary>
    public bool TryTake(string path, long ticket) => _due.TryRemove(new KeyValuePair<string, long>(path, ticket));

    /// <summary>Every retry due, forgotten, as the radio goes down.</summary>
    public void Clear() => _due.Clear();
}
