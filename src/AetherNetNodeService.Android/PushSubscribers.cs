// SPDX-License-Identifier: MIT
using System.Collections.Generic;
using System.Threading;

namespace AetherNetNodeService.Android;

/// <summary>A process that called AetherNetService, as the binder names it: its app's user id, and its own process id.</summary>
internal readonly record struct PushCaller(int Uid, int Pid);

/// <summary>
/// Who AetherNetService's pushes go to: every app process that subscribed, each with a subscription of its own.
/// </summary>
/// <remarks>
/// <para>
/// Every app binds AetherNetService with the same intent, so Android hands all of them the same binder, and the binder
/// held one subscription. Whichever app subscribed last took the pushes from the app before it: with Aether open, TxtMe
/// was told nothing. When that app died its callback stayed, and any other app's call counted as it waking up, which
/// ended the wait after a failed push (<see cref="PushBackoff"/>) every time. On AngelDust (2026-12-04) the service pushed
/// into a dead app about twice a second for three and a half hours, and then aborted on one of the threads doing it.
/// </para>
/// <para>
/// Here each process keeps its own: subscribing again replaces its own, its calls wake its own pushes, and its death
/// drops its own. A process rather than an app, because Android freezes and ends an app's processes one at a time.
/// </para>
/// </remarks>
internal sealed class PushSubscribers<T> where T : class
{
    private readonly Dictionary<PushCaller, T> _byCaller = [];
    private readonly Lock _gate = new();

    /// <summary>How many processes are subscribed.</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _byCaller.Count;
        }
    }

    /// <summary>The subscription <paramref name="caller"/> holds, or null.</summary>
    public T? Of(PushCaller caller)
    {
        lock (_gate) return _byCaller.GetValueOrDefault(caller);
    }

    /// <summary>
    /// <paramref name="caller"/> subscribed. Returns the subscription of its own that this one replaces, if it held one;
    /// every other process's stays as it was.
    /// </summary>
    public T? Add(PushCaller caller, T subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        lock (_gate)
        {
            _byCaller.Remove(caller, out var replaced);
            _byCaller[caller] = subscription;
            return replaced;
        }
    }

    /// <summary><paramref name="caller"/> unsubscribed. Returns the subscription it held, if it held one.</summary>
    public T? Remove(PushCaller caller)
    {
        lock (_gate) return _byCaller.Remove(caller, out var removed) ? removed : null;
    }

    /// <summary>
    /// The process behind <paramref name="subscription"/> has gone. Drops it, unless <paramref name="caller"/> has
    /// subscribed again since: then the newer subscription stays. Whether it was dropped.
    /// </summary>
    public bool Remove(PushCaller caller, T subscription)
    {
        lock (_gate)
        {
            return _byCaller.TryGetValue(caller, out var held) && ReferenceEquals(held, subscription) && _byCaller.Remove(caller);
        }
    }
}
