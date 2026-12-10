// SPDX-License-Identifier: MIT
using AetherNetNodeService.Ipc;
using Fluxor;

namespace Aether.Shared.State.Said;

/// <summary>
/// How what AetherNetService says a class holds becomes that class's state: its word replaces what was held, whole.
/// </summary>
public static class SaidReducers
{
    [ReducerMethod] public static DeckState Told(DeckState state, SaidAction action) => action.Said is DeckState said ? said with { Known = true } : state;
    [ReducerMethod] public static DeckState Forgot(DeckState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventDeck ? new() : state;

    [ReducerMethod] public static DecksState Told(DecksState state, SaidAction action) => action.Said is DecksState said ? said with { Known = true } : state;
    [ReducerMethod] public static DecksState Forgot(DecksState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventDecks ? new() : state;

    [ReducerMethod] public static MeshWebState Told(MeshWebState state, SaidAction action) => action.Said is MeshWebState said ? said with { Known = true } : state;
    [ReducerMethod] public static MeshWebState Forgot(MeshWebState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventMeshWeb ? new() : state;

    [ReducerMethod] public static MyPagesState Told(MyPagesState state, SaidAction action) => action.Said is MyPagesState said ? said with { Known = true } : state;
    [ReducerMethod] public static MyPagesState Forgot(MyPagesState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventMyPages ? new() : state;

    [ReducerMethod] public static WantedState Told(WantedState state, SaidAction action) => action.Said is WantedState said ? said with { Known = true } : state;
    [ReducerMethod] public static WantedState Forgot(WantedState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventWanted ? new() : state;

    [ReducerMethod] public static IdentityState Told(IdentityState state, SaidAction action) => action.Said is IdentityState said ? said with { Known = true } : state;
    [ReducerMethod] public static IdentityState Forgot(IdentityState state, ForgetSaidAction action) => action.Changed is null or NodeOp.GetIdentity ? new() : state;

    [ReducerMethod] public static RadioMeshState Told(RadioMeshState state, SaidAction action) => action.Said is RadioMeshState said ? said with { Known = true } : state;
    [ReducerMethod] public static RadioMeshState Forgot(RadioMeshState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventRadioMesh ? new() : state;

    [ReducerMethod] public static ProxyDirectoryState Told(ProxyDirectoryState state, SaidAction action) => action.Said is ProxyDirectoryState said ? said with { Known = true } : state;
    [ReducerMethod] public static ProxyDirectoryState Forgot(ProxyDirectoryState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventProxies ? new() : state;

    [ReducerMethod] public static AppHandoutState Told(AppHandoutState state, SaidAction action) => action.Said is AppHandoutState said ? said with { Known = true } : state;
    [ReducerMethod] public static AppHandoutState Forgot(AppHandoutState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventHandout ? new() : state;

    [ReducerMethod] public static AwareState Told(AwareState state, SaidAction action) => action.Said is AwareState said ? said with { Known = true } : state;
    [ReducerMethod] public static AwareState Forgot(AwareState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventAwareService ? new() : state;

    [ReducerMethod] public static ChatState Told(ChatState state, SaidAction action) => action.Said is ChatState said ? said with { Known = true } : state;
    [ReducerMethod] public static ChatState Forgot(ChatState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventChat ? new() : state;

    [ReducerMethod] public static ContactState Told(ContactState state, SaidAction action) => action.Said is ContactState said ? said with { Known = true } : state;
    [ReducerMethod] public static ContactState Forgot(ContactState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventContact ? new() : state;

    [ReducerMethod] public static GroupCallState Told(GroupCallState state, SaidAction action) => action.Said is GroupCallState said ? said with { Known = true } : state;
    [ReducerMethod] public static GroupCallState Forgot(GroupCallState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventGroupCall ? new() : state;

    [ReducerMethod] public static AppShareState Told(AppShareState state, SaidAction action) => action.Said is AppShareState said ? said with { Known = true } : state;
    [ReducerMethod] public static AppShareState Forgot(AppShareState state, ForgetSaidAction action) => action.Changed is null or NodeOp.GetAppShare ? new() : state;

    [ReducerMethod] public static BreadcrumbsLabState Told(BreadcrumbsLabState state, SaidAction action) => action.Said is BreadcrumbsLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static BreadcrumbsLabState Forgot(BreadcrumbsLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventBreadcrumbs ? new() : state;

    [ReducerMethod] public static BroadcastLabState Told(BroadcastLabState state, SaidAction action) => action.Said is BroadcastLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static BroadcastLabState Forgot(BroadcastLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventBroadcast ? new() : state;

    [ReducerMethod] public static DevicesLabState Told(DevicesLabState state, SaidAction action) => action.Said is DevicesLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static DevicesLabState Forgot(DevicesLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventDevicesLab ? new() : state;

    [ReducerMethod] public static DiagnosticsLabState Told(DiagnosticsLabState state, SaidAction action) => action.Said is DiagnosticsLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static DiagnosticsLabState Forgot(DiagnosticsLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventDiagnostics ? new() : state;

    [ReducerMethod] public static DtnLabState Told(DtnLabState state, SaidAction action) => action.Said is DtnLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static DtnLabState Forgot(DtnLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventDtnLab ? new() : state;

    [ReducerMethod] public static EridLabState Told(EridLabState state, SaidAction action) => action.Said is EridLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static EridLabState Forgot(EridLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventEridLab ? new() : state;

    [ReducerMethod] public static FilesLabState Told(FilesLabState state, SaidAction action) => action.Said is FilesLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static FilesLabState Forgot(FilesLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventFiles ? new() : state;

    [ReducerMethod] public static FmhyLabState Told(FmhyLabState state, SaidAction action) => action.Said is FmhyLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static FmhyLabState Forgot(FmhyLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventFmhy ? new() : state;

    [ReducerMethod] public static ForgeLabState Told(ForgeLabState state, SaidAction action) => action.Said is ForgeLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static ForgeLabState Forgot(ForgeLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventForge ? new() : state;

    [ReducerMethod] public static GroupVideoLabState Told(GroupVideoLabState state, SaidAction action) => action.Said is GroupVideoLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static GroupVideoLabState Forgot(GroupVideoLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventGroupVideo ? new() : state;

    [ReducerMethod] public static MapLabState Told(MapLabState state, SaidAction action) => action.Said is MapLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static MapLabState Forgot(MapLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventMap ? new() : state;

    [ReducerMethod] public static MarketLabState Told(MarketLabState state, SaidAction action) => action.Said is MarketLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static MarketLabState Forgot(MarketLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventMarketLab ? new() : state;

    [ReducerMethod] public static PanicLabState Told(PanicLabState state, SaidAction action) => action.Said is PanicLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static PanicLabState Forgot(PanicLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventPanicLab ? new() : state;

    [ReducerMethod] public static PetnamesLabState Told(PetnamesLabState state, SaidAction action) => action.Said is PetnamesLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static PetnamesLabState Forgot(PetnamesLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventPetnamesLab ? new() : state;

    [ReducerMethod] public static PoLLabState Told(PoLLabState state, SaidAction action) => action.Said is PoLLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static PoLLabState Forgot(PoLLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventPoLLab ? new() : state;

    [ReducerMethod] public static PttScreenShareLabState Told(PttScreenShareLabState state, SaidAction action) => action.Said is PttScreenShareLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static PttScreenShareLabState Forgot(PttScreenShareLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventPttScreenShare ? new() : state;

    [ReducerMethod] public static RecoveryLabState Told(RecoveryLabState state, SaidAction action) => action.Said is RecoveryLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static RecoveryLabState Forgot(RecoveryLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventRecoveryLab ? new() : state;

    [ReducerMethod] public static SiteIdentityLabState Told(SiteIdentityLabState state, SaidAction action) => action.Said is SiteIdentityLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static SiteIdentityLabState Forgot(SiteIdentityLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventSiteIdentityLab ? new() : state;

    [ReducerMethod] public static SosLabState Told(SosLabState state, SaidAction action) => action.Said is SosLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static SosLabState Forgot(SosLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventSosLab ? new() : state;

    [ReducerMethod] public static TippingLabState Told(TippingLabState state, SaidAction action) => action.Said is TippingLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static TippingLabState Forgot(TippingLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventTippingLab ? new() : state;

    [ReducerMethod] public static TorrentsLabState Told(TorrentsLabState state, SaidAction action) => action.Said is TorrentsLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static TorrentsLabState Forgot(TorrentsLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventTorrents ? new() : state;

    [ReducerMethod] public static VaultLabState Told(VaultLabState state, SaidAction action) => action.Said is VaultLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static VaultLabState Forgot(VaultLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventVaultLab ? new() : state;

    [ReducerMethod] public static VicinityLabState Told(VicinityLabState state, SaidAction action) => action.Said is VicinityLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static VicinityLabState Forgot(VicinityLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventVicinityLab ? new() : state;

    [ReducerMethod] public static WatchTogetherLabState Told(WatchTogetherLabState state, SaidAction action) => action.Said is WatchTogetherLabState said ? said with { Known = true } : state;
    [ReducerMethod] public static WatchTogetherLabState Forgot(WatchTogetherLabState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventWatchTogether ? new() : state;

    [ReducerMethod] public static QuietHelpState Told(QuietHelpState state, SaidAction action) => action.Said is QuietHelpState said ? said with { Known = true } : state;
    [ReducerMethod] public static QuietHelpState Forgot(QuietHelpState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventQuietHelp ? new() : state;

    [ReducerMethod] public static SosState Told(SosState state, SaidAction action) => action.Said is SosState said ? said with { Known = true } : state;
    [ReducerMethod] public static SosState Forgot(SosState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventSos ? new() : state;

    [ReducerMethod] public static WarmUpState Told(WarmUpState state, SaidAction action) => action.Said is WarmUpState said ? said with { Known = true } : state;
    [ReducerMethod] public static WarmUpState Forgot(WarmUpState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventWarmUp ? new() : state;

    [ReducerMethod] public static WatchState Told(WatchState state, SaidAction action) => action.Said is WatchState said ? said with { Known = true } : state;
    [ReducerMethod] public static WatchState Forgot(WatchState state, ForgetSaidAction action) => action.Changed is null or NodeOp.EventWatch ? new() : state;
}
