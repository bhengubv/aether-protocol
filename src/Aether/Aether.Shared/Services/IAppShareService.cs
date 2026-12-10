// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services;

/// <summary>
/// Handing this app to someone nearby. Whether it can, its size and why not are the app's state,
/// <c>Aether.Shared.State.Said.AppShareState</c>, which screens read and redraw from.
/// </summary>
public interface IAppShareService
{
}

/// <summary>The IAppShareService AetherNetService answers, through its menu.</summary>
public sealed class AppShareServiceFromService : IAppShareService
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    public AppShareServiceFromService(global::Aether.Shared.Cache.ServiceMenu menu)
    {
        _menu = menu;
    }

}
