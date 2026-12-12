// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Protocol;
using AetherNetNodeService.Host.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A call on a phone with two radios linked to the other phone (<see cref="RadioMesh"/>): kept on the radio carrying it
/// while that radio copes, and what the radios throw away counted once, whichever one carries.
/// </summary>
/// <remarks>
/// PixieDust and AngelDust, on the same Wi-Fi and linked over Wi-Fi Aware as well (2026-12-12). The call went back and
/// forth between the two; each move back to Aware counted Aware's old drops again, so 56 dropped frames were counted as
/// 147; every count halved the picture, and the camera went off 32 seconds in.
/// </remarks>
public sealed class RadioMeshCarryingTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Ana = "7RB9G-97RTG";

    [Fact]
    public void A_call_moving_between_radios_counts_each_dropped_frame_once()
    {
        var aware = new MeteredRadio("Wi-Fi Aware", 50_000_000, Ana);
        var wifi = new MeteredRadio("Wi-Fi", 100_000_000, Ana) { IsLinked = false };
        var mesh = new Mesh(aware, wifi);

        // On Wi-Fi Aware the pictures back up once, and seven frames go.
        aware.Quality.RecordDropped(7);
        Assert.Equal(7, mesh.LinkDrops);

        // Wi-Fi comes up, wider, and carries: the seven are still seven, not none.
        wifi.IsLinked = true;
        Assert.Equal(7, mesh.LinkDrops);

        // Back on Aware: still seven, not seven more.
        wifi.IsLinked = false;
        Assert.Equal(7, mesh.LinkDrops);

        // And a frame thrown away on either is counted, once.
        wifi.IsLinked = true;
        wifi.Quality.RecordDropped(2);
        Assert.Equal(9, mesh.LinkDrops);
    }

    [Fact]
    public void A_radio_that_lets_go_keeps_its_drops_counted()
    {
        var aware = new MeteredRadio("Wi-Fi Aware", 50_000_000, Ana);
        var mesh = new Mesh(aware);

        aware.Quality.RecordDropped(5);
        aware.IsLinked = false;

        // Otherwise the count falls when the radio lets go and jumps when it links again, and the jump reads as five lost.
        Assert.Equal(5, mesh.LinkDrops);
    }

    [Fact]
    public async Task A_call_on_wifi_stays_on_wifi_while_wifi_aware_sits_idle()
    {
        var aware = new MeteredRadio("Wi-Fi Aware", 50_000_000, Ana);
        var wifi = new MeteredRadio("Wi-Fi", 100_000_000, Ana);
        var mesh = new Mesh(aware, wifi);

        // Nothing measured yet: the claims decide, and Wi-Fi carries.
        Assert.True(await mesh.SendPacketAsync(PacketFor(Ana)));
        Assert.Equal([Ana], wifi.Sent);

        // Wi-Fi has carried the call for a while, comfortably: 20 KB in the last two and a half seconds, a millisecond a
        // send. Measured, that is 64 kbps: a floor, what the call offered it.
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 20; i++)
            wifi.Quality.Record(1_000, TimeSpan.FromMilliseconds(1), sent: true, now - TimeSpan.FromMilliseconds(2_500 - (i * 125)));

        // Aware, idle, claims fifty megabits. That is set against Wi-Fi's claim, not its floor, and the call stays put.
        for (var i = 0; i < 5; i++) Assert.True(await mesh.SendPacketAsync(PacketFor(Ana)));

        Assert.Equal(6, wifi.Sent.Count);
        Assert.Empty(aware.Sent);
    }

    // ── a goodbye over every radio ───────────────────────────────────────────

    /// <summary>
    /// A goodbye goes on every linked radio that holds them, a copy of its own on each, and in the call's control lane.
    /// </summary>
    /// <remarks>
    /// Over the one radio carrying the call only, it waited behind a stalled Wi-Fi Aware link and the other phone stayed
    /// in the call (PixieDust and AngelDust, 2026-12-12). A copy of its own, because the same sealed bytes opened twice
    /// do not open, and the other phone reads that as a broken session.
    /// </remarks>
    [Fact]
    public async Task A_goodbye_goes_on_every_radio_that_holds_them_each_copy_its_own()
    {
        var aware = new MeteredRadio("Wi-Fi Aware", 50_000_000, Ana);
        var wifi = new MeteredRadio("Wi-Fi", 100_000_000, Ana);
        var mesh = new Mesh(aware, wifi);
        var made = 0;

        var took = await mesh.SendToPersonOnEveryRadioAsync(Ana, _ =>
        {
            made++;
            return Task.FromResult<byte[]?>(SignalFor(Ana));
        });

        Assert.Equal(2, took);
        Assert.Equal(2, made);
        Assert.Equal([Ana], wifi.Sent);
        Assert.Equal([Ana], aware.Sent);
        Assert.Equal([SendLane.Control], wifi.Lanes);
        Assert.Equal([SendLane.Control], aware.Lanes);
    }

    [Fact]
    public async Task A_radio_that_does_not_hold_them_gets_no_copy()
    {
        var aware = new MeteredRadio("Wi-Fi Aware", 50_000_000, Ana);
        var wifi = new MeteredRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(aware, wifi);
        var made = 0;

        var took = await mesh.SendToPersonOnEveryRadioAsync(Ana, _ =>
        {
            made++;
            return Task.FromResult<byte[]?>(SignalFor(Ana));
        });

        Assert.Equal(1, took);
        Assert.Equal(1, made);
        Assert.Empty(wifi.Sent);
    }

    /// <summary>Nobody linked holds them: nothing is made, and the caller sends the ordinary way, which a relay may carry.</summary>
    [Fact]
    public async Task With_nobody_holding_them_none_is_made_and_the_caller_goes_the_ordinary_way()
    {
        var wifi = new MeteredRadio("Wi-Fi", 100_000_000, Ben);
        var mesh = new Mesh(wifi);
        var made = 0;

        var took = await mesh.SendToPersonOnEveryRadioAsync(Ana, _ =>
        {
            made++;
            return Task.FromResult<byte[]?>(SignalFor(Ana));
        });

        Assert.Equal(0, took);
        Assert.Equal(0, made);
    }

    private const string Ben = "Y6TK9-EW9KK";

    private static byte[] SignalFor(string to) => PacketSerializer.Serialize(new MeshPacket
    {
        Type = PacketType.VoiceSignaling,
        SourceUhid = Me,
        DestinationUhid = to,
        Payload = [7],
    });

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

    /// <summary>A radio with its own link quality, linked to one peer, that can let go and link again.</summary>
    private sealed class MeteredRadio(string name, long bandwidth, string peer) : IRadio
    {
        public string Name => name;
        public bool IsAvailable => true;
        public long MaxBandwidthBps => bandwidth;
        public LinkQuality Quality { get; } = new();
        public bool IsLinked { get; set; } = true;
        public string? PeerTag => IsLinked ? peer : null;
        public IReadOnlyCollection<string> Peers => IsLinked ? [peer] : [];

        /// <summary>Whom each packet went to, in order.</summary>
        public List<string> Sent { get; } = [];

        /// <summary>The lane each packet went in, in order.</summary>
        public List<SendLane> Lanes { get; } = [];

        public void Link() { }

        public Task<bool> SendAsync(byte[] data) => SendToAsync(peer, data, SendLane.Interactive);

        public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane)
        {
            if (!IsLinked || !string.Equals(peerAddress, peer, StringComparison.Ordinal)) return Task.FromResult(false);
            Sent.Add(peerAddress);
            Lanes.Add(lane);
            return Task.FromResult(true);
        }

        public void Stop() { }

        public event Action<string>? PeerLinked { add { } remove { } }
        public event Action<string, byte[]>? DataReceived { add { } remove { } }
        public event Action<string>? Status { add { } remove { } }
    }
}
