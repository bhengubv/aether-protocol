// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class PanicLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public PanicLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewPanicLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab);
    }

    public string DuressPin
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetPanicLabDuressPin, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab); }
    }
    public string UnlockPin
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetPanicLabUnlockPin, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab); }
    }

    public void Arm()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PanicLabArm, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab);
    }

    public void Reset()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PanicLabReset, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab);
    }

    public void Unlock()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PanicLabUnlock, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventPanicLab: Changed?.Invoke(); break;
        }
    }

    public record EntryView(string Name, bool Alive, string Preview);
}
