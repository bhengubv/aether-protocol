// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Protocol;
using AetherNetNodeService.Host.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A packet goes to the person it is for (<see cref="RadioMesh.SendPacketAsync(byte[], SendLane)"/>).
/// </summary>
/// <remarks>
/// Every radio used to send to its own main peer — whoever linked last — whatever the packet was addressed to, and the
/// widest linked radio took everything. With two peers linked, a message reached the one it was for only by luck, and
/// the other dropped it after the sender had counted it sent (found 2026-12-04, while pairing devices).
/// </remarks>
public sealed class RadioMeshRoutingTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Ana = "7RB9G-97RTG";
    private const string Ben = "Y6TK9-EW9KK";
    private const string Cai = "M4QZ1-T8WXP";

    [Fact]
    public async Task A_packet_goes_to_the_peer_it_is_for_not_to_whoever_linked_last()
    {
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ana, Ben);   // Ben linked last
        var mesh = new Mesh(network);

        Assert.True(await mesh.SendPacketAsync(PacketFor(Ana)));

        Assert.Equal([Ana], network.Sent);
    }

    [Fact]
    public async Task A_packet_for_someone_on_a_slower_radio_goes_there_not_to_the_fast_radios_peer()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(direct, network);

        Assert.True(await mesh.SendPacketAsync(PacketFor(Ben)));

        Assert.Empty(direct.Sent);
        Assert.Equal([Ben], network.Sent);
    }

    [Fact]
    public async Task A_packet_for_someone_held_on_two_radios_goes_on_the_wider()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Ben);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(network, direct);

        Assert.True(await mesh.SendPacketAsync(PacketFor(Ben)));

        Assert.Equal([Ben], direct.Sent);
        Assert.Empty(network.Sent);
    }

    /// <summary>A relay may carry it, or the link has not said who it is yet: as before, the widest radio's peer.</summary>
    [Fact]
    public async Task A_packet_for_someone_no_linked_radio_can_name_goes_as_before()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(direct, network);

        Assert.True(await mesh.SendPacketAsync(PacketFor(Ana)));

        Assert.Equal([Cai], direct.Sent);
        Assert.Empty(network.Sent);
    }

    [Fact]
    public async Task A_broadcast_goes_as_before()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(direct, network);

        Assert.True(await mesh.SendPacketAsync(PacketFor("")));

        Assert.Equal([Cai], direct.Sent);
    }

    /// <summary>Their link is there and the send to them failed: said as a failure, not handed to somebody else.</summary>
    [Fact]
    public async Task A_packet_whose_person_is_linked_but_cannot_be_sent_to_is_not_handed_to_another()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ben) { Refusing = { Ben } };
        var mesh = new Mesh(direct, network);

        Assert.False(await mesh.SendPacketAsync(PacketFor(Ben)));

        Assert.Empty(direct.Sent);
        Assert.Empty(network.Sent);
    }

    // ── a message: to its person, or not at all ───────────────────────────────

    /// <summary>
    /// 5 December: AngelDust's word to PixieDust — locked, off the mesh — went to the Redmi12, the phone on the link, and
    /// was counted sent; the Redmi12 had nowhere to carry it, and PixieDust never heard. A message is not handed to
    /// anyone else as if they were its person: the send says it did not go, and the store-and-forward layer keeps it.
    /// </summary>
    [Fact]
    public async Task A_message_for_someone_no_linked_radio_holds_is_not_handed_to_another_phone()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(direct, network);

        Assert.False(await mesh.SendPacketToPersonAsync(PacketFor(Ana)));

        Assert.Empty(direct.Sent);
        Assert.Empty(network.Sent);
    }

    [Fact]
    public async Task A_message_for_someone_linked_goes_to_them()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai);
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ana, Ben);
        var mesh = new Mesh(direct, network);

        Assert.True(await mesh.SendPacketToPersonAsync(PacketFor(Ana)));

        Assert.Empty(direct.Sent);
        Assert.Equal([Ana], network.Sent);
    }

    /// <summary>A message, its receipt and a store-and-forward bundle go to their person only; first contact goes as ever.</summary>
    [Theory]
    [InlineData(PacketType.Data, true)]
    [InlineData(PacketType.Ack, true)]
    [InlineData(PacketType.DtnBundle, true)]
    [InlineData(PacketType.DtnCustodyAck, true)]
    [InlineData(PacketType.DtnDeliveryReceipt, true)]
    [InlineData(PacketType.PreKeyRequest, false)]
    [InlineData(PacketType.PreKeyResponse, false)]
    [InlineData(PacketType.Hello, false)]
    [InlineData(PacketType.RouteRequest, false)]
    public async Task The_messaging_cores_sender_sends_a_message_to_its_person_only(PacketType type, bool personOnly)
    {
        var radio = new FakeRadioMesh(Me) { Peer = new FakeRadioMesh(Ben) };
        radio.Link();
        var sender = new RadioMeshSender(Me, radio);

        await sender.SendAsync(new MeshPacket { Type = type, SourceUhid = Me, DestinationUhid = Ana, Payload = [1] }, Ana);

        Assert.Equal(personOnly ? 1 : 0, radio.SentToPerson.Count);
        Assert.Single(radio.Sent);
    }

    [Fact]
    public async Task A_broadcast_from_the_messaging_core_goes_to_whoever_is_linked()
    {
        var radio = new FakeRadioMesh(Me) { Peer = new FakeRadioMesh(Ben) };
        radio.Link();
        var sender = new RadioMeshSender(Me, radio);

        Assert.True(await sender.SendAsync(new MeshPacket { Type = PacketType.Data, SourceUhid = Me, DestinationUhid = "", Payload = [1] }, ""));

        Assert.Empty(radio.SentToPerson);
    }

    // ── who is linked: everyone, on every radio ───────────────────────────────

    [Fact]
    public void Everyone_linked_on_every_radio_is_listed_by_tag()
    {
        var mesh = new Mesh(new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai), new LinkedRadio("Wi-Fi", 100_000_000, Ana, Ben));

        Assert.Equal(new[] { Ana, Ben, Cai }.Order(), mesh.LinkedPeople.Order());
    }

    [Fact]
    public void A_link_that_has_not_said_who_it_is_is_not_listed()
    {
        var mesh = new Mesh(new LinkedRadio("BLE", 1_000_000, "NTRMPDXC7NZ8R8ZT"));

        Assert.Empty(mesh.LinkedPeople);
    }

    /// <summary>
    /// The store-and-forward layer delivers a kept message straight to its person when they are linked; it used to be told
    /// of the main radio's last peer only, so a person second on the same network waited for a carrier.
    /// </summary>
    [Fact]
    public void The_store_and_forward_layer_is_told_of_everyone_linked()
    {
        var mesh = new Mesh(new LinkedRadio("Wi-Fi Direct", 250_000_000, Cai), new LinkedRadio("Wi-Fi", 100_000_000, Ana, Ben));

        var peers = new RadioMeshSender(Me, mesh).GetConnectedPeers();

        Assert.Equal(new[] { Ana, Ben, Cai }.Order(), peers.Select(p => p.Uhid).Order());
    }

    // ── whose message opened: named on its own link, never on someone else's ──

    /// <summary>Rotating wire addresses, as BLE, Wi-Fi Direct and Wi-Fi Aware name a link: they say nothing about who.</summary>
    private const string WireOne = "N15XN2VSGGV0SAMC";
    private const string WireTwo = "NR3FJ9EAEPVB3ZF7";

    /// <summary>
    /// 13 December 2026, three phones on one Wi-Fi: PixieDust's call opened on the Redmi 12 while AngelDust's link was the
    /// Wi-Fi radio's main one, and AngelDust's link was learned as PixieDust. The Redmi 12's answer, speech and pictures
    /// for PixieDust all went to AngelDust, which could open none of them, and PixieDust rang out after 45 s.
    /// </summary>
    [Fact]
    public async Task A_message_that_opens_from_one_person_on_a_network_does_not_send_what_is_theirs_to_another()
    {
        var network = new LinkedRadio("Wi-Fi", 100_000_000, Ana, Ben) { Main = Ana };
        var mesh = new Mesh(network);

        mesh.IdentifyPeer(Ben);

        Assert.True(await mesh.SendPacketToPersonAsync(PacketFor(Ben)));
        Assert.True(await mesh.SendPacketAsync(PacketFor(Ben), SendLane.RealTime));
        Assert.True(await mesh.SendToPeerAsync(Ben, PacketFor(Ben), SendLane.Video));
        Assert.Equal([Ben, Ben, Ben], network.Sent);
    }

    [Fact]
    public void Everyone_on_a_network_is_still_themselves_after_a_message_from_one_of_them_opens()
    {
        var mesh = new Mesh(new LinkedRadio("Wi-Fi", 100_000_000, Ana, Ben) { Main = Ana });

        mesh.IdentifyPeer(Ben);

        Assert.Equal(new[] { Ana, Ben }.Order(), mesh.LinkedPeople.Order());
        Assert.Equal(Ana, mesh.PeerTag);
        Assert.True(mesh.IsReachable(Ana));
        Assert.True(mesh.IsReachable(Ben));
    }

    /// <summary>
    /// Several unnamed links on one radio, as a Wi-Fi Direct group of three holds: which one the message came in on is not
    /// known, so none is named.
    /// </summary>
    [Fact]
    public async Task A_radio_holding_several_unnamed_links_names_none_of_them_after_whoever_wrote()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, WireOne, WireTwo);
        var mesh = new Mesh(direct);

        mesh.IdentifyPeer(Ben);

        Assert.Empty(mesh.LinkedPeople);
        Assert.False(mesh.IsReachable(Ben));
        Assert.False(await mesh.SendPacketToPersonAsync(PacketFor(Ben)));
        Assert.Empty(direct.Sent);
    }

    /// <summary>One unnamed link on a radio: the message that opened came in on it, and it is named, as it always was.</summary>
    [Fact]
    public async Task A_lone_unnamed_link_is_named_by_the_message_that_opens()
    {
        var ble = new LinkedRadio("BLE", 1_000_000, WireOne);
        var mesh = new Mesh(ble);

        mesh.IdentifyPeer(Ben);

        Assert.Equal([Ben], mesh.LinkedPeople);
        Assert.True(await mesh.SendPacketToPersonAsync(PacketFor(Ben)));
        Assert.Equal([WireOne], ble.Sent);
    }

    /// <summary>A person's own link, named by their tag, goes before an address that was only learned as them.</summary>
    [Fact]
    public async Task A_persons_own_link_goes_before_an_address_learned_as_them()
    {
        var direct = new LinkedRadio("Wi-Fi Direct", 250_000_000, WireOne);
        var mesh = new Mesh(direct);
        mesh.IdentifyPeer(Ben);
        direct.Add(Ben);
        direct.Main = WireOne;

        Assert.True(await mesh.SendPacketToPersonAsync(PacketFor(Ben)));

        Assert.Equal([Ben], direct.Sent);
    }

    private static byte[] PacketFor(string to) => PacketSerializer.Serialize(new MeshPacket
    {
        Type = PacketType.Data,
        SourceUhid = Me,
        DestinationUhid = to,
        Payload = [1, 2, 3],
    });

    private sealed class Mesh : RadioMesh
    {
        public Mesh(params IRadio[] radios)
            : base(new FakeIdentity(Me), NullLogger.Instance, circle: null, switches: null)
        {
            foreach (var radio in radios) Register(radio);
        }
    }

    /// <summary>
    /// A radio holding links to several peers, named by tag as the network both are on names them; its own main peer is
    /// whoever linked last, as the real radios' is.
    /// </summary>
    private sealed class LinkedRadio(string name, long bandwidth, params string[] linked) : IRadio
    {
        private readonly List<string> _linked = [.. linked];

        public string Name => name;
        public bool IsAvailable => true;
        public long MaxBandwidthBps => bandwidth;
        public bool IsLinked => _linked.Count > 0;
        public string? PeerTag => Main ?? (_linked.Count > 0 ? _linked[^1] : null);
        public IReadOnlyCollection<string> Peers => _linked;

        /// <summary>The main peer, where a test says which; otherwise whoever linked last.</summary>
        public string? Main { get; set; }

        /// <summary>Peers a send to fails for.</summary>
        public HashSet<string> Refusing { get; } = [];

        /// <summary>Whom each packet went to, in order.</summary>
        public List<string> Sent { get; } = [];

        /// <summary>Another link comes up, after the ones already held.</summary>
        public void Add(string peer) => _linked.Add(peer);

        public void Link() { }

        public Task<bool> SendAsync(byte[] data)
            => PeerTag is { } main ? SendToAsync(main, data, SendLane.Interactive) : Task.FromResult(false);

        public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane)
        {
            if (!_linked.Contains(peerAddress) || Refusing.Contains(peerAddress)) return Task.FromResult(false);
            Sent.Add(peerAddress);
            return Task.FromResult(true);
        }

        public void Stop() { }

        public event Action<string>? PeerLinked { add { } remove { } }
        public event Action<string, byte[]>? DataReceived { add { } remove { } }
        public event Action<string>? Status { add { } remove { } }
    }
}
