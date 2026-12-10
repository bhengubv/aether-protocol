// SPDX-License-Identifier: MIT
using Fluxor;

namespace Aether.Shared.State.Said;

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.Deck"/> holds.</summary>
[FeatureState]
public sealed record DeckState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Browser.HeldCard> All { get; init; } = [];

    public int Count { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.Decks"/> holds.</summary>
[FeatureState]
public sealed record DecksState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Browser.CardDeck> All { get; init; } = [];

    public bool Full { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.MeshWebService"/> holds.</summary>
[FeatureState]
public sealed record MeshWebState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string HomeAddress { get; init; } = "";

    public string LocalTag { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<string> Pages { get; init; } = [];

    public string? PeerSiteAddress { get; init; }

    public bool RadioAvailable { get; init; }

    public bool RadioLinked { get; init; }

    public string RadioName { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.MyPages"/> holds.</summary>
[FeatureState]
public sealed record MyPagesState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Browser.WebCard> All { get; init; } = [];

    public bool Full { get; init; }

    public string? OwnerName { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.Wanted"/> holds.</summary>
[FeatureState]
public sealed record WantedState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> All { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.IdentityServiceFromService"/> holds.</summary>
[FeatureState]
public sealed record IdentityState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string AetherTag { get; init; } = "";

    public string ProtectionDescription { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Browser.RadioMeshFromService"/> holds.</summary>
[FeatureState]
public sealed record RadioMeshState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool IsLinked { get; init; }

    public string LinkRadio { get; init; } = "";

    public string? PeerTag { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.LinkMoment> Moments { get => _moments ?? []; init => _moments = value; }

    private readonly global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.LinkMoment>? _moments;

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.PersonHere> People { get => _people ?? []; init => _people = value; }

    private readonly global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Mesh.PersonHere>? _people;
}

/// <summary>What AetherNetService last said <see cref="global::AetherNet.Mesh.ProxyDirectory"/> holds.</summary>
[FeatureState]
public sealed record ProxyDirectoryState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string? Best { get; init; }

    public bool IsGateway { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.AppHandout"/> holds.</summary>
[FeatureState]
public sealed record AppHandoutState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::AetherNet.Browser.CardDocument? Card { get; init; }

    public string? Invite { get; init; }

    public string? Package { get; init; }

    public global::System.TimeSpan Remaining { get; init; }

    public int Served { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.AwareService"/> holds.</summary>
[FeatureState]
public sealed record AwareState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNetNodeService.AwareThing> MovingWithYou { get; init; } = [];

    public global::AetherNetNodeService.AwareReport Report { get; init; } = default!;
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.ChatService"/> holds.</summary>
[FeatureState]
public sealed record ChatState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public long AppShareSizeBytes { get; init; }

    public bool CanShareApp { get; init; }

    public string? CannotShareAppReason { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> MutualContacts { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.ContactService"/> holds.</summary>
[FeatureState]
public sealed record ContactState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Data.ContactRecord> Contacts { get; init; } = [];

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Data.ContactRecord> Incoming { get; init; } = [];

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Data.ContactRecord> Mutual { get; init; } = [];

    public string MyInvite { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.GroupCallService"/> holds.</summary>
[FeatureState]
public sealed record GroupCallState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool CameraOn { get; init; }

    public bool CanSendVideo { get; init; }

    public string? CannotSendVideoReason { get; init; }

    public string? GroupId { get; init; }

    public bool IsRinging { get; init; }

    public bool Joined { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> OnCamera { get; init; } = [];

    public global::System.Collections.Generic.IReadOnlyList<string> Participants { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.AppShareServiceFromService"/> holds.</summary>
[FeatureState]
public sealed record AppShareState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool IsSupported { get; init; }

    public long SizeBytes { get; init; }

    public string? UnavailableReason { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.BreadcrumbsLabService"/> holds.</summary>
[FeatureState]
public sealed record BreadcrumbsLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool Busy { get; init; }

    public global::Aether.Shared.Services.Lab.BreadcrumbsLabService.CrumbInfo? Current { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.BroadcastLabService"/> holds.</summary>
[FeatureState]
public sealed record BroadcastLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public long BandwidthKbps { get; init; }

    public global::AetherNet.Streaming.BitrateRung? CurrentRung { get; init; }

    public long FloorKbps { get; init; }

    public bool IsLive { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Streaming.BitrateRung> Ladder { get; init; } = [];

    public int SegmentsPushed { get; init; }

    public int SubscriberCount { get; init; }

    public bool WillAbandon { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.DevicesLabService"/> holds.</summary>
[FeatureState]
public sealed record DevicesLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::Aether.Shared.Services.Lab.DevicesLabService.DeviceState BState { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.DevicesLabService.DeviceView> Devices { get; init; } = [];

    public string? ForgeLinkInfo { get; init; }

    public string? ForgeRevInfo { get; init; }

    public string? LinkInfo { get; init; }

    public string? ReconInfo { get; init; }

    public string? RevInfo { get; init; }

    public string UserTag { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.DiagnosticsLabService"/> holds.</summary>
[FeatureState]
public sealed record DiagnosticsLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string ChallengeIn { get; init; } = "";

    public string ChallengeOut { get; init; } = "";

    public string ExpectTag { get; init; } = "";

    public string IStart { get; init; } = "";

    public string PeerTag { get; init; } = "";

    public string ProofIn { get; init; } = "";

    public string ProofOut { get; init; } = "";

    public string Rv { get; init; } = "";

    public string VerifyOut { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.DtnLabService"/> holds.</summary>
[FeatureState]
public sealed record DtnLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool HasMessage { get; init; }

    public bool RecipientOnline { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.DtnLabService.NodeView> View { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.EridLabService"/> holds.</summary>
[FeatureState]
public sealed record EridLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string AliceErid { get; init; } = "";

    public string Clock { get; init; } = "";

    public long EpochNow { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.EridLabService.Window> History { get; init; } = [];

    public string? PrevErid { get; init; }

    public string? ResolveNow { get; init; }

    public string? ResolvePrev { get; init; }

    public string RotatesIn { get; init; } = "";

    public string WindowLabel { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.FilesLabService"/> holds.</summary>
[FeatureState]
public sealed record FilesLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.FilesLabService.LogLine> Log { get; init; } = [];

    public global::Aether.Shared.Services.Lab.FilesLabService.PublishView? Published { get; init; }

    public global::Aether.Shared.Services.Lab.FilesLabService.DownloadReport? Report { get; init; }

    public bool Running { get; init; }

    public global::Aether.Shared.Services.Lab.FilesLabService.ShuffleView? Shuffle { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.FmhyLabService"/> holds.</summary>
[FeatureState]
public sealed record FmhyLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> Categories { get; init; } = [];

    public string CategoryFilter { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Fmhy.Models.FmhyEntry> Entries { get; init; } = [];

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.FmhyLabService.LogLine> Log { get; init; } = [];

    public string? NewEntryReachedOffline { get; init; }

    public int OfflineCount { get; init; }

    public global::System.DateTime? OfflineSyncedAt { get; init; }

    public int OnlineCount { get; init; }

    public global::System.DateTime? OnlineSyncedAt { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Fmhy.Models.FmhyEntry> Starred { get; init; } = [];

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Fmhy.TrackerSource> Trackers { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.ForgeLabService"/> holds.</summary>
[FeatureState]
public sealed record ForgeLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyCollection<string> LearnedByGossip { get; init; } = [];

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.ForgeLabService.LogLine> Log { get; init; } = [];

    public global::AetherNet.Forge.Models.ForgeStats? StatsA { get; init; }

    public global::AetherNet.Forge.Models.ForgeStats? StatsB { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.GroupVideoLabService"/> holds.</summary>
[FeatureState]
public sealed record GroupVideoLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool CallOpen { get; init; }

    public bool HasPending { get; init; }

    public string? NextInvitee { get; init; }

    public int SfuThreshold { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.MapLabService"/> holds.</summary>
[FeatureState]
public sealed record MapLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::Aether.Shared.Services.Lab.MapLabService.HoursConflictView? HoursConflict { get; init; }

    public bool LeratoEdited { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> Log { get; init; } = [];

    public bool Merged { get; init; }

    public global::Aether.Shared.Services.Lab.MapLabService.ObservedView Observed { get; init; } = default!;

    public string OwnerKeyShort { get; init; } = "";

    public bool ThaboEdited { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.MarketLabService"/> holds.</summary>
[FeatureState]
public sealed record MarketLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string BuyerUhid { get; init; } = "";

    public bool CanPost { get; init; }

    public global::AetherNet.Market.Models.MarketCategory Category { get; init; }

    public string Center { get; init; } = "";

    public string Desc { get; init; } = "";

    public global::AetherNet.Market.Models.TradeEscrow? Escrow { get; init; }

    public string GeoHash { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<string> Log { get; init; } = [];

    public decimal Price { get; init; }

    public string Query { get; init; } = "";

    public int Radius { get; init; }

    public string ResultLabel { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Market.Models.MarketListing> Results { get; init; } = [];

    public string SearchCategory { get; init; } = "";

    public global::AetherNet.Market.Models.MarketListing? Selected { get; init; }

    public string Title { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.PanicLabService"/> holds.</summary>
[FeatureState]
public sealed record PanicLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool Armed { get; init; }

    public string DuressPin { get; init; } = "";

    public string EraseAfter { get; init; } = "";

    public string EraseBefore { get; init; } = "";

    public string ErasedName { get; init; } = "";

    public string ExampleNames { get; init; } = "";

    public string HashHex { get; init; } = "";

    public int IdentityKeyCount { get; init; }

    public int ManifestCount { get; init; }

    public int MaxPreKeys { get; init; }

    public string? Outcome { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.PanicLabService.EntryView> Store { get; init; } = [];

    public string UnlockPin { get; init; } = "";

    public bool Wiped { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.PetnamesLabService"/> holds.</summary>
[FeatureState]
public sealed record PetnamesLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string FormName { get; init; } = "";

    public string FormTag { get; init; } = "";

    public string? GossipOut { get; init; }

    public global::Aether.Shared.Services.Lab.PetnamesLabService.Registry Me { get; init; } = default!;

    public string MyTag { get; init; } = "";

    public string? Note { get; init; }

    public global::Aether.Shared.Services.Lab.PetnamesLabService.Registry Peer { get; init; } = default!;

    public string PeerTag { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<string> People { get; init; } = [];

    public string ResolveName { get; init; } = "";

    public string ResolveOut { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.PoLLabService"/> holds.</summary>
[FeatureState]
public sealed record PoLLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string EncounterGeohash { get; init; } = "";

    public string EncounterPlace { get; init; } = "";

    public double MinWeight { get; init; }

    public int MinWitnesses { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.PoLLabService.WitnessRow> Rows { get; init; } = [];

    public bool SelfVouch { get; init; }

    public string SignableBodyHex { get; init; } = "";

    public long TimeBucket { get; init; }

    public global::AetherNet.Cartography.PoLVerdict Verdict { get; init; } = default!;
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.PttScreenShareLabService"/> holds.</summary>
[FeatureState]
public sealed record PttScreenShareLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::Aether.Shared.Services.Lab.PttScreenShareLabService.HeaderView? LastHeader { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.RecoveryLabService"/> holds.</summary>
[FeatureState]
public sealed record RecoveryLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string Entered { get; init; } = "";

    public bool Match { get; init; }

    public string? Result { get; init; }

    public string TagA { get; init; } = "";

    public string? TagB { get; init; }

    public bool Valid { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> Words { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.SiteIdentityLabService"/> holds.</summary>
[FeatureState]
public sealed record SiteIdentityLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public string? AddNote { get; init; }

    public bool CanAddTyped { get; init; }

    public string MasterTag { get; init; } = "";

    public string NewSite { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SiteIdentityLabService.SiteView> Sites { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.SosLabService"/> holds.</summary>
[FeatureState]
public sealed record SosLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public int DistinctReceptions { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SosLabService.EscalationRow> EscalationTable { get; init; } = [];

    public bool LiveActive { get; init; }

    public string LiveStatus { get; init; } = "";

    public int ReachCount { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<string> Responders { get; init; } = [];

    public int Suppressed { get; init; }

    public int WireDeliveries { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.TippingLabService"/> holds.</summary>
[FeatureState]
public sealed record TippingLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public short Boost { get; init; }

    public decimal DailyTotal { get; init; }

    public global::AetherNet.Protocol.MeshPacket? LastPacket { get; init; }

    public bool? LastTipAccepted { get; init; }

    public int PendingRewards { get; init; }

    public int PendingTips { get; init; }

    public global::AetherNet.Tipping.Models.TipPolicy? Policy { get; init; }

    public string RecipientPetname { get; init; } = "";

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.SimulatedTipSettlementProvider.Ledger> Settlements { get; init; } = [];

    public global::AetherNet.Tipping.Models.QoSTier Tier { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.TorrentsLabService"/> holds.</summary>
[FeatureState]
public sealed record TorrentsLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::Aether.Shared.Services.Lab.TorrentsLabService.TorrentBuild? Built { get; init; }

    public global::Aether.Shared.Services.Lab.TorrentsLabService.DhtView? Dht { get; init; }

    public global::Aether.Shared.Services.Lab.TorrentsLabService.TorrentExport? Export { get; init; }

    public global::Aether.Shared.Services.Lab.TorrentsLabService.MeshIngest? Ingest { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.Lab.TorrentsLabService.LogLine> Log { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.VaultLabService"/> holds.</summary>
[FeatureState]
public sealed record VaultLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool HasBackup { get; init; }

    public global::AetherNet.Vault.Models.VaultHealth? Health { get; init; }

    public bool IntegrityOk { get; init; }

    public int OnlineCount { get; init; }

    public string? Recovered { get; init; }

    public string Secret { get; init; } = "";
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.VicinityLabService"/> holds.</summary>
[FeatureState]
public sealed record VicinityLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::AetherNet.Market.Models.PoVScore DefenceScore { get; init; } = default!;

    public string DefenceSubjectPetname { get; init; } = "";

    public bool HasLastToken { get; init; }

    public global::AetherNet.Market.Models.PoVToken? LastAcceptedOnMesh { get; init; }

    public global::AetherNet.Market.Models.PoVScore MeshScore { get; init; } = default!;

    public bool? PristineVerify { get; init; }

    public string SubjectUhid { get; init; } = "";

    public bool? TamperedVerify { get; init; }

    public int WitnessesRemaining { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.Lab.WatchTogetherLabService"/> holds.</summary>
[FeatureState]
public sealed record WatchTogetherLabState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool HasPool { get; init; }

    public bool IsHosting { get; init; }

    public decimal PoolCollected { get; init; }

    public bool PoolFunded { get; init; }

    public decimal PoolTarget { get; init; }

    public double Speed { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.QuietHelpService"/> holds.</summary>
[FeatureState]
public sealed record QuietHelpState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public bool Available { get; init; }

    public global::AetherNetNodeService.HelpState Mine { get; init; } = default!;

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNetNodeService.HelpWatchCase> Watching { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.SosService"/> holds.</summary>
[FeatureState]
public sealed record SosState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::AetherNet.Models.SosAlert> Active { get; init; } = [];

    public bool CanSend { get; init; }
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.WarmUpService"/> holds.</summary>
[FeatureState]
public sealed record WarmUpState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::System.Collections.Generic.List<global::AetherNet.Mesh.RadioCapability> Found { get; init; } = [];

    public bool IsWarm { get; init; }

    public global::System.Collections.Generic.IReadOnlyList<global::Aether.Shared.Services.WarmStep> Steps { get; init; } = [];
}

/// <summary>What AetherNetService last said <see cref="global::Aether.Shared.Services.WatchService"/> holds.</summary>
[FeatureState]
public sealed record WatchState : ISaid
{
    /// <inheritdoc />
    public bool Known { get; init; }

    public global::AetherNet.Streaming.Models.WatchSession? Current { get; init; }

    public bool IsHost { get; init; }
}
