// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class DiagnosticsLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public DiagnosticsLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewDiagnostics, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics);
    }

    public string ChallengeIn
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetDiagnosticsChallengeIn, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics); }
    }
    public string ExpectTag
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetDiagnosticsExpectTag, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics); }
    }
    public string PeerTag
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetDiagnosticsPeerTag, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics); }
    }
    public string ProofIn
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetDiagnosticsProofIn, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics); }
    }

    public void Derive()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DiagnosticsDerive, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics);
    }

    public void Issue()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DiagnosticsIssue, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics);
    }

    public async global::System.Threading.Tasks.Task Prove()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.DiagnosticsProve, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics);
    }

    public void Verify()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DiagnosticsVerify, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventDiagnostics: Changed?.Invoke(); break;
        }
    }
}
