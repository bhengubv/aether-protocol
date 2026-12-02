// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Data;

public static class SetupKeys
{
    public const string AetherNet = "setup.aethernet";
    public const string Complete = "setup.complete";
    public const string GatewayEnabled = "setup.gateway";
    public const string Theme = "appearance.theme";

    /// <summary>Set once Aether has had AetherNetService put up the phone's prompts for everything it needs.</summary>
    public const string AskedForEverything = "setup.asked-everything";
}
