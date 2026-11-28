// SPDX-License-Identifier: MIT
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace AetherNet.Transport.Android;

/// <summary>
/// Which TCP port to dial over a Wi-Fi Aware data path.
/// </summary>
/// <remarks>
/// <para>
/// Two different things get called "the port" here, and mixing them up is what kept this radio from ever carrying a
/// byte. One is a port <b>advertised through Android</b>: the side that listens can put a number in its network
/// request (<c>WifiAwareNetworkSpecifier.Builder.setPort</c>), Android carries it to the peer inside the data-path
/// negotiation, and the peer reads it back from the network it is given (<c>WifiAwareNetworkInfo.getPort</c>). Android
/// only does that on a secure data path, one set up with a passphrase or a PMK. An open request that names a port is
/// refused outright: "Port and transport protocol information can only be specified on a secure link".
/// </para>
/// <para>
/// The other is the port the application <b>listens on</b>, which both ends know because the protocol says so. That
/// needs nothing from Android. This radio's data path is open, so nothing is advertised, Android reports port 0 to the
/// side that dials, and the agreed port is the one to use. A number the peer did advertise is honoured, so a peer that
/// sets one on a secure path is still reached where it says it listens.
/// </para>
/// </remarks>
internal static class WifiAwarePort
{
    /// <summary>The highest TCP port there is.</summary>
    private const int Highest = 65535;

    /// <summary>
    /// The port to dial: the one the peer advertised, or the agreed one when it advertised none.
    /// </summary>
    /// <param name="advertised">What Android reported for the peer's port. 0 means the peer advertised nothing.</param>
    /// <param name="agreed">The port both ends listen on by agreement.</param>
    /// <param name="port">The port to dial, when there is one.</param>
    /// <param name="problem">Why there is none: the peer reported a number no TCP port can be.</param>
    /// <exception cref="ArgumentOutOfRangeException">The agreed port is not a TCP port, which is a mistake in the caller.</exception>
    public static bool TryResolve(int advertised, int agreed, out int port, [NotNullWhen(false)] out string? problem)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(agreed, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(agreed, Highest);

        if (advertised == 0)
        {
            port = agreed;
            problem = null;
            return true;
        }

        if (advertised is >= 1 and <= Highest)
        {
            port = advertised;
            problem = null;
            return true;
        }

        port = 0;
        problem = string.Create(CultureInfo.InvariantCulture,
            $"the peer's data path reported port {advertised}, which no TCP port can be (1 to {Highest})");
        return false;
    }
}
