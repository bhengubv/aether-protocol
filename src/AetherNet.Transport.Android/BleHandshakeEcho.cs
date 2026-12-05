// SPDX-License-Identifier: MIT

namespace AetherNet.Transport.Android;

/// <summary>
/// What a Bluetooth link does with a handshake frame: whether it is news — a link to announce — and whether to answer it.
/// </summary>
/// <remarks>
/// <para>
/// A handshake carries the peer's rotating address. Every one used to be announced as a new link, and every one that
/// came in on this phone's GATT server was answered with this phone's own. Two phones linked both ways at once — each a
/// central to the other's server — send that answer out on their own central connection, so it lands on the other's
/// server as a new handshake, which it answers in turn: an echo, for ever. AngelDust and PixieDust, 5 December, from
/// 11:47:52: five a second for 69 minutes, each one announced to the mesh — the hello, the held-message flush, the
/// store-and-forward sweep — until AngelDust's AetherNetService ran out of memory at 12:56:52 and was aborted.
/// </para>
/// <para>
/// Only news is announced and answered: the first handshake of a link, or a peer's new rotating address. The same address
/// again, on a link already up, is the echo, and goes no further. A link lost and made again is news again
/// (<c>AndroidBleTransportService</c> forgets the address when the link goes).
/// </para>
/// </remarks>
public static class BleHandshakeEcho
{
    /// <summary>What to do with a handshake that arrived.</summary>
    /// <param name="linked">Whether this link was already up.</param>
    /// <param name="knownAddress">The peer's rotating address as this link last heard it; null when none.</param>
    /// <param name="address">The address this handshake carries.</param>
    /// <param name="cameFromACentral">Whether it came in on this phone's GATT server — from a central, which waits for an answer.</param>
    /// <returns>Whether to announce the link, and whether to answer with this phone's own handshake.</returns>
    public static (bool Announce, bool Answer) Decide(bool linked, string? knownAddress, string address, bool cameFromACentral)
    {
        var news = !linked || !string.Equals(knownAddress, address, StringComparison.Ordinal);
        return (news, news && cameFromACentral);
    }
}
