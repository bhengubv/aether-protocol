// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class FilesLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public FilesLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewFiles, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventFiles);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.FilesDispose);
    }

    public bool[] HaveSnapshot()
    {
        var answer = _menu.Call<bool[]>(global::AetherNetNodeService.Ipc.NodeOp.FilesHaveSnapshot, null);
        return answer;
    }

    public string HolderOf(int chunkIndex)
    {
        var answer = _menu.Call<string>(global::AetherNetNodeService.Ipc.NodeOp.FilesHolderOf, new { chunkIndex });
        return answer;
    }

    public void Publish(int sizeKb)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.FilesPublish, new { sizeKb }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFiles);
    }

    public void RunChunkShuffle()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.FilesRunChunkShuffle, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFiles);
    }

    public async global::System.Threading.Tasks.Task RunDownloadAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.FilesRunDownload, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventFiles);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventFiles: Changed?.Invoke(); break;
        }
    }

    public record DownloadReport(int ChunksFetched, int ChunksResumed, int Retries, int SegmentSteals, int MaxParallelism, int FromSeederA, int FromSeederB, bool Verified, long ElapsedMs);

    public record LogLine(string Who, string Text);

    public record PublishView(string Name, long TotalBytes, int ChunkSize, int ChunkCount, string Root, string FirstChunkHash, bool SelfVerifies);

    public record ShuffleView(int[] AssignedA, int[] AssignedB, bool Disjoint);
}
