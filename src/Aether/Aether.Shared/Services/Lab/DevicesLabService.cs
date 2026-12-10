// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class DevicesLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public DevicesLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewDevicesLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    public void ForgeLink()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DevicesLabForgeLink, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    public void ForgeRevoke()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DevicesLabForgeRevoke, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    public void Link()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DevicesLabLink, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    public void Reconcile()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DevicesLabReconcile, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    public void Reset()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DevicesLabReset, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    public void Revoke()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DevicesLabRevoke, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventDevicesLab: Changed?.Invoke(); break;
        }
    }

    public enum DeviceState
    {
        Unlinked = 0,
        Linked = 1,
        Revoked = 2,
    }

    public record DeviceView(string Name, global::Aether.Shared.Services.Lab.DevicesLabService.DeviceState State);
}
