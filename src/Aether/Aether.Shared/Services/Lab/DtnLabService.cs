// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class DtnLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public DtnLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewDtnLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DtnLabDispose);
    }

    public async global::System.Threading.Tasks.Task ExpireAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.DtnLabExpire, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab);
    }

    public async global::System.Threading.Tasks.Task LeaveMessageAsync(string message)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.DtnLabLeaveMessage, new { message }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.DtnLabService.LogLine> Log()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.DtnLabService.LogLine>>(global::AetherNetNodeService.Ipc.NodeOp.DtnLabLog, null);
        return answer;
    }

    public async global::System.Threading.Tasks.Task RecipientReturnsAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.DtnLabRecipientReturns, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab);
    }

    public async global::System.Threading.Tasks.Task ReplicateAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.DtnLabReplicate, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab);
    }

    public void Start()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.DtnLabStart, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventDtnLab: Changed?.Invoke(); break;
        }
    }

    public record HeldBundle(string Id8, string Status, string Text);

    public record LogLine(string Text, bool Strong);

    public record NodeView(string Name, bool Online, global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.DtnLabService.HeldBundle> Held);
}
