// SPDX-License-Identifier: MIT
using AetherNetNodeService.Ipc;

namespace Aether.Shared.State.Said;

public static partial class SaidRegistry
{
    /// <summary>Every class whose state the app keeps, by the push that says it changed.</summary>
    public static readonly IReadOnlyList<Entry> All =
    [
        new(NodeOp.GetDeck, NodeOp.EventDeck, typeof(DeckState), AskOnConnect: true),
        new(NodeOp.GetDecks, NodeOp.EventDecks, typeof(DecksState), AskOnConnect: true),
        new(NodeOp.GetMeshWeb, NodeOp.EventMeshWeb, typeof(MeshWebState), AskOnConnect: true),
        new(NodeOp.GetMyPages, NodeOp.EventMyPages, typeof(MyPagesState), AskOnConnect: true),
        new(NodeOp.GetWanted, NodeOp.EventWanted, typeof(WantedState), AskOnConnect: true),
        new(NodeOp.GetIdentity, NodeOp.GetIdentity, typeof(IdentityState), AskOnConnect: true),
        new(NodeOp.GetRadioMesh, NodeOp.EventRadioMesh, typeof(RadioMeshState), AskOnConnect: true),
        new(NodeOp.GetProxies, NodeOp.EventProxies, typeof(ProxyDirectoryState), AskOnConnect: true),
        new(NodeOp.GetHandout, NodeOp.EventHandout, typeof(AppHandoutState), AskOnConnect: true),
        new(NodeOp.GetAwareService, NodeOp.EventAwareService, typeof(AwareState), AskOnConnect: true),
        new(NodeOp.GetChat, NodeOp.EventChat, typeof(ChatState), AskOnConnect: true),
        new(NodeOp.GetContact, NodeOp.EventContact, typeof(ContactState), AskOnConnect: true),
        new(NodeOp.GetGroupCall, NodeOp.EventGroupCall, typeof(GroupCallState), AskOnConnect: true),
        new(NodeOp.GetAppShare, NodeOp.GetAppShare, typeof(AppShareState), AskOnConnect: true),
        new(NodeOp.GetBreadcrumbs, NodeOp.EventBreadcrumbs, typeof(BreadcrumbsLabState), AskOnConnect: false),
        new(NodeOp.GetBroadcast, NodeOp.EventBroadcast, typeof(BroadcastLabState), AskOnConnect: false),
        new(NodeOp.GetDevicesLab, NodeOp.EventDevicesLab, typeof(DevicesLabState), AskOnConnect: false),
        new(NodeOp.GetDiagnostics, NodeOp.EventDiagnostics, typeof(DiagnosticsLabState), AskOnConnect: false),
        new(NodeOp.GetDtnLab, NodeOp.EventDtnLab, typeof(DtnLabState), AskOnConnect: false),
        new(NodeOp.GetEridLab, NodeOp.EventEridLab, typeof(EridLabState), AskOnConnect: false),
        new(NodeOp.GetFiles, NodeOp.EventFiles, typeof(FilesLabState), AskOnConnect: false),
        new(NodeOp.GetFmhy, NodeOp.EventFmhy, typeof(FmhyLabState), AskOnConnect: false),
        new(NodeOp.GetForge, NodeOp.EventForge, typeof(ForgeLabState), AskOnConnect: false),
        new(NodeOp.GetGroupVideo, NodeOp.EventGroupVideo, typeof(GroupVideoLabState), AskOnConnect: false),
        new(NodeOp.GetMap, NodeOp.EventMap, typeof(MapLabState), AskOnConnect: false),
        new(NodeOp.GetMarketLab, NodeOp.EventMarketLab, typeof(MarketLabState), AskOnConnect: false),
        new(NodeOp.GetPanicLab, NodeOp.EventPanicLab, typeof(PanicLabState), AskOnConnect: false),
        new(NodeOp.GetPetnamesLab, NodeOp.EventPetnamesLab, typeof(PetnamesLabState), AskOnConnect: false),
        new(NodeOp.GetPoLLab, NodeOp.EventPoLLab, typeof(PoLLabState), AskOnConnect: false),
        new(NodeOp.GetPttScreenShare, NodeOp.EventPttScreenShare, typeof(PttScreenShareLabState), AskOnConnect: false),
        new(NodeOp.GetRecoveryLab, NodeOp.EventRecoveryLab, typeof(RecoveryLabState), AskOnConnect: false),
        new(NodeOp.GetSiteIdentityLab, NodeOp.EventSiteIdentityLab, typeof(SiteIdentityLabState), AskOnConnect: false),
        new(NodeOp.GetSosLab, NodeOp.EventSosLab, typeof(SosLabState), AskOnConnect: false),
        new(NodeOp.GetTippingLab, NodeOp.EventTippingLab, typeof(TippingLabState), AskOnConnect: false),
        new(NodeOp.GetTorrents, NodeOp.EventTorrents, typeof(TorrentsLabState), AskOnConnect: false),
        new(NodeOp.GetVaultLab, NodeOp.EventVaultLab, typeof(VaultLabState), AskOnConnect: false),
        new(NodeOp.GetVicinityLab, NodeOp.EventVicinityLab, typeof(VicinityLabState), AskOnConnect: false),
        new(NodeOp.GetWatchTogether, NodeOp.EventWatchTogether, typeof(WatchTogetherLabState), AskOnConnect: false),
        new(NodeOp.GetQuietHelp, NodeOp.EventQuietHelp, typeof(QuietHelpState), AskOnConnect: true),
        new(NodeOp.GetSos, NodeOp.EventSos, typeof(SosState), AskOnConnect: true),
        new(NodeOp.GetWarmUp, NodeOp.EventWarmUp, typeof(WarmUpState), AskOnConnect: true),
        new(NodeOp.GetWatch, NodeOp.EventWatch, typeof(WatchState), AskOnConnect: true),
    ];
}
