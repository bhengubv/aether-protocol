// SPDX-License-Identifier: MIT

namespace AetherNet.Mesh;

/// <summary>
/// One link starting or ending: when, on which radio, with whom, and for an end, how long it lasted and the radio's last
/// word before it went.
/// </summary>
/// <remarks>
/// Kept so that when two phones do or do not reach each other, the answer is a time and a reason rather than a guess made
/// from a log that rotates within minutes (PixieDust and AngelDust, 2026-12-10).
/// </remarks>
/// <param name="At">When the mesh saw it.</param>
/// <param name="Radio">The radio the link was on.</param>
/// <param name="Peer">The person, when the mesh knows who is at the address; the address the radio names otherwise.</param>
/// <param name="Up">True for a link that started; false for one that ended.</param>
/// <param name="Lasted">For an end, how long the link had been up.</param>
/// <param name="Why">For an end, the radio's last word before it went; null when it had said nothing.</param>
public sealed record LinkChange(
    DateTimeOffset At,
    string Radio,
    string Peer,
    bool Up,
    TimeSpan? Lasted = null,
    string? Why = null);
