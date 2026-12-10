// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class FmhyLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public FmhyLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewFmhy, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventFmhy);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.FmhyDispose);
    }

    public void Filter(string? category)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.FmhyFilter, new { category }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFmhy);
    }

    public void LoadSeed()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.FmhyLoadSeed, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFmhy);
    }

    public async global::System.Threading.Tasks.Task PropagateToOfflineAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.FmhyPropagateToOffline, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFmhy);
    }

    public async global::System.Threading.Tasks.Task SyncOnlineAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.FmhySyncOnline, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFmhy);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventFmhy: Changed?.Invoke(); break;
        }
    }

    public record LogLine(string Who, string Text);
}
