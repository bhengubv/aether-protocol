// SPDX-License-Identifier: MIT
namespace AetherNetService;

/// <summary>
/// What the person confirmed on AetherNetService's own prompt — the phone's PIN, pattern, password, fingerprint or
/// face, put up by AetherNetService itself — a moment ago, and for what. A confirmation is for one thing, lasts a
/// minute, and is used once: the 24 recovery words are handed out only right after the person confirmed it is them to
/// see them, whichever app asks.
/// </summary>
/// <remarks>
/// The check is AetherNetService's, not the asking app's: an app that skipped its own prompt, or never had one, gets
/// "confirm it's you first", and the only way past is the phone's own prompt, which only the owner passes.
/// </remarks>
internal sealed class OwnerConfirmations
{
    /// <summary>How long a confirmation waits to be used.</summary>
    public static readonly TimeSpan Lasts = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _confirmed = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _now;

    public OwnerConfirmations(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.UtcNow);

    /// <summary>The person confirmed it is them, on AetherNetService's own prompt, for <paramref name="purpose"/>.</summary>
    public void Confirmed(string purpose)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        lock (_gate) _confirmed[purpose] = _now();
    }

    /// <summary>
    /// Whether the person confirmed <paramref name="purpose"/> within the last minute — and if so, the confirmation is
    /// used up.
    /// </summary>
    public bool Take(string purpose)
    {
        lock (_gate)
        {
            if (!_confirmed.Remove(purpose, out var at)) return false;
            var age = _now() - at;
            return age >= TimeSpan.Zero && age <= Lasts;
        }
    }
}
