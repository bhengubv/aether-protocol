// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services;

public sealed class WarmUpService
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    public WarmUpService(global::Aether.Shared.Cache.ServiceMenu menu)
    {
        _menu = menu;
        _menu.Told += OnTold;
    }

    public async global::System.Threading.Tasks.Task WarmAsync(global::System.Threading.CancellationToken cancellationToken = default)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.WarmUpWarm, null, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventWarmUp);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventWarmUp: Changed?.Invoke(); break;
        }
    }
}

public record WarmStep(string Key, string Title, bool MayContinue = false)
{
    public global::Aether.Shared.Services.WarmState State { get; init; }
    public string? Detail { get; init; }
}

public enum WarmState
{
    Waiting = 0,
    Working = 1,
    Ready = 2,
    Absent = 3,
    Failed = 4,
    Continuing = 5,
}
