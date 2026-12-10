// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class TorrentsLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public TorrentsLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewTorrents, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventTorrents);
    }

    public void BuildTorrent(string name, string text, string? tracker)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.TorrentsBuildTorrent, new { name, text, tracker }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventTorrents);
    }

    public async global::System.Threading.Tasks.Task IngestIntoMeshAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.TorrentsIngestIntoMesh, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventTorrents);
    }

    public void ReSeedAsTorrent(string contentName, string body)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.TorrentsReSeedAsTorrent, new { contentName, body }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventTorrents);
    }

    public async global::System.Threading.Tasks.Task RunLiveDhtAsync()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.TorrentsRunLiveDht, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventTorrents);
    }

    public void ShowRoutingTable()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.TorrentsShowRoutingTable, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventTorrents);
    }

    /// <summary>Stop listening for what the lab says changed.</summary>
    public void Dispose() => _menu.Told -= OnTold;

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventTorrents: Changed?.Invoke(); break;
        }
    }

    public record DhtView(string SelfId, int Contacts, string Target, global::Aether.Shared.Services.Lab.TorrentsLabService.RoutingRow[] Closest);

    public record LogLine(string Who, string Text);

    public record MeshIngest(string Root, int ChunkCount, int ChunkSize, long TotalBytes, bool Verified, string InfoHashV1, string MeshRootOverFile);

    public record RoutingRow(string NodeId, string Distance, string EndPoint);

    public record TorrentBuild(string Name, int SourceBytes, int TorrentBytes, string InfoHashV1, string Magnet, long PieceLength, int PieceCount, string FirstPiece, string MerkleRootV2, string InfoHashV2);

    public record TorrentExport(string Name, int SourceBytes, int TorrentBytes, string InfoHashV1, int PieceCount, string Announce);
}
