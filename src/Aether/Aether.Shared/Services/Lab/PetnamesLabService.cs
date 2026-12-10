// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class PetnamesLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public PetnamesLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewPetnamesLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab);
    }

    public string FormName
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetPetnamesLabFormName, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab); }
    }
    public string FormTag
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetPetnamesLabFormTag, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab); }
    }
    public string ResolveName
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetPetnamesLabResolveName, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab); }
    }

    public void Gossip()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PetnamesLabGossip, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab);
    }

    public void Pin()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PetnamesLabPin, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab);
    }

    public void ProposeAsPeer()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PetnamesLabProposeAsPeer, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab);
    }

    public void Reject(string tag)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PetnamesLabReject, new { tag }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab);
    }

    public void Resolve()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PetnamesLabResolve, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventPetnamesLab: Changed?.Invoke(); break;
        }
    }

    public record Binding(string Tag, string Name, bool Pinned, string Badge);

    public record Registry(global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.PetnamesLabService.Binding> All);
}
