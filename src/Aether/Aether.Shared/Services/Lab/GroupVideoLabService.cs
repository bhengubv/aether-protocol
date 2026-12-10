// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class GroupVideoLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public GroupVideoLabService(global::Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory = null)
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewGroupVideo, null);
        _menu.Told += OnTold;
    }

    public async global::System.Threading.Tasks.Task AdmitNextAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoAdmitNext, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo);
    }

    public void ClearLog()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoClearLog, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoDispose);
    }

    public global::Aether.Shared.Services.Lab.GroupVideoLabService.GroupView Group()
    {
        var answer = _menu.Call<global::Aether.Shared.Services.Lab.GroupVideoLabService.GroupView>(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoGroup, null);
        return answer;
    }

    public async global::System.Threading.Tasks.Task HangupAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoHangup, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo);
    }

    public global::Aether.Shared.Services.Lab.GroupVideoLabService.CallView? OneToOne()
    {
        var answer = _menu.Call<global::Aether.Shared.Services.Lab.GroupVideoLabService.CallView?>(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoOneToOne, null);
        return answer;
    }

    public async global::System.Threading.Tasks.Task OpenCallAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoOpenCall, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo);
    }

    public async global::System.Threading.Tasks.Task RingBobAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoRingBob, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo);
    }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.GroupVideoLabService.LogLine> Snapshot()
    {
        var answer = _menu.Call<global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.GroupVideoLabService.LogLine>>(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoSnapshot, null);
        return answer;
    }

    public void Start()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.GroupVideoStart, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventGroupVideo: Changed?.Invoke(); break;
        }
    }

    public record CallView(string State, string VideoCodec, string AudioCodec, string Resolution, int Fps, int BitrateKbps);

    public record GroupView(bool IsSfu, string Topology, string? RelayName, int ActiveCount, global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.GroupVideoLabService.ParticipantView> Participants);

    public record LogLine(string Who, string Color, string Text);

    public record ParticipantView(string Name, string Color, string Resolution, string Codec, bool IsHost, bool IsRelay);
}
