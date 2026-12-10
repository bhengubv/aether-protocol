// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class EridLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public EridLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewEridLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventEridLab);
    }

    public void Back()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.EridLabBack, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventEridLab);
    }

    public void Forward()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.EridLabForward, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventEridLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventEridLab: Changed?.Invoke(); break;
        }
    }

    public record Window(long Epoch, string Erid, bool IsNow);
}
