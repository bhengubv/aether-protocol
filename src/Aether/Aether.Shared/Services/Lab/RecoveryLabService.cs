// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class RecoveryLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public RecoveryLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewRecoveryLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab);
    }

    public string Entered
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetRecoveryLabEntered, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab); }
    }

    public void CorruptOne()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.RecoveryLabCorruptOne, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab);
    }

    public void Generate()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.RecoveryLabGenerate, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab);
    }

    public void Recover()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.RecoveryLabRecover, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab);
    }

    public void ResetPhrase()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.RecoveryLabResetPhrase, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventRecoveryLab: Changed?.Invoke(); break;
        }
    }
}
