// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class SiteIdentityLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public SiteIdentityLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewSiteIdentityLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventSiteIdentityLab);
    }

    public string NewSite
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetSiteIdentityLabNewSite, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSiteIdentityLab); }
    }

    public async global::System.Threading.Tasks.Task AddRandom()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SiteIdentityLabAddRandom, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSiteIdentityLab);
    }

    public async global::System.Threading.Tasks.Task AddTyped()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SiteIdentityLabAddTyped, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSiteIdentityLab);
    }

    public async global::System.Threading.Tasks.Task RevisitAll()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SiteIdentityLabRevisitAll, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSiteIdentityLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventSiteIdentityLab: Changed?.Invoke(); break;
        }
    }

    public record SiteView(string Name, string SiteTag, string Pseudonym, bool Recognised);
}
