// SPDX-License-Identifier: MIT

using AetherNet.Constants;
using AetherNet.Diagnostics;
using AetherNet.Extensibility;
using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Reputation;
using AetherNet.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherNet.Dtn;

/// <summary>
/// Default DTN service implementation. The bundle, custody-ack and delivery-receipt
/// bodies are encoded into <see cref="MeshPacket.Payload"/> with the binary
/// <see cref="DtnEnvelopeSerializer"/> for byte-identical cross-language interoperability.
/// </summary>
public sealed class DtnService : IDtnService
{

    private readonly IMeshSender _sender;
    private readonly IDtnBundleStore _store;
    private readonly IBundleReplicationStrategy _strategy;
    private readonly IAetherNetIncentiveProvider _incentives;
    private readonly IAetherNetBackendClient _backend;
    private readonly INodeReputationService? _reputation;
    private readonly ILogger<DtnService> _logger;

    public event EventHandler<DtnDeliveryReceipt>? BundleDelivered;
    public event EventHandler<DtnBundleReceivedEventArgs>? BundleReceived;

    public DtnService(
        IMeshSender sender,
        IDtnBundleStore? store = null,
        IBundleReplicationStrategy? strategy = null,
        IAetherNetIncentiveProvider? incentives = null,
        IAetherNetBackendClient? backend = null,
        INodeReputationService? reputation = null,
        ILogger<DtnService>? logger = null)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _store = store ?? new InMemoryDtnBundleStore();
        _strategy = strategy ?? new GeohashEpidemicStrategy();
        _incentives = incentives ?? new DefaultIncentiveProvider();
        _backend = backend ?? new DefaultBackendClient();
        _reputation = reputation;
        _logger = logger ?? NullLogger<DtnService>.Instance;
    }

    public async Task<DtnBundle> CreateBundleAsync(
        string recipientUhid,
        byte[] encryptedPayload,
        BundlePriority priority = BundlePriority.Normal,
        string? recipientLastGeohash = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(recipientUhid);
        ArgumentNullException.ThrowIfNull(encryptedPayload);

        var bundle = new DtnBundle
        {
            SenderUhid = _sender.LocalUhid,
            RecipientUhid = recipientUhid,
            EncryptedPayload = encryptedPayload,
            Priority = priority,
            MaxCopies = ProtocolConstants.DtnMaxCopies,
            SenderGeohash = _sender.LocalGeohash,
            RecipientLastGeohash = recipientLastGeohash,
            ExpiresAt = DateTime.UtcNow.AddHours(ProtocolConstants.DtnBundleTtlHours),
        };

        await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("DTN bundle {Id} created for {Recipient} priority={Priority}",
            bundle.Id, recipientUhid, priority);

        if (await TryDirectDeliveryAsync(bundle, cancellationToken).ConfigureAwait(false))
        {
            bundle.Status = BundleStatus.Delivered;
            await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
            return bundle;
        }

        return bundle;
    }

    public async Task HandleAsync(MeshPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);

        switch (packet.Type)
        {
            case PacketType.DtnBundle:
                await HandleBundleAsync(packet, cancellationToken).ConfigureAwait(false);
                break;
            case PacketType.DtnCustodyAck:
                await HandleCustodyAckAsync(packet, cancellationToken).ConfigureAwait(false);
                break;
            case PacketType.DtnDeliveryReceipt:
                await HandleDeliveryReceiptAsync(packet, cancellationToken).ConfigureAwait(false);
                break;
            default:
                _logger.LogDebug("DTN HandleAsync ignoring non-DTN packet type {Type}", packet.Type);
                break;
        }
    }

    public async Task RunDeliveryScanAsync(CancellationToken cancellationToken = default)
    {
        var active = await _store.GetActiveAsync(cancellationToken).ConfigureAwait(false);
        if (active.Count == 0) return;

        var peers = _sender.GetConnectedPeers();
        _logger.LogDebug("DTN delivery scan — {Count} active bundles, {Peers} peers", active.Count, peers.Count);

        foreach (var bundle in active)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (bundle.Status == BundleStatus.Delivered || bundle.IsExpired) continue;

            if (await TryDirectDeliveryAsync(bundle, cancellationToken).ConfigureAwait(false))
            {
                bundle.Status = BundleStatus.Delivered;
                await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (peers.Count == 0 || bundle.CopyCount >= bundle.MaxCopies) continue;

            var targets = _strategy.SelectTargets(bundle, peers, _sender.LocalGeohash);
            foreach (var target in targets)
            {
                if (cancellationToken.IsCancellationRequested) break;
                if (bundle.CopyCount >= bundle.MaxCopies) break;

                var packet = BuildBundlePacket(bundle, target);
                if (await _sender.SendAsync(packet, target, cancellationToken).ConfigureAwait(false))
                {
                    bundle.CopyCount++;
                    await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
                    await _incentives.RecordRelayAsync(_sender.LocalUhid, packet, cancellationToken).ConfigureAwait(false);
                    _logger.LogDebug("DTN bundle {Id} replicated to {Target} copyCount={Copies}",
                        bundle.Id, target, bundle.CopyCount);
                }
            }
        }
    }

    /// <inheritdoc />
    public Task ForgetBundleAsync(Guid bundleId, CancellationToken cancellationToken = default)
        => _store.RemoveAsync(bundleId, cancellationToken);

    public async Task<int> ExpireStaleAsync(CancellationToken cancellationToken = default)
    {
        var expired = await _store.ExpireStaleAsync(cancellationToken).ConfigureAwait(false);
        if (expired > 0)
            AetherNetTelemetry.DtnBundlesExpired.Add(expired);
        return expired;
    }

    public Task<IReadOnlyList<DtnBundle>> GetActiveBundlesAsync(CancellationToken cancellationToken = default)
        => _store.GetActiveAsync(cancellationToken);

    private async Task<bool> TryDirectDeliveryAsync(DtnBundle bundle, CancellationToken cancellationToken)
    {
        var packet = BuildBundlePacket(bundle, bundle.RecipientUhid);

        var directPeer = _sender.GetConnectedPeers()
            .FirstOrDefault(p => string.Equals(p.Uhid, bundle.RecipientUhid, StringComparison.Ordinal));
        if (directPeer is not null)
        {
            if (await _sender.SendAsync(packet, bundle.RecipientUhid, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogDebug("DTN bundle {Id} delivered directly to {Recipient}", bundle.Id, bundle.RecipientUhid);
                return true;
            }
        }

        var relayed = await _backend.SyncDtnBundleAsync(bundle, cancellationToken).ConfigureAwait(false);
        if (relayed)
        {
            _logger.LogDebug("DTN bundle {Id} accepted by backend relay", bundle.Id);
            return true;
        }

        return false;
    }

    private async Task HandleBundleAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        DtnBundle bundle;
        try
        {
            bundle = DtnEnvelopeSerializer.DeserializeBundle(packet.Payload);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _logger.LogWarning(ex, "DTN: failed to deserialize bundle from packet {Id}", packet.Id);
            return;
        }

        if (string.Equals(bundle.RecipientUhid, _sender.LocalUhid, StringComparison.Ordinal))
        {
            bundle.Status = BundleStatus.Delivered;
            await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
            AetherNetTelemetry.DtnBundlesDelivered.Add(1);
            _logger.LogDebug("DTN bundle {Id} delivered locally — {Hops} hops", bundle.Id, bundle.HopCount);
            _ = _reputation?.RecordDeliverySuccessAsync(packet.SourceUhid, 0);

            // Fire BundleReceived BEFORE the delivery receipt so subscribers see the
            // inbound bundle in the same event-loop turn as it lands locally.
            BundleReceived?.Invoke(this, new DtnBundleReceivedEventArgs
            {
                BundleId = bundle.Id,
                SenderUhid = bundle.SenderUhid,
                RecipientUhid = bundle.RecipientUhid,
                EncryptedPayload = bundle.EncryptedPayload,
                Priority = bundle.Priority,
                HopCount = bundle.HopCount,
                ReceivedAtUtc = DateTime.UtcNow,
            });

            await SendDeliveryReceiptAsync(bundle, cancellationToken).ConfigureAwait(false);
            return;
        }

        var activeCount = await _store.GetActiveCountAsync(cancellationToken).ConfigureAwait(false);
        if (activeCount >= ProtocolConstants.DtnMaxBundlesPerNode)
        {
            await SendCustodyAckAsync(bundle.Id, packet.SourceUhid, accepted: false, cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("DTN custody refused for {Id} — at capacity ({Count})", bundle.Id, activeCount);
            return;
        }

        using var custodyActivity = AetherNetTelemetry.ActivitySource.StartActivity("AetherNet.Dtn.Custody");
        if (custodyActivity is not null)
        {
            custodyActivity.SetTag("aethernet.bundle.id", bundle.Id);
            custodyActivity.SetTag("aethernet.recipient.uhid", AetherNetTelemetry.SanitizeUhid(bundle.RecipientUhid));
        }

        bundle.Status = BundleStatus.InCustody;
        bundle.HopCount++;
        await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
        await _store.SaveCustodyAsync(new CustodyRecord
        {
            BundleId = bundle.Id,
            FromUhid = packet.SourceUhid,
            ToUhid = _sender.LocalUhid,
            Accepted = true,
        }, cancellationToken).ConfigureAwait(false);

        await SendCustodyAckAsync(bundle.Id, packet.SourceUhid, accepted: true, cancellationToken).ConfigureAwait(false);
        await _incentives.RecordRelayAsync(_sender.LocalUhid, packet, cancellationToken).ConfigureAwait(false);

        AetherNetTelemetry.DtnBundlesAccepted.Add(1);
        _logger.LogDebug("DTN custody accepted for {Id} from {From} hops={Hops}",
            bundle.Id, packet.SourceUhid, bundle.HopCount);
    }

    private async Task HandleCustodyAckAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        Guid ackBundleId;
        bool ackAccepted;
        try
        {
            (ackBundleId, ackAccepted) = DtnEnvelopeSerializer.DeserializeCustodyAck(packet.Payload);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _logger.LogWarning(ex, "DTN: failed to deserialize custody ack from packet {Id}", packet.Id);
            return;
        }
        if (ackBundleId == Guid.Empty) return;

        if (!ackAccepted)
        {
            _logger.LogDebug("DTN custody ack: {Receiver} refused custody of {Bundle}", packet.SourceUhid, ackBundleId);
            _ = _reputation?.RecordCustodyRefusalAsync(packet.SourceUhid);
            return;
        }

        var bundle = await _store.GetAsync(ackBundleId, cancellationToken).ConfigureAwait(false);
        if (bundle is null) return;
        bundle.CopyCount++;
        await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("DTN custody ack — bundle {Id} copies now {Count}", bundle.Id, bundle.CopyCount);
    }

    private async Task HandleDeliveryReceiptAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        DtnDeliveryReceipt receipt;
        try
        {
            receipt = DtnEnvelopeSerializer.DeserializeDeliveryReceipt(packet.Payload);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            _logger.LogWarning(ex, "DTN: failed to deserialize delivery receipt from packet {Id}", packet.Id);
            return;
        }
        if (receipt.BundleId == Guid.Empty) return;

        var bundle = await _store.GetAsync(receipt.BundleId, cancellationToken).ConfigureAwait(false);
        if (bundle is not null)
        {
            bundle.Status = BundleStatus.Delivered;
            await _store.SaveAsync(bundle, cancellationToken).ConfigureAwait(false);
            AetherNetTelemetry.DtnBundlesDelivered.Add(1);
        }

        _logger.LogDebug("DTN delivery receipt — bundle {Id} delivered after {Hops} hops, {Transfers} custody transfers",
            receipt.BundleId, receipt.TotalHops, receipt.TotalCustodyTransfers);
        BundleDelivered?.Invoke(this, receipt);
    }

    private MeshPacket BuildBundlePacket(DtnBundle bundle, string nextHopUhid)
    {
        return new MeshPacket
        {
            Type = PacketType.DtnBundle,
            SourceUhid = _sender.LocalUhid,
            // The phone it is handed to: its recipient, or a carrier who will meet them. The recipient travels inside the
            // bundle. Addressed to the recipient, a copy for a carrier went nowhere, since a bundle goes only to the
            // person its packet names.
            DestinationUhid = nextHopUhid,
            Ttl = ProtocolConstants.DtnTtl,
            Priority = (byte)Math.Clamp((int)bundle.Priority, 0, byte.MaxValue),
            Payload = DtnEnvelopeSerializer.SerializeBundle(bundle),
        };
    }

    private async Task SendCustodyAckAsync(Guid bundleId, string toUhid, bool accepted, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(toUhid)) return;

        var payload = DtnEnvelopeSerializer.SerializeCustodyAck(bundleId, accepted);

        var packet = new MeshPacket
        {
            Type = PacketType.DtnCustodyAck,
            SourceUhid = _sender.LocalUhid,
            DestinationUhid = toUhid,
            Ttl = ProtocolConstants.DefaultTtl,
            Payload = payload,
        };
        await _sender.SendAsync(packet, toUhid, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendDeliveryReceiptAsync(DtnBundle bundle, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(bundle.SenderUhid) || string.Equals(bundle.SenderUhid, _sender.LocalUhid, StringComparison.Ordinal))
            return;

        var custody = await _store.GetCustodyRecordsAsync(bundle.Id, cancellationToken).ConfigureAwait(false);

        var receipt = new DtnDeliveryReceipt
        {
            BundleId = bundle.Id,
            RecipientUhid = bundle.RecipientUhid,
            TotalHops = bundle.HopCount,
            TotalCustodyTransfers = custody.Count,
        };

        var packet = new MeshPacket
        {
            Type = PacketType.DtnDeliveryReceipt,
            SourceUhid = _sender.LocalUhid,
            DestinationUhid = bundle.SenderUhid,
            Ttl = ProtocolConstants.DefaultTtl,
            Payload = DtnEnvelopeSerializer.SerializeDeliveryReceipt(receipt),
        };

        await _sender.SendAsync(packet, bundle.SenderUhid, cancellationToken).ConfigureAwait(false);
    }

    private sealed class DefaultIncentiveProvider : IAetherNetIncentiveProvider
    {
    }

    private sealed class DefaultBackendClient : IAetherNetBackendClient
    {
    }
}
