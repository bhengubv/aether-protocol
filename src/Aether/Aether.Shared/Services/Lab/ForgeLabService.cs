// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class ForgeLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public ForgeLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewForge, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventForge);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.ForgeDispose);
    }

    public async global::System.Threading.Tasks.Task FetchOnBAsync(string packageId, int times)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.ForgeFetchOnB, new { packageId, times }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventForge);
    }

    public void Init()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.ForgeInit, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventForge);
    }

    public async global::System.Threading.Tasks.Task<global::AetherNet.Forge.Models.ForgeEntry?> LookupOnBAsync(string packageId)
    {
        var answer = await _menu.CallAsync<global::AetherNet.Forge.Models.ForgeEntry?>(global::AetherNetNodeService.Ipc.NodeOp.ForgeLookupOnB, new { packageId }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventForge);
        return answer;
    }

    public async global::System.Threading.Tasks.Task PublishOnAAsync(string packageId, int sizeKb)
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.ForgePublishOnA, new { packageId, sizeKb }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventForge);
    }

    public async global::System.Threading.Tasks.Task SeedStarterSetAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.ForgeSeedStarterSet, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventForge);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventForge: Changed?.Invoke(); break;
        }
    }

    public record LogLine(string Who, string Text);
}
