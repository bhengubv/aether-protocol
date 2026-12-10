// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class PoLLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public PoLLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewPoLLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventPoLLab);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.PoLLabService.LogLine> Log()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.PoLLabService.LogLine>>(global::AetherNetNodeService.Ipc.NodeOp.PoLLabLog, null);
        return answer;
    }

    public void SetSelfVouch(bool on)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PoLLabSetSelfVouch, new { on }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPoLLab);
    }

    public void Start()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PoLLabStart, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPoLLab);
    }

    public void Toggle(string name)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PoLLabToggle, new { name }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPoLLab);
    }

    public void ToggleTamper(string name)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.PoLLabToggleTamper, new { name }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventPoLLab);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventPoLLab: Changed?.Invoke(); break;
        }
    }

    public record LogLine(string Text);

    public record WitnessRow(string Name, double Weight, bool Known, bool Collected, bool Tampered, bool? Verified, bool Counted, string Badge, string Note);
}
