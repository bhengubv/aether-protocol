// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Text;
using AetherNet.Messaging;
using AetherNet.Protocol;
using AetherNet.Security.Services;
using Microsoft.Extensions.Logging;

namespace AetherNetService;

/// <summary>
/// A contact learns, inside the session the two just built, the key this node's rotating addresses come from, and this
/// node learns theirs: from then on the radio addresses each by a rotating address instead of their tag
/// (PRIVACY_HARDENING_DESIGN T2). Chat did this only for its own conversations, into a directory the radio never read.
/// This is the node's, for every session it builds, in chat's format so whichever end sent it is answered.
/// </summary>
internal sealed class RoutingKeyShare
{
    // Chat's marker for the same handover (ChatService.CircleMarker).
    private static readonly byte[] Marker = Encoding.UTF8.GetBytes("XQ7F3KCIR");

    private readonly IIdentityService _me;
    private readonly CircleDirectory _circle;
    private readonly ISignalProtocolService _signal;
    private readonly IRadioMesh _radio;
    private readonly ILogger? _log;
    private readonly ConcurrentDictionary<string, byte> _shared = new(StringComparer.Ordinal);

    public RoutingKeyShare(IIdentityService me, CircleDirectory circle, ISignalProtocolService signal, IRadioMesh radio,
        ILogger<RoutingKeyShare>? log = null)
    {
        _me = me ?? throw new ArgumentNullException(nameof(me));
        _circle = circle ?? throw new ArgumentNullException(nameof(circle));
        _signal = signal ?? throw new ArgumentNullException(nameof(signal));
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _log = log;
    }

    /// <summary>Hand <paramref name="peer"/> this node's key, once: the key does not rotate, only what comes of it.</summary>
    public async Task ShareAsync(string peer)
    {
        if (string.IsNullOrEmpty(peer) || !_signal.HasSession(peer) || !_shared.TryAdd(peer, 0)) return;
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
                _shared.TryRemove(peer, out _);   // nothing went out: the next session or key from them tries again
        }
        catch (Exception ex)
        {
            _shared.TryRemove(peer, out _);
            _log?.LogWarning(ex, "Could not hand {Peer} this node's routing key", peer);
        }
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

    /// <summary>A contact's key arrived: learn it, and answer with this node's, so each can find the other.</summary>
    public async Task ReceiveAsync(MeshPacket packet, CancellationToken cancellationToken)
    {
        var from = packet.SourceUhid;
        var payload = packet.Payload;
        if (string.IsNullOrEmpty(from) || payload is null || payload.Length <= Marker.Length
            || !payload.AsSpan(0, Marker.Length).SequenceEqual(Marker)) return;

        try
        {
            var sealedKey = EncryptedPayloadCodec.Deserialize(payload.AsSpan(Marker.Length).ToArray());
            var key = await _signal.DecryptAsync(from, sealedKey, cancellationToken).ConfigureAwait(false);
            if (key.Length == 0) return;
            _circle.Learn(from, key);
            _radio.IdentifyPeer(from);
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Could not open a routing key from {Peer}", from);
            return;
        }

        await ShareAsync(from).ConfigureAwait(false);
    }
}
