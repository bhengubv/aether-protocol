// SPDX-License-Identifier: MIT

namespace AetherNet.Mesh;

/// <summary>What happened, in the order a phone's links are made and lost.</summary>
public enum LinkMomentKind
{
    /// <summary>AetherNetService started.</summary>
    Started = 0,

    /// <summary>AetherNet was unlocked, and its radios could start.</summary>
    Unlocked = 1,

    /// <summary>A radio was brought up to look for other phones.</summary>
    RadioUp = 2,

    /// <summary>A radio was not brought up, and why.</summary>
    RadioDown = 3,

    /// <summary>A radio linked with another phone.</summary>
    Linked = 4,

    /// <summary>A radio's link with another phone ended.</summary>
    Unlinked = 5,

    /// <summary>A person became reachable: the first link with them, on any radio.</summary>
    Here = 6,

    /// <summary>A person stopped being reachable: the last link with them ended.</summary>
    Gone = 7,
}

/// <summary>
/// One moment in how this phone reaches others: when, what, on which radio, with whom, and for an end how long it lasted
/// and the last word before it went.
/// </summary>
/// <remarks>
/// Kept so that whether two phones reach each other is a time and a reason rather than a guess made from a log that
/// rotates within minutes (PixieDust and AngelDust, 2026-12-10). Presence comes from links: there is no person here without
/// one.
/// </remarks>
/// <param name="At">When it happened.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Radio">The radio, for a radio or a link moment.</param>
/// <param name="Peer">The person, when the mesh knows who is at the address; the address the radio names otherwise.</param>
/// <param name="Lasted">For an end, how long it had lasted.</param>
/// <param name="Why">For an end or a radio not brought up, the reason: the radio's last word before it went.</param>
public sealed record LinkMoment(
    DateTimeOffset At,
    LinkMomentKind Kind,
    string? Radio = null,
    string? Peer = null,
    TimeSpan? Lasted = null,
    string? Why = null);

/// <summary>A person this phone reaches right now: since when, and over which radios.</summary>
/// <param name="Peer">The person, or the address while the mesh does not know who is at it yet.</param>
/// <param name="Since">When the first link with them started.</param>
/// <param name="Radios">The radios linked with them now.</param>
public sealed record PersonHere(string Peer, DateTimeOffset Since, IReadOnlyList<string> Radios);
