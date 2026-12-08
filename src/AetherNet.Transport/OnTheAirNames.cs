// SPDX-License-Identifier: MIT
namespace AetherNet.Transport;

/// <summary>
/// The names a node is found by on the air, by its own kind and nobody else. One place, so none of them can say whose
/// software a phone runs without a test noticing: a network that can pick out the people running it can cut them off.
/// </summary>
public static class OnTheAirNames
{
    /// <summary>The first word of a node's announcement on a local network, and how a node knows another's.</summary>
    public const string WifiAnnouncement = "XQ7F3KWIFI1";

    /// <summary>The service a node publishes, and looks for, over Wi-Fi Aware.</summary>
    public const string WifiAwareService = "xq7f3k";

    /// <summary>The service instance a node advertises, and looks for, over Wi-Fi Direct.</summary>
    public const string WifiDirectInstance = "xq7f3k";
}
