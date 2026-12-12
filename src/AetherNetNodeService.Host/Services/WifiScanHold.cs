// SPDX-License-Identifier: MIT

namespace AetherNetNodeService.Host;

/// <summary>
/// Whether anything live needs this phone's Wi-Fi radio to stay on its channels, so a scan that can wait does.
///
/// <para>
/// A Wi-Fi scan takes the radio off its channels for about nine seconds on these phones (39 channels), and a Wi-Fi Aware
/// link on it drops from 18 of its 32 slots to 4 for all of that time: about 0.7 KB/s out and nothing in. Aether Aware
/// asked for one every 30 seconds on both phones, out of step, so a video call over Wi-Fi Aware alone was choked for
/// two thirds of its length — speech dropped in both directions and the camera went off within five seconds
/// (PixieDust and AngelDust, 2026-12-12).
/// </para>
///
/// <para>
/// The radio is shared and belongs to nobody. Whatever is using it for something live takes a hold; whatever scans for
/// its own sake asks <see cref="IsHeld"/> first and waits; when the last hold is let go, the scans carry on.
/// </para>
/// </summary>
public sealed class WifiScanHold
{
    private readonly object _gate = new();
    private readonly Dictionary<long, string> _holds = new();
    private long _next;

    /// <summary>Whether anything holds the radio now.</summary>
    public bool IsHeld
    {
        get { lock (_gate) return _holds.Count > 0; }
    }

    /// <summary>What holds it, for a line that says why a scan waited; null when nothing does.</summary>
    public string? HeldFor
    {
        get
        {
            lock (_gate)
                return _holds.Count == 0 ? null : string.Join(", ", _holds.Values.Distinct(StringComparer.Ordinal));
        }
    }

    /// <summary>Hold the radio for <paramref name="forWhat"/> until the returned hold is disposed; disposing it twice lets go once.</summary>
    public IDisposable Hold(string forWhat)
    {
        ArgumentException.ThrowIfNullOrEmpty(forWhat);

        lock (_gate)
        {
            var id = ++_next;
            _holds[id] = forWhat;
            return new Claim(this, id);
        }
    }

    private void LetGo(long id)
    {
        lock (_gate) _holds.Remove(id);
    }

    private sealed class Claim(WifiScanHold owner, long id) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.LetGo(id);
        }
    }

    /// <summary>
    /// One user's hold, taken while its state says so and let go when it stops: a call holds the radio for as long as
    /// there is a call. Safe from any thread, and setting the same state twice changes nothing.
    /// </summary>
    public sealed class Holder(WifiScanHold owner, string forWhat)
    {
        private readonly object _gate = new();
        private IDisposable? _held;

        /// <summary>Whether this user holds the radio now.</summary>
        public bool Holding
        {
            get { lock (_gate) return _held is not null; }
        }

        /// <summary>Hold the radio, or let it go.</summary>
        public void Set(bool hold)
        {
            lock (_gate)
            {
                if (hold) _held ??= owner.Hold(forWhat);
                else
                {
                    _held?.Dispose();
                    _held = null;
                }
            }
        }
    }
}
