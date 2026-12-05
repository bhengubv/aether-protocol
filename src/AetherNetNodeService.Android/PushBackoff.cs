// SPDX-License-Identifier: MIT
using System;
using System.Threading;

namespace AetherNetNodeService.Android;

/// <summary>
/// When to try an app's callback again after a push to it failed.
/// </summary>
/// <remarks>
/// <para>
/// An app bound to AetherNetService that Android has frozen in the background takes no pushes: every one fails, and
/// every failure is a Java exception. On AngelDust the service pushed about 160 a minute into a frozen TxtMe, and the
/// service was aborted every two to three hours (2026-12-02: 18:11, 21:17 and 23:48).
/// </para>
/// <para>
/// The pushes are lost either way. Once one fails the app is left alone for <see cref="FirstWait"/>, and for twice as
/// long after each push that fails again, up to <see cref="LongestWait"/>: leaving it alone for a fixed five seconds
/// still failed a push every twelve seconds into an app frozen for hours (PixieDust, 2026-12-03). The app being
/// awake again ends the wait at once: a push that gets through, or the app calling AetherNetService
/// (<see cref="Woke"/>), which a frozen app cannot do.
/// </para>
/// </remarks>
internal sealed class PushBackoff
{
    /// <summary>How long a failed app is left alone after its first failed push.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(5);

    /// <summary>The longest a failed app is left alone before it is tried again.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private long _retryAt = long.MinValue;
    private int _failures;

    /// <summary>Whether a push may be tried at <paramref name="nowMs"/> (a monotonic clock, in milliseconds).</summary>
    public bool MayTry(long nowMs) => nowMs >= Volatile.Read(ref _retryAt);

    /// <summary>A push failed at <paramref name="nowMs"/>: leave the app alone, twice as long as last time.</summary>
    public void Failed(long nowMs)
    {
        var failures = Interlocked.Increment(ref _failures);
        Volatile.Write(ref _retryAt, nowMs + (long)WaitAfter(failures).TotalMilliseconds);
    }

    /// <summary>A push got through: every push is tried again.</summary>
    public void Delivered() => Reset();

    /// <summary>The app called AetherNetService, so it is awake: every push is tried again.</summary>
    public void Woke() => Reset();

    /// <summary>How long an app is left alone after this many failed pushes in a row.</summary>
    public static TimeSpan WaitAfter(int failures)
        => failures <= 0 ? TimeSpan.Zero
            : TimeSpan.FromTicks(Math.Min(FirstWait.Ticks << Math.Min(failures - 1, 20), LongestWait.Ticks));

    private void Reset()
    {
        Volatile.Write(ref _failures, 0);
        Volatile.Write(ref _retryAt, long.MinValue);
    }
}
