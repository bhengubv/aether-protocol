// SPDX-License-Identifier: MIT
namespace AetherNet.Transport.Android;

/// <summary>
/// Whether this phone is attached to the Wi-Fi Aware cluster, attaching, or neither, and which attach a late answer
/// belongs to.
/// </summary>
/// <remarks>
/// <para>
/// The mesh asks a radio that is not linked to link, again and again, and asks every radio to meet each new person
/// whether it is linked or not. Each of those calls attached afresh: another session, another publish, another
/// subscribe, none of them ever closed. Now one attach is allowed at a time, and the calls in between learn that it is
/// already under way.
/// </para>
/// <para>
/// Every attach gets a number. Android answers on its own schedule, so the answer to an attach that was stopped since
/// can arrive after the next one has begun. The number tells them apart, and the stale answer is turned away instead of
/// being kept alongside the new session.
/// </para>
/// </remarks>
internal sealed class WifiAwareAttachGate
{
    private readonly object _gate = new();
    private int _attempt;
    private State _state;

    private enum State { Idle, Attaching, Attached }

    /// <summary>Whether an attach is under way or done.</summary>
    public bool IsUp
    {
        get { lock (_gate) return _state != State.Idle; }
    }

    /// <summary>
    /// Start an attach, unless one is under way or done.
    /// </summary>
    /// <param name="attempt">The number this attach's answers will carry.</param>
    /// <returns>False when an attach is already under way or done. The caller does not attach again.</returns>
    public bool TryBegin(out int attempt)
    {
        lock (_gate)
        {
            if (_state != State.Idle)
            {
                attempt = _attempt;
                return false;
            }

            _state = State.Attaching;
            attempt = ++_attempt;
            return true;
        }
    }

    /// <summary>
    /// Android attached.
    /// </summary>
    /// <returns>False when the answer is stale. The caller then closes the session it was handed.</returns>
    public bool Attached(int attempt)
    {
        lock (_gate)
        {
            if (attempt != _attempt || _state != State.Attaching) return false;

            _state = State.Attached;
            return true;
        }
    }

    /// <summary>
    /// Android refused the attach, or it could not be asked. The next link attaches again.
    /// </summary>
    /// <returns>False when the answer is stale and changes nothing.</returns>
    public bool Failed(int attempt)
    {
        lock (_gate)
        {
            if (attempt != _attempt || _state != State.Attaching) return false;

            _state = State.Idle;
            return true;
        }
    }

    /// <summary>Whether an answer carrying this number belongs to the attach that is under way or done.</summary>
    public bool IsCurrent(int attempt)
    {
        lock (_gate) return attempt == _attempt && _state != State.Idle;
    }

    /// <summary>
    /// The session has been left. Every answer from before is now stale, and the next link attaches again.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _attempt++;
            _state = State.Idle;
        }
    }
}
