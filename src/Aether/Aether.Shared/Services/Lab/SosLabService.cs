// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class SosLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public SosLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewSosLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventSosLab);
    }

    public async global::System.Threading.Tasks.Task BroadcastNearbyAsync(string message)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SosLabBroadcastNearby, new { message }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSosLab);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SosLabDispose);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SosLabService.LogLine> Log()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SosLabService.LogLine>>(global::AetherNetNodeService.Ipc.NodeOp.SosLabLog, null);
        return answer;
    }

    public async global::System.Threading.Tasks.Task MarkSafeAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SosLabMarkSafe, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSosLab);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SosLabService.NodeView> Nodes()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SosLabService.NodeView>>(global::AetherNetNodeService.Ipc.NodeOp.SosLabNodes, null);
        return answer;
    }

    public async global::System.Threading.Tasks.Task RateLimitAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SosLabRateLimit, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSosLab);
    }

    public void Start()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SosLabStart, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSosLab);
    }

    public async global::System.Threading.Tasks.Task StartCheckInAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.SosLabStartCheckIn, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventSosLab);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventSosLab: Changed?.Invoke(); break;
        }
    }

    public record EscalationRow(string Scenario, string Decision, bool Result);

    public record LogLine(string Text, bool Strong);

    public record NodeView(string Name, bool IsOrigin, bool Heard);
}
