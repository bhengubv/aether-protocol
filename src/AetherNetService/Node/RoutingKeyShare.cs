// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Text;
using AetherNet.Identity;
using AetherNet.Messaging;
using AetherNet.Protocol;
using AetherNet.Security.Services;
using Microsoft.Extensions.Logging;

namespace AetherNetService;

/// <summary>
/// A contact learns, inside the session the two share, the key this node's rotating addresses come from, and this node
/// learns theirs: from then on the radio addresses each by a rotating address instead of their tag
/// (PRIVACY_HARDENING_DESIGN T2). One handover per device, for every contact; chat's own goes nowhere
/// (<see cref="RadioWithoutLinkNudge"/>), in chat's format so a phone on an older build still answers.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only once they can open it.</b> Handed over as soon as this end's session was built, the key reached the other
/// phone before it had a session of its own (AngelDust and PixieDust, 8 December): it could not be opened, was lost,
/// and the phone that sent it never sent it again. So it goes when a message from them has opened here, which means
/// they hold the session, or when they confirm one of ours, which means they opened it.
/// </para>
/// <para>
/// <b>Ours before we learn theirs.</b> The moment this node knows their key it addresses them by a rotating address, and
/// they can answer that only once they hold ours. So ours goes first, and the first time we hear theirs it goes again
/// even if it went before, in case that one was lost.
/// </para>
/// <para>
/// <b>A pair out of step finds each other again.</b> If one phone holds the other's key and the other does not, the
/// first addresses the second by a rotating address it cannot resolve, and the second cannot even find the first to
/// answer. So a phone that cannot open a packet from an address it cannot resolve hands its key again to the contacts it
/// holds sessions with; the one hiding answers with its own, and both can find each other.
/// </para>
/// </remarks>
internal sealed class RoutingKeyShare
{
    // Chat's marker for the same handover (ChatService.CircleMarker).
    private static readonly byte[] Marker = Encoding.UTF8.GetBytes("XQ7F3KCIR");

    private readonly IIdentityService _me;
    private readonly CircleDirectory _circle;
    private readonly ISignalProtocolService _signal;
    private readonly IRadioMesh _radio;
    private readonly ILogger? _log;
    // A handover again only this long after the last one to the same contact: two phones answering each other stop.
    private static readonly TimeSpan Again = TimeSpan.FromSeconds(5);
    private readonly ISignalSessionBlobStore _sessions;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastSent = new(StringComparer.Ordinal);

    public RoutingKeyShare(IIdentityService me, CircleDirectory circle, ISignalProtocolService signal, IRadioMesh radio,
        IMessagingService messaging, ISignalSessionBlobStore sessions, ILogger<RoutingKeyShare>? log = null)
    {
        _me = me ?? throw new ArgumentNullException(nameof(me));
        _circle = circle ?? throw new ArgumentNullException(nameof(circle));
        _signal = signal ?? throw new ArgumentNullException(nameof(signal));
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _log = log;
        ArgumentNullException.ThrowIfNull(messaging);
        messaging.MessageReceived += (_, message) => _ = ShareAsync(message.SenderUhid);
        messaging.DeliveryConfirmed += (_, receipt) => _ = ShareAsync(receipt.RecipientUhid);
        messaging.DecryptFailed += (sender, from) =>
        {
            if (!AetherNetTag.TryParse(from, out _)) _ = HealAsync();
        };
    }

    /// <summary>Hand <paramref name="peer"/> this node's key, once: the key does not rotate, only what comes of it.</summary>
    public Task ShareAsync(string peer) => ShareAsync(peer, again: false);

    /// <summary>A contact's key arrived: answer with this node's, then learn theirs, so each can find the other.</summary>
    public async Task ReceiveAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        var from = packet.SourceUhid;
        var payload = packet.Payload;
        if (string.IsNullOrEmpty(from) || payload is null || payload.Length <= Marker.Length
            || !payload.AsSpan(0, Marker.Length).SequenceEqual(Marker)) return;

        byte[] key;
        try
        {
            var sealedKey = EncryptedPayloadCodec.Deserialize(payload.AsSpan(Marker.Length).ToArray());
            key = await _signal.DecryptAsync(from, sealedKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Not a session to repair: a handover that cannot be opened is simply not learned, and theirs comes again
            // once they have heard from this phone.
            _log?.LogWarning(ex, "Could not open a routing key from {Peer}", from);
            return;
        }
        if (key.Length == 0) return;

        await ShareAsync(from, again: true).ConfigureAwait(false);
        _circle.Learn(from, key);
        _radio.IdentifyPeer(from);
        _log?.LogInformation("{Peer} and this phone can find each other behind rotating addresses now", from);
    }

    /// <summary>Whether <paramref name="bytes"/> is a key handover, and if so for whom.</summary>
    public static bool IsHandover(byte[] bytes, out string peer)
    {
        peer = "";
        if (!PacketSerializer.TryDeserialize(bytes, out var packet) || packet is null
            || packet.Type != PacketType.EridAnnounce || string.IsNullOrEmpty(packet.DestinationUhid)
            || packet.Payload is not { } payload || payload.Length <= Marker.Length
            || !payload.AsSpan(0, Marker.Length).SequenceEqual(Marker)) return false;
        peer = packet.DestinationUhid;
        return true;
    }

    // Something sealed came from an address this phone cannot resolve: somebody holds its key and it does not hold
    // theirs. Its own goes again to everybody it holds a session with; the one hiding answers with theirs.
    private async Task HealAsync()
    {
        try
        {
            foreach (var peer in await _sessions.ListPeersAsync().ConfigureAwait(false))
                if (AetherNetTag.TryParse(peer, out _)) await ShareAsync(peer, again: true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Could not hand the routing key round again");
        }
    }

    private async Task ShareAsync(string peer, bool again)
    {
        if (string.IsNullOrEmpty(peer) || !_signal.HasSession(peer)) return;
        var now = DateTimeOffset.UtcNow;
        if (_lastSent.TryGetValue(peer, out var last) && (!again || now - last < Again)) return;
        _lastSent[peer] = now;
        try
        {
            var body = EncryptedPayloadCodec.Serialize(await _signal.EncryptAsync(peer, _me.RoutingKey).ConfigureAwait(false));
            var payload = new byte[Marker.Length + body.Length];
            Marker.CopyTo(payload, 0);
            body.CopyTo(payload, Marker.Length);

            // The handover itself goes on both tags: until it lands, the other end has nothing to resolve a rotating
            // address with.
            var packet = new MeshPacket
            {
                Type = PacketType.EridAnnounce,
                SourceUhid = _me.AetherTag,
                DestinationUhid = peer,
                Ttl = 1,
                Payload = payload,
            };
            if (!await _radio.SendPacketAsync(PacketSerializer.Serialize(packet)).ConfigureAwait(false))
                _lastSent.TryRemove(peer, out _);   // nothing went out: their next message tries again
        }
        catch (Exception ex)
        {
            _lastSent.TryRemove(peer, out _);
            _log?.LogWarning(ex, "Could not hand {Peer} this node's routing key", peer);
        }
    }
}
