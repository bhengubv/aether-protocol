// SPDX-License-Identifier: MIT
using AetherNet.Voice;
using AetherNet.Voice.Models;

namespace AetherNetNodeService.Host;

/// <summary>
/// The other person's voice on its way to the speaker: taken off the radio at once, held in sequence for at most the
/// two hundred milliseconds the jitter buffer allows, and played from a task of its own.
/// </summary>
/// <remarks>
/// <para>
/// Every frame used to be decoded and written to the speaker on the thread that read it off the radio, and a speaker
/// write waits while the speaker's two-frame buffer is full. A link that delivers in bursts — Wi-Fi Aware, which gets
/// the air in slots — handed over a dozen frames at once, and the radio's reading then waited on the speaker for each
/// of them, with the pictures and the call's control behind them on the same connection. The far phone's sends backed
/// up behind that, and after a stall every frame of the backlog was played, seconds late: both phones read from the
/// link at exactly fifty frames a second, the speed of the speaker (PixieDust and AngelDust, 2026-12-12).
/// </para>
/// <para>
/// So the radio's thread only hands the frame over and returns. What waits on the speaker is this, and while it waits
/// the jitter buffer keeps the newest two hundred milliseconds and lets older speech go: speech that late is no use to
/// the person listening.
/// </para>
/// </remarks>
internal sealed class VoicePlayout : IAsyncDisposable
{
    /// <summary>How often the player looks for a frame when none has arrived to wake it.</summary>
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(20);

    private readonly JitterBuffer _buffer;
    private readonly Func<VoiceFrame, short[]?> _decode;
    private readonly Action<short[]> _play;
    private readonly SemaphoreSlim _arrived = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Task _player;
    private long _taken;
    private long _popped;
    private long _played;
    private int _disposed;

    /// <param name="decode">Turns a frame into samples; null or empty plays nothing.</param>
    /// <param name="play">Puts samples out of the speaker. May wait while the speaker is full: it runs here, not on the radio's thread.</param>
    /// <param name="targetMs">How much is held before the first frame plays.</param>
    /// <param name="maxMs">The most that is ever held; older speech goes.</param>
    public VoicePlayout(
        Func<VoiceFrame, short[]?> decode,
        Action<short[]> play,
        int targetMs = AetherNet.Constants.ProtocolConstants.JitterBufferTargetMs,
        int maxMs = AetherNet.Constants.ProtocolConstants.JitterBufferMaxMs)
    {
        _decode = decode ?? throw new ArgumentNullException(nameof(decode));
        _play = play ?? throw new ArgumentNullException(nameof(play));
        _buffer = new JitterBuffer(targetMs, maxMs);
        _player = Task.Run(PlayAsync);
    }

    /// <summary>Frames taken off the radio.</summary>
    public long Taken
    {
        get { lock (_gate) return _taken; }
    }

    /// <summary>Frames played.</summary>
    public long Played => Interlocked.Read(ref _played);

    /// <summary>
    /// Frames let go without ever reaching the speaker: older than the two hundred milliseconds held, or arriving after a
    /// newer one had already played.
    /// </summary>
    public long LetGo
    {
        get { lock (_gate) return _taken - _popped - _buffer.Count; }
    }

    /// <summary>Take a frame off the radio. Never waits on the speaker.</summary>
    public void Push(VoiceFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (Volatile.Read(ref _disposed) != 0) return;

        lock (_gate)
        {
            _buffer.Push(frame);
            _taken++;
        }

        try { _arrived.Release(); }
        catch (SemaphoreFullException) { /* already woken */ }
        catch (ObjectDisposedException) { /* the call ended under it */ }
    }

    private VoiceFrame? Next()
    {
        lock (_gate)
        {
            var frame = _buffer.Pop();
            if (frame is not null) _popped++;
            return frame;
        }
    }

    private async Task PlayAsync()
    {
        var stop = _stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try { await _arrived.WaitAsync(Idle, stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            while (!stop.IsCancellationRequested && Next() is { } frame)
            {
                short[]? samples;
                try { samples = _decode(frame); }
                catch (Exception) { continue; }   // one bad frame is a moment of silence, not the end of the call
                if (samples is not { Length: > 0 }) continue;

                try { _play(samples); }           // waits while the speaker is full: here, never on the radio's thread
                catch (Exception) { /* the speaker is going away with the call */ }

                Interlocked.Increment(ref _played);
            }
        }
    }

    /// <summary>Stop playing and let the player finish what it is in the middle of.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _stop.Cancel(); } catch (ObjectDisposedException) { /* already stopped */ }
        try { await _player.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception) { /* a speaker wedged in a write must not hold up the end of a call */ }

        lock (_gate) _buffer.Clear();
    }
}
