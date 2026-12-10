// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class BroadcastLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public BroadcastLabService(global::Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewBroadcast, null);
        _menu.Told += OnTold;
    }

    public void ClearLog()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.BroadcastClearLog, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.BroadcastDispose);
    }

    public async global::System.Threading.Tasks.Task EndAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.BroadcastEnd, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public async global::System.Threading.Tasks.Task GoLiveAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.BroadcastGoLive, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.BroadcastLabService.NodeView> Nodes()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.BroadcastLabService.NodeView>>(global::AetherNetNodeService.Ipc.NodeOp.BroadcastNodes, null);
        return answer;
    }

    public async global::System.Threading.Tasks.Task PublishNextSegmentAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.BroadcastPublishNextSegment, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public void SetBandwidth(long kbps)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.BroadcastSetBandwidth, new { kbps }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.BroadcastLabService.LogLine> Snapshot()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.BroadcastLabService.LogLine>>(global::AetherNetNodeService.Ipc.NodeOp.BroadcastSnapshot, null);
        return answer;
    }

    public void Start()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.BroadcastStart, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public async global::System.Threading.Tasks.Task SubscribeAsync(string viewerName)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.BroadcastSubscribe, new { viewerName }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventBroadcast: Changed?.Invoke(); break;
        }
    }

    public record LogLine(string Who, string Color, string Text);

    public record NodeView(string Name, string Color, bool IsPublisher, bool Subscribed, int SegmentsSeen, long LastSeq);
}
