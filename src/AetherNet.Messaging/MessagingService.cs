// SPDX-License-Identifier: MIT

using System.IO.Compression;
using System.Text.Json;
using AetherNet.Diagnostics;
using AetherNet.Dtn;
using AetherNet.Extensibility;
using AetherNet.Messaging.Models;
using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherNet.Messaging;

/// <summary>
/// Default messaging service. Composes the existing Aether seams:
///   <see cref="IMessageEnvelopeCipher"/> for end-to-end encryption,
///   <see cref="IRoutingService"/> for next-hop discovery,
///   <see cref="IMeshSender"/> for transport handoff,
///   <see cref="IDtnService"/> (optional) for store-and-forward fallback,
///   <see cref="IAetherNetBackendClient"/> (optional) for cloud relay,
///   <see cref="IAetherNetIncentiveProvider"/> for relay accounting.
///
/// **Security rule** carried over from the private CircleAether implementation:
/// messages without a Signal session are *queued, never sent insecurely*. The
/// only exit paths from <see cref="SendAsync"/> are: encrypted ciphertext on the
/// wire, encrypted ciphertext in DTN custody, encrypted ciphertext via backend
/// relay, or "queued" — never plaintext, never a downgraded cipher.
/// </summary>
public sealed class MessagingService : IMessagingService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly IMeshSender _sender;
    private readonly IRoutingService _routing;
    private readonly IMessageStore _store;
    private readonly IMessageEnvelopeCipher _cipher;
    private readonly IDtnService? _dtn;
    private readonly IAetherNetBackendClient _backend;
    private readonly IAetherNetIncentiveProvider _incentives;
    private readonly MessagingOptions _options;
    private readonly ILogger<MessagingService> _logger;

    // Messages kept for store-and-forward, by message id: the bundle that carries each, whom for, and until when a resend
    // is answered "kept" rather than sealed and kept again (MessagingOptions.KeepBackFor).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Kept> _kept = new();

    private sealed record Kept(Guid BundleId, string Recipient, DateTime Until);

    public event EventHandler<MeshMessage>? MessageReceived;
    public event EventHandler<DeliveryReceipt>? DeliveryConfirmed;
    public event EventHandler<string>? SessionRequired;
    public event EventHandler<string>? DecryptFailed;

    public MessagingService(
        IMeshSender sender,
        IRoutingService routing,
        IMessageStore? store = null,
        IMessageEnvelopeCipher? cipher = null,
        IDtnService? dtn = null,
        IAetherNetBackendClient? backend = null,
        IAetherNetIncentiveProvider? incentives = null,
        MessagingOptions? options = null,
        ILogger<MessagingService>? logger = null)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _routing = routing ?? throw new ArgumentNullException(nameof(routing));
        _store = store ?? new InMemoryMessageStore();
        _cipher = cipher ?? new NullMessageEnvelopeCipher();
        _dtn = dtn;
        _backend = backend ?? new DefaultBackendClient();
        _incentives = incentives ?? new DefaultIncentiveProvider();
        _options = options ?? new MessagingOptions();
        _logger = logger ?? NullLogger<MessagingService>.Instance;
    }

    public async Task<bool> SendAsync(MeshMessage message, byte[] plaintext, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(plaintext);
        ArgumentException.ThrowIfNullOrEmpty(message.RecipientUhid);

        if (string.IsNullOrEmpty(message.SenderUhid))
            message.SenderUhid = _sender.LocalUhid;

        // Already kept for them (store-and-forward), not long ago: the same message again — an app trying again before its
        // receipt has come — is not sealed again (a ratchet step every time) nor kept as one more bundle. It goes when
        // they are met.
        if (_kept.TryGetValue(message.Id, out var kept) && kept.Until > DateTime.UtcNow)
        {
            _logger.LogDebug("Message {Id} is already kept for {Recipient}; not sealed or kept again", message.Id, message.RecipientUhid);
            return true;
        }

        // Wrap the application payload in a 1-byte flag envelope on the *plaintext*
        // side of the cipher, so the wire never sees the flag in the clear.
        //   0x00 = uncompressed, 0x01 = brotli-compressed.
        // Compression below MinSizeBytes is skipped, and we fall back to 0x00 if the
        // compressor produced output >= the raw payload (already-compressed content,
        // short payloads where the brotli header eats the savings).
        var framedPlaintext = WrapWithCompressionFlag(plaintext);

        var ciphertext = await _cipher.EncryptAsync(message.RecipientUhid, framedPlaintext, cancellationToken).ConfigureAwait(false);
        if (ciphertext is null)
        {
            // No session — queue without ciphertext on the wire. Plaintext is NOT persisted.
            message.EncryptedContent = [];
            message.Status = MessageStatus.Pending;
            await _store.SaveAsync(message, cancellationToken).ConfigureAwait(false);
            SessionRequired?.Invoke(this, message.RecipientUhid);
            AetherNetTelemetry.MessagingMessagesQueued.Add(1);
            _logger.LogDebug("Message {Id} queued — no Signal session with {Recipient}",
                message.Id, message.RecipientUhid);
            return false;
        }

        message.EncryptedContent = ciphertext;
        message.Status = MessageStatus.Pending;
        await _store.SaveAsync(message, cancellationToken).ConfigureAwait(false);

        return await TryDeliverAsync(message, cancellationToken).ConfigureAwait(false);
    }

    public async Task HandleAsync(MeshPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);

        switch (packet.Type)
        {
            case PacketType.Data:
                await HandleIncomingDataAsync(packet, cancellationToken).ConfigureAwait(false);
                break;
            case PacketType.Ack:
                await HandleIncomingAckAsync(packet, cancellationToken).ConfigureAwait(false);
                break;
            default:
                _logger.LogDebug("MessagingService.HandleAsync ignoring non-message packet type {Type}", packet.Type);
                break;
        }
    }

    public async Task<int> ProcessOutboxAsync(CancellationToken cancellationToken = default)
    {
        var pending = await _store.GetPendingOutboxAsync(_sender.LocalUhid, _options.MaxRetries, cancellationToken).ConfigureAwait(false);
        if (pending.Count == 0) return 0;

        var sent = 0;
        foreach (var message in pending)
        {
            if (cancellationToken.IsCancellationRequested) break;

            // Message was queued because no Signal session existed at send time.
            // The original plaintext is intentionally NOT persisted (security rule).
            // We cannot re-encrypt here; the upper layer must re-send once a session
            // is established. DO NOT increment the retry counter — this is not a
            // transport failure, and doing so would eventually flip the message to
            // Failed even though the session might appear tomorrow. Re-raise
            // SessionRequired as a nudge so the upper layer knows to act.
            if (message.EncryptedContent.Length == 0)
            {
                SessionRequired?.Invoke(this, message.RecipientUhid);
                _logger.LogDebug("Outbox: message {Id} still awaiting Signal session with {Recipient} — not counting as retry",
                    message.Id, message.RecipientUhid);
                continue;
            }

            if (await TryDeliverAsync(message, cancellationToken).ConfigureAwait(false))
            {
                sent++;
            }
            else
            {
                await _store.IncrementRetryAsync(message.Id, cancellationToken).ConfigureAwait(false);
                if (message.RetryCount + 1 >= _options.MaxRetries)
                    await _store.UpdateStatusAsync(message.Id, MessageStatus.Failed, cancellationToken).ConfigureAwait(false);
            }
        }

        if (sent > 0)
            _logger.LogDebug("Outbox: {Sent}/{Total} pending messages delivered", sent, pending.Count);

        return sent;
    }

    public Task<IReadOnlyList<MeshMessage>> GetInboxAsync(int limit = 50, CancellationToken cancellationToken = default)
        => _store.GetInboxAsync(_sender.LocalUhid, limit, cancellationToken);

    public Task<IReadOnlyList<MeshMessage>> GetOutboxAsync(int limit = 50, CancellationToken cancellationToken = default)
        => _store.GetOutboxAsync(_sender.LocalUhid, limit, cancellationToken);

    private async Task<bool> TryDeliverAsync(MeshMessage message, CancellationToken cancellationToken)
    {
        message.Status = MessageStatus.Sending;
        await _store.SaveAsync(message, cancellationToken).ConfigureAwait(false);

        // Tier 1: known mesh route (one or more hops).
        var route = await _routing.FindRouteAsync(message.RecipientUhid, cancellationToken).ConfigureAwait(false);
        if (route is not null)
        {
            var packet = BuildDataPacket(message);
            if (await _sender.SendAsync(packet, route.NextHopUhid, cancellationToken).ConfigureAwait(false))
            {
                await _store.UpdateStatusAsync(message.Id, MessageStatus.Sent, cancellationToken).ConfigureAwait(false);
                AetherNetTelemetry.MessagingMessagesSent.Add(1);
                _logger.LogDebug("Message {Id} sent via mesh next-hop {Hop}", message.Id, route.NextHopUhid);
                return true;
            }
        }

        // Tier 2: DTN store-and-forward (if wired and enabled).
        if (_options.EnableDtnFallback && _dtn is not null)
        {
            try
            {
                var priority = message.Priority >= Constants.ProtocolConstants.SosPriority
                    ? BundlePriority.Sos
                    : BundlePriority.Normal;
                var bundle = await _dtn.CreateBundleAsync(message.RecipientUhid, message.EncryptedContent, priority, recipientLastGeohash: null, cancellationToken).ConfigureAwait(false);

                // One kept copy of a message, never a pile: a newer one, sealed afresh, replaces the one kept before.
                if (_kept.TryGetValue(message.Id, out var before) && before.BundleId != bundle.Id)
                    await _dtn.ForgetBundleAsync(before.BundleId, cancellationToken).ConfigureAwait(false);
                _kept[message.Id] = new Kept(bundle.Id, message.RecipientUhid, DateTime.UtcNow + _options.KeepBackFor);
                await _store.UpdateStatusAsync(message.Id, MessageStatus.Sent, cancellationToken).ConfigureAwait(false);
                AetherNetTelemetry.MessagingDtnFallback.Add(1);
                AetherNetTelemetry.MessagingMessagesSent.Add(1);
                _logger.LogDebug("Message {Id} accepted as DTN bundle for {Recipient}", message.Id, message.RecipientUhid);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "DTN fallback failed for message {Id}", message.Id);
            }
        }

        // Tier 3: backend relay.
        if (_options.EnableBackendRelay)
        {
            try
            {
                if (await _backend.RelayMessageAsync(message.SenderUhid, message.RecipientUhid, message.EncryptedContent, message.Priority, cancellationToken).ConfigureAwait(false))
                {
                    await _store.UpdateStatusAsync(message.Id, MessageStatus.Sent, cancellationToken).ConfigureAwait(false);
                    AetherNetTelemetry.MessagingMessagesSent.Add(1);
                    _logger.LogDebug("Message {Id} accepted by backend relay for {Recipient}", message.Id, message.RecipientUhid);
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Backend relay failed for message {Id}", message.Id);
            }
        }

        message.Status = MessageStatus.Pending;
        await _store.SaveAsync(message, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Message {Id} could not be delivered — staying in outbox", message.Id);
        return false;
    }

    private async Task HandleIncomingDataAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        if (!string.Equals(packet.DestinationUhid, _sender.LocalUhid, StringComparison.Ordinal))
        {
            _logger.LogDebug("Data packet {Id} not for local node — forwarding is the routing layer's job, ignoring here", packet.Id);
            return;
        }

        var framedPlaintext = await _cipher.DecryptAsync(packet.SourceUhid, packet.Payload, cancellationToken).ConfigureAwait(false);
        if (framedPlaintext is null)
        {
            // Could not open it — no session, or a diverged ratchet. The payload is dropped (never
            // surfaced as plaintext), but the host is told so it can repair the session; a silent drop
            // would leave a broken conversation blocking its own recovery.
            // Warning, not Debug: this is the single most common way a working link still fails to
            // deliver, and at Debug it was invisible. The specific exception (no session vs a diverged
            // ratchet's auth-tag mismatch) is logged by the cipher where it is actually caught.
            // What is kept for them was sealed on the session that just failed, and will not open once it is rebuilt: let
            // it go, so that the next try seals it on the new one.
            foreach (var (id, keptForThem) in _kept)
            {
                if (!string.Equals(keptForThem.Recipient, packet.SourceUhid, StringComparison.Ordinal)) continue;
                if (_kept.TryRemove(id, out _) && _dtn is not null)
                    await _dtn.ForgetBundleAsync(keptForThem.BundleId, cancellationToken).ConfigureAwait(false);
            }

            _logger.LogWarning("Data packet {Id} from {Source} could not be decrypted — no session or the ratchet has diverged; dropping it and signalling the host to repair the session", packet.Id, packet.SourceUhid);
            DecryptFailed?.Invoke(this, packet.SourceUhid);
            return;
        }

        // Unwrap the compression flag envelope. An empty plaintext is malformed
        // (we always prepend at least the flag byte on send), as is any flag we
        // don't recognise — drop and log so the wire format stays strict.
        if (!TryUnwrapCompressionFlag(framedPlaintext, out var plaintext))
        {
            _logger.LogWarning("Data packet {Id} from {Source} dropped — malformed compression envelope", packet.Id, packet.SourceUhid);
            return;
        }

        var message = new MeshMessage
        {
            Id = packet.Id,
            SenderUhid = packet.SourceUhid,
            RecipientUhid = _sender.LocalUhid,
            EncryptedContent = packet.Payload,
            Status = MessageStatus.Delivered,
            CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(packet.TimestampMs).UtcDateTime,
            Priority = packet.Priority,
        };
        await _store.SaveAsync(message, cancellationToken).ConfigureAwait(false);
        await _incentives.RecordRelayAsync(_sender.LocalUhid, packet, cancellationToken).ConfigureAwait(false);

        // Surface the plaintext to listeners. We do NOT persist plaintext.
        var deliveredView = new MeshMessage
        {
            Id = message.Id,
            SenderUhid = message.SenderUhid,
            RecipientUhid = message.RecipientUhid,
            EncryptedContent = plaintext,
            Status = MessageStatus.Delivered,
            CreatedAt = message.CreatedAt,
            Priority = message.Priority,
        };
        MessageReceived?.Invoke(this, deliveredView);

        if (_options.SendDeliveryAcks)
            await SendDeliveryAckAsync(packet, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleIncomingAckAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        if (!string.Equals(packet.DestinationUhid, _sender.LocalUhid, StringComparison.Ordinal))
            return;

        DeliveryReceipt? receipt;
        try
        {
            receipt = JsonSerializer.Deserialize<DeliveryReceipt>(packet.Payload, JsonOptions);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize delivery receipt from packet {Id}", packet.Id);
            return;
        }
        if (receipt is null || receipt.MessageId == Guid.Empty) return;
        if (string.IsNullOrEmpty(receipt.RecipientUhid)) receipt.RecipientUhid = packet.SourceUhid;
        if (string.IsNullOrEmpty(receipt.SenderUhid)) receipt.SenderUhid = _sender.LocalUhid;

        // Delivered: nothing more is kept for it.
        _kept.TryRemove(receipt.MessageId, out _);

        var message = await _store.GetAsync(receipt.MessageId, cancellationToken).ConfigureAwait(false);
        if (message is not null)
        {
            message.Status = MessageStatus.Delivered;
            await _store.SaveAsync(message, cancellationToken).ConfigureAwait(false);
        }

        DeliveryConfirmed?.Invoke(this, receipt);
        _logger.LogDebug("Delivery confirmed for message {Id} via {Transport} ({Hops} hops, {Latency}ms)",
            receipt.MessageId, receipt.TransportType, receipt.HopCount, receipt.LatencyMs);
    }

    private async Task SendDeliveryAckAsync(MeshPacket dataPacket, CancellationToken cancellationToken)
    {
        var receipt = new DeliveryReceipt
        {
            MessageId = dataPacket.Id,
            // Neither phone is named in a receipt on the air: who it is from and for is the packet's, and the end that
            // gets it fills them in from there (HandleIncomingAckAsync).
            SenderUhid = string.Empty,
            RecipientUhid = string.Empty,
            HopCount = Math.Max(1, Constants.ProtocolConstants.DefaultTtl - dataPacket.Ttl + 1),
            TransportType = "mesh",
        };

        var ack = new MeshPacket
        {
            Type = PacketType.Ack,
            SourceUhid = _sender.LocalUhid,
            DestinationUhid = dataPacket.SourceUhid,
            Ttl = Constants.ProtocolConstants.DefaultTtl,
            Priority = dataPacket.Priority,
            Payload = JsonSerializer.SerializeToUtf8Bytes(receipt, JsonOptions),
        };

        var route = await _routing.FindRouteAsync(dataPacket.SourceUhid, cancellationToken).ConfigureAwait(false);
        if (route is not null)
        {
            await _sender.SendAsync(ack, route.NextHopUhid, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // No route — ACK travels best-effort via broadcast (small price; ACK is short-lived state).
            await _sender.BroadcastAsync(ack, cancellationToken).ConfigureAwait(false);
        }
    }

    private MeshPacket BuildDataPacket(MeshMessage message)
        => new()
        {
            Id = message.Id,
            Type = PacketType.Data,
            SourceUhid = message.SenderUhid,
            DestinationUhid = message.RecipientUhid,
            Ttl = Constants.ProtocolConstants.DefaultTtl,
            Priority = message.Priority,
            Payload = message.EncryptedContent,
        };

    // ─── Compression envelope ───────────────────────────────────────
    //
    // Flag byte values (carried inside the encrypted plaintext, never on the wire):
    //   0x00 = uncompressed payload follows
    //   0x01 = brotli-compressed payload follows
    private const byte FlagUncompressed = 0x00;
    private const byte FlagBrotli = 0x01;

    /// <summary>
    /// Prepends the compression flag and (if profitable) Brotli-compresses the payload.
    /// Falls back to 0x00 + raw bytes when compression is disabled, the payload is
    /// below the threshold, or the compressed output is not strictly smaller than
    /// the input.
    /// </summary>
    private byte[] WrapWithCompressionFlag(byte[] plaintext)
    {
        var compression = _options.Compression;

        if (compression is null
            || !compression.Enabled
            || plaintext.Length < compression.MinSizeBytes)
        {
            return PrependFlag(FlagUncompressed, plaintext);
        }

        byte[] compressed;
        try
        {
            using var output = new MemoryStream();
            using (var brotli = new BrotliStream(output, compression.Level, leaveOpen: true))
            {
                brotli.Write(plaintext, 0, plaintext.Length);
            }
            compressed = output.ToArray();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Brotli compression failed; sending payload uncompressed");
            return PrependFlag(FlagUncompressed, plaintext);
        }

        // Keep the smaller of the two — already-compressed or short payloads can
        // grow under Brotli's framing overhead.
        if (compressed.Length >= plaintext.Length)
        {
            return PrependFlag(FlagUncompressed, plaintext);
        }

        return PrependFlag(FlagBrotli, compressed);
    }

    private static byte[] PrependFlag(byte flag, byte[] payload)
    {
        var framed = new byte[payload.Length + 1];
        framed[0] = flag;
        Buffer.BlockCopy(payload, 0, framed, 1, payload.Length);
        return framed;
    }

    /// <summary>
    /// Reads the compression flag and returns the application payload. Returns
    /// false on an empty buffer or unrecognised flag — callers drop the message
    /// in that case.
    /// </summary>
    private bool TryUnwrapCompressionFlag(byte[] framed, out byte[] payload)
    {
        if (framed.Length == 0)
        {
            payload = [];
            return false;
        }

        var flag = framed[0];
        var bodyLength = framed.Length - 1;

        switch (flag)
        {
            case FlagUncompressed:
                payload = new byte[bodyLength];
                if (bodyLength > 0)
                    Buffer.BlockCopy(framed, 1, payload, 0, bodyLength);
                return true;

            case FlagBrotli:
                try
                {
                    using var input = new MemoryStream(framed, 1, bodyLength, writable: false);
                    using var brotli = new BrotliStream(input, CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    brotli.CopyTo(output);
                    payload = output.ToArray();
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Brotli decompression failed for incoming payload");
                    payload = [];
                    return false;
                }

            default:
                _logger.LogWarning("Unknown compression flag 0x{Flag:X2} on incoming payload", flag);
                payload = [];
                return false;
        }
    }

    private sealed class DefaultBackendClient : IAetherNetBackendClient
    {
    }

    private sealed class DefaultIncentiveProvider : IAetherNetIncentiveProvider
    {
    }
}
