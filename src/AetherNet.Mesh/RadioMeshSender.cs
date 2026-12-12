// SPDX-License-Identifier: MIT

using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Routing;

namespace AetherNet.Mesh;

/// <summary>
/// Bridges the packet-level <see cref="IMeshSender"/> (consumed by the directory + content services)
/// onto a real over-the-air radio via <see cref="IRadioMesh"/>. There is exactly one linked peer on a
/// phone-to-phone radio, so every send — broadcast or unicast — is just "push these bytes to the peer";
/// the next-hop UHID is irrelevant on a one-hop link. Inbound bytes arrive on
/// <see cref="IRadioMesh.PacketReceived"/> and are dispatched by the mesh-web node, not here.
/// </summary>
public sealed class RadioMeshSender : IMeshSender
{
    private readonly IRadioMesh _radio;

    public RadioMeshSender(string localUhid, IRadioMesh radio)
    {
        LocalUhid = localUhid;
        _radio = radio;
    }

    public string LocalUhid { get; }
    public string? LocalGeohash => null;

    /// <summary>
    /// Everyone linked right now, on every radio (<see cref="IRadioMesh.LinkedPeople"/>): the store-and-forward layer
    /// delivers a kept message straight to its person when they are among them.
    /// </summary>
    public IReadOnlyList<PeerInfo> GetConnectedPeers() =>
        _radio.LinkedPeople
            .Select(person => new PeerInfo
            {
                Uhid = person,
                TransportType = _radio.SelectedRadio,
                // Every AetherNet phone runs the store-and-forward stack, so a peer we can reach is a
                // peer that can carry a bundle onward. Advertising that is what lets the delay-tolerant
                // layer hand a message for an absent friend to whoever happens to be here now.
                Capabilities = NodeCapabilities.DtnCarrier,
            })
            .ToList();

    /// <summary>
    /// A message — and its receipt, and a store-and-forward bundle — goes to the person it is addressed to or not at all,
    /// so that "sent" means they got it and a message whose person is not here goes to the store-and-forward layer
    /// (<see cref="IRadioMesh.SendPacketToPersonAsync"/> says what happened when it did not). Everything else — first
    /// contact, keys asked for, routes — goes as it always has, to whoever is linked, which a relay may carry on.
    /// </summary>
    public Task<bool> SendAsync(MeshPacket packet, string nextHopUhid, CancellationToken cancellationToken = default)
    {
        var bytes = PacketSerializer.Serialize(packet);
        return ToThePersonOnly(packet) ? _radio.SendPacketToPersonAsync(bytes) : _radio.SendPacketAsync(bytes);
    }

    /// <summary>Whether a packet must reach the person it names and nobody else.</summary>
    public static bool ToThePersonOnly(MeshPacket packet) =>
        !string.IsNullOrEmpty(packet.DestinationUhid)
        && packet.Type is PacketType.Data or PacketType.Ack
            or PacketType.DtnBundle or PacketType.DtnCustodyAck or PacketType.DtnDeliveryReceipt;

    public async Task<int> BroadcastAsync(MeshPacket packet, CancellationToken cancellationToken = default)
        => await _radio.SendPacketAsync(PacketSerializer.Serialize(packet)).ConfigureAwait(false) ? 1 : 0;

    /// <summary>Every linked radio that holds them gets a copy of its own (<see cref="IRadioMesh.SendToPersonOnEveryRadioAsync"/>).</summary>
    public Task<int> SendOverEveryRouteAsync(
        string toUhid, Func<CancellationToken, Task<MeshPacket?>> packetFor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packetFor);
        return _radio.SendToPersonOnEveryRadioAsync(
            toUhid,
            async c => await packetFor(c).ConfigureAwait(false) is { } packet ? PacketSerializer.Serialize(packet) : null,
            cancellationToken);
    }
}
