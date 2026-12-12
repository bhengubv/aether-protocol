// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Transport.Abstractions;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A radio over a transport that can carry a call's speech and pictures as datagrams sends them that way to a peer that
/// has shown it hears them, and everything else — and media to a peer that has not — over the connection as before.
/// </summary>
public sealed class MediaDatagramRoutingTests
{
    private const string Peer = "ERID-PEER";

    private static (TransportRadio Radio, MediaTransport Transport) Radio(bool hears)
    {
        var transport = new MediaTransport { Hears = hears };
        var radio = new TransportRadio(transport, "ERID-ME");
        transport.Link(Peer);
        return (radio, transport);
    }

    [Theory]
    [InlineData(SendLane.RealTime, true)]
    [InlineData(SendLane.Video, false)]
    public async Task Speech_and_pictures_go_as_datagrams_to_a_peer_that_hears_them(SendLane lane, bool speech)
    {
        var (radio, transport) = Radio(hears: true);

        Assert.True(await radio.SendToAsync(Peer, [1, 2, 3], lane));

        var sent = Assert.Single(transport.Datagrams);
        Assert.Equal(speech, sent.Speech);
        Assert.Empty(transport.Connection);
    }

    /// <summary>A call's control, what a person is waiting on, and files keep the connection: they must arrive, in order.</summary>
    [Theory]
    [InlineData(SendLane.Control)]
    [InlineData(SendLane.Interactive)]
    [InlineData(SendLane.Bulk)]
    public async Task Everything_else_goes_over_the_connection(SendLane lane)
    {
        var (radio, transport) = Radio(hears: true);

        Assert.True(await radio.SendToAsync(Peer, [1, 2, 3], lane));

        Assert.Single(transport.Connection);
        Assert.Empty(transport.Datagrams);
    }

    /// <summary>A peer on an older build, or a network that drops UDP: its speech goes over the connection as it always did.</summary>
    [Fact]
    public async Task Media_to_a_peer_that_has_not_shown_it_hears_datagrams_goes_over_the_connection()
    {
        var (radio, transport) = Radio(hears: false);

        Assert.True(await radio.SendToAsync(Peer, [1, 2, 3], SendLane.RealTime));

        Assert.Single(transport.Connection);
        Assert.Empty(transport.Datagrams);
    }

    [Fact]
    public async Task Media_the_datagrams_will_not_take_goes_over_the_connection()
    {
        var (radio, transport) = Radio(hears: true);
        transport.Takes = false;

        Assert.True(await radio.SendToAsync(Peer, [1, 2, 3], SendLane.Video));

        Assert.Single(transport.Connection);
    }

    /// <summary>A transport with a connection and, beside it, datagrams for media.</summary>
    private sealed class MediaTransport : ITransportService, IMediaDatagrams
    {
        public bool Hears { get; set; }
        public bool Takes { get; set; } = true;
        public List<(string Peer, byte[] Data)> Connection { get; } = [];
        public List<(string Peer, byte[] Data, bool Speech)> Datagrams { get; } = [];

        public string Name => "Wi-Fi";
        public bool IsAvailable => true;
        public long MaxBandwidthBps => 100_000_000;
        public int MaxRangeMeters => 50;
        public int PowerCostRelative => 1;
        public int MaxConcurrentPeers => 16;

        public event Action<string, byte[]>? DataReceived;
        public event Action<string>? PeerLinked;

        public void Link(string peer) { _ = DataReceived; PeerLinked?.Invoke(peer); }

        public Task<bool> SendAsync(string peerUhid, byte[] data, CancellationToken cancellationToken = default)
        {
            Connection.Add((peerUhid, data));
            return Task.FromResult(true);
        }

        public Task<bool> SendStreamAsync(string peerUhid, Stream stream, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public bool IsConnected(string peerUhid) => peerUhid == Peer;
        public IReadOnlyCollection<string> ConnectedPeers => [Peer];

        public bool CanSendMedia(string peer) => Hears;

        public bool SendMedia(string peer, byte[] packet, bool speech)
        {
            if (!Takes) return false;
            Datagrams.Add((peer, packet, speech));
            return true;
        }
    }
}
