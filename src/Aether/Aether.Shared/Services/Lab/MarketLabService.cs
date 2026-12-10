// The app's side of AetherNetService's menu (NodeOp), made from the service's own signatures. Every member is one
// line on the menu: the work is done in the service, and what a page reads is what the service last said.

namespace Aether.Shared.Services.Lab;

public sealed class MarketLabService : global::System.IDisposable
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;

    /// <summary>A fresh one, made in AetherNetService as this page asked.</summary>
    public MarketLabService()
    {
        _menu = global::Aether.Shared.Cache.ServiceMenu.Now;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.NewMarketLab, null);
        _menu.Told += OnTold;
        _menu.AskAfresh(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public global::AetherNet.Market.Models.MarketCategory Category
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabCategory, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public string Center
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabCenter, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public string Desc
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabDesc, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public string GeoHash
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabGeoHash, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public decimal Price
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabPrice, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public string Query
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabQuery, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public int Radius
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabRadius, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public string SearchCategory
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabSearchCategory, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }
    public string Title
    {
        set { _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.SetMarketLabTitle, new { value }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab); }
    }

    public async global::System.Threading.Tasks.Task BrowseNearby()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabBrowseNearby, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public async global::System.Threading.Tasks.Task BuyerConfirm()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabBuyerConfirm, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public void Dispose()
    {
        _menu.Told -= OnTold;
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.MarketLabDispose);
    }

    public async global::System.Threading.Tasks.Task Dispute()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabDispute, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public async global::System.Threading.Tasks.Task Initiate()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabInitiate, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public async global::System.Threading.Tasks.Task Post()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabPost, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public void ResetTrade()
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.MarketLabResetTrade, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public async global::System.Threading.Tasks.Task Search()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabSearch, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public void Select(global::System.Guid listingId)
    {
        _menu.Call(global::AetherNetNodeService.Ipc.NodeOp.MarketLabSelect, new { listingId }); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public async global::System.Threading.Tasks.Task SellerConfirm()
    {
        await _menu.CallAsync(global::AetherNetNodeService.Ipc.NodeOp.MarketLabSellerConfirm, null); _menu.AskAgain(global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab);
    }

    public event global::System.Action? Changed;

    private void OnTold(global::AetherNetNodeService.Ipc.NodeOp op, byte[] body)
    {
        switch (op)
        {
            case global::AetherNetNodeService.Ipc.NodeOp.EventMarketLab: Changed?.Invoke(); break;
        }
    }
}
