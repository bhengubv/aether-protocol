// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class VicinityLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public VicinityLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewVicinityLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab);
    }

    public async global::System.Threading.Tasks.Task AddVouchAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabAddVouch, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabDispose);
    }

    public async global::System.Threading.Tasks.Task ReportDefectionAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabReportDefection, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.VicinityLabService.LogLine> Snapshot()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.VicinityLabService.LogLine>>(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabSnapshot, null);
        return answer;
    }

    public void Start()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabStart, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab);
    }

    public async global::System.Threading.Tasks.Task TamperAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabTamper, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab);
    }

    public async global::System.Threading.Tasks.Task VouchOverMeshAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.VicinityLabVouchOverMesh, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventVicinityLab: Changed?.Invoke(); break;
        }
    }

    public record LogLine(string Text, bool Emphasis);
}
