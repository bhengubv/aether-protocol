// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services;

public sealed class GroupCallService
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    public GroupCallService(global::Aether.Shared.Cache.ServiceMenu menu)
    {
        _menu = menu;
        _menu.Told += OnTold;
    }

    public async global::System.Threading.Tasks.Task DeclineAsync(global::System.Threading.CancellationToken cancellationToken = default)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.GroupCallDecline, null, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupCall);
    }

    public async global::System.Threading.Tasks.Task<bool> JoinAsync(global::System.Threading.CancellationToken cancellationToken = default)
    {
        var answer = await _menu.CallAsync<bool>(global::AetherNetNodeService.Ipc.NodeOp.GroupCallJoin, null, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupCall);
        return answer;
    }

    public async global::System.Threading.Tasks.Task LeaveAsync(global::System.Threading.CancellationToken cancellationToken = default)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.GroupCallLeave, null, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupCall);
    }

    public async global::System.Threading.Tasks.Task<bool> SetCameraAsync(bool on, global::System.Threading.CancellationToken cancellationToken = default)
    {
        var answer = await _menu.CallAsync<bool>(global::AetherNetNodeService.Ipc.NodeOp.GroupCallSetCamera, new { on }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupCall);
        return answer;
    }

    public async global::System.Threading.Tasks.Task<bool> StartAsync(string groupId, global::System.Threading.CancellationToken cancellationToken = default)
    {
        var answer = await _menu.CallAsync<bool>(global::AetherNetNodeService.Ipc.NodeOp.GroupCallStart, new { groupId }, cancellationToken: cancellationToken); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupCall);
        return answer;
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventGroupCall: Changed?.Invoke(); break;
        }
    }
}
