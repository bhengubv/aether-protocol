// SPDX-License-Identifier: MIT
namespace AetherNet.Transport.Android;

/// <summary>
/// When to ask again for a Wi-Fi Aware data path that failed or went away, and when to stop asking.
/// </summary>
/// <remarks>
/// Bounded on purpose. A peer that has walked away fails every time, and asking for ever would keep the radio busy for
/// nothing. Once the retries are spent, a peer is asked for again when it is found again or the mesh next brings the
/// radio up.
/// </remarks>
internal static class WifiAwareRetry
{
    /// <summary>
    /// How long a link must have lasted for its loss to count as a disconnection rather than one more failure to
    /// connect. Past it, the retries start again from the first.
    /// </summary>
    public static readonly TimeSpan StableLink = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long to wait before a retry, or null once the retries are spent.
    /// </summary>
    /// <param name="retry">Which retry this is, counting from 1.</param>
    public static TimeSpan? Delay(int retry)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retry, 1);

        return retry switch
        {
            1 => TimeSpan.FromSeconds(3),
            2 => TimeSpan.FromSeconds(10),
            3 => TimeSpan.FromSeconds(30),
            _ => null,
        };
    }

    /// <summary>
    /// Which retry follows the loss of a path.
    /// </summary>
    /// <param name="retries">How many retries led to the path that was lost: 0 for the first one asked for.</param>
    /// <param name="linkedFor">How long its link lasted, or null if it never linked.</param>
    /// <returns>
    /// The first retry again after a link that lasted, since that is a disconnection to recover from. One more
    /// otherwise, so a peer that links and drops at once cannot keep the retries going for ever.
    /// </returns>
    public static int Next(int retries, TimeSpan? linkedFor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(retries);
        return linkedFor >= StableLink ? 1 : retries + 1;
    }
}
