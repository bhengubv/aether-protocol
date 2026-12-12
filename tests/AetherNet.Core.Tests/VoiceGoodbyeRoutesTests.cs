// SPDX-License-Identifier: MIT

using System.Text.Json;
using AetherNet.Core.Tests.Fakes;
using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Routing;
using AetherNet.Voice;
using AetherNet.Voice.Models;
using Xunit;

namespace AetherNet.Core.Tests;

/// <summary>
/// A call's goodbye goes over every route that reaches the other phone, each copy made on its own.
/// </summary>
/// <remarks>
/// It went the ordinary way only, over the one radio carrying the call. Over Wi-Fi Aware that radio stalled, the goodbye
/// and every repeat of it waited there, and the other phone stayed in a call this one had left (PixieDust and AngelDust,
/// 2026-12-12).
/// </remarks>
public sealed class VoiceGoodbyeRoutesTests
{
    private const string Local = "local-uhid";
    private const string Remote = "remote-uhid";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Fact]
    public async Task A_goodbye_goes_over_every_route_each_copy_its_own()
    {
        var sender = new RoutesSender(Local, routes: 2);
        var svc = await ConnectedCallAsync(sender);
        var call = svc.CallId;
        sender.Ordinary.Clear();

        await svc.Service.HangupAsync(call);

        Assert.Equal(2, sender.Copies.Count);
        Assert.False(ReferenceEquals(sender.Copies[0], sender.Copies[1]), "one packet handed to two routes");
        Assert.All(sender.Copies, copy =>
        {
            Assert.Equal(Remote, copy.DestinationUhid);
            var goodbye = JsonSerializer.Deserialize<VoiceSignalingMessage>(copy.Payload, JsonOptions)!;
            Assert.Equal(SignalingKind.Hangup, goodbye.Kind);
            Assert.Equal(call, goodbye.CallId);
        });
        Assert.Empty(Hangups(sender.Ordinary));
    }

    [Fact]
    public async Task With_no_route_to_them_directly_the_goodbye_goes_the_ordinary_way()
    {
        var sender = new RoutesSender(Local, routes: 0);
        var svc = await ConnectedCallAsync(sender);
        sender.Ordinary.Clear();

        await svc.Service.HangupAsync(svc.CallId);

        Assert.Empty(sender.Copies);
        Assert.Single(Hangups(sender.Ordinary));
    }

    [Fact]
    public async Task The_goodbye_said_again_goes_over_every_route_too()
    {
        var sender = new RoutesSender(Local, routes: 2);
        var svc = await ConnectedCallAsync(sender, again: [TimeSpan.FromMilliseconds(30)]);
        sender.Ordinary.Clear();

        await svc.Service.HangupAsync(svc.CallId);
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (sender.Copies.Count < 4 && DateTime.UtcNow < until) await Task.Delay(10);

        Assert.Equal(4, sender.Copies.Count);   // said twice, over two routes each
        Assert.Empty(Hangups(sender.Ordinary));
    }

    private static async Task<(VoiceCallService Service, Guid CallId)> ConnectedCallAsync(
        RoutesSender sender, IReadOnlyList<TimeSpan>? again = null)
    {
        var svc = new VoiceCallService(sender, new RoutingService(sender)) { GoodbyeAgainAfter = again ?? [] };
        var session = await svc.PlaceAsync(Remote, ["opus"]);
        await svc.HandleAsync(new MeshPacket
        {
            Type = PacketType.VoiceSignaling,
            SourceUhid = Remote,
            DestinationUhid = Local,
            Payload = JsonSerializer.SerializeToUtf8Bytes(new VoiceSignalingMessage
            {
                Kind = SignalingKind.Answer,
                CallId = session.Id,
                FromUhid = Remote,
                ToUhid = Local,
                SelectedCodec = "opus",
                SampleRateHz = 16_000,
            }, JsonOptions),
        });

        Assert.Equal(CallState.Connected, session.State);
        return (svc, session.Id);
    }

    private static List<VoiceSignalingMessage> Hangups(FakeMeshSender sender) =>
        sender.Broadcasts.Concat(sender.Unicasts.Select(u => u.Packet))
            .Where(p => p.Type == PacketType.VoiceSignaling)
            .Select(p => JsonSerializer.Deserialize<VoiceSignalingMessage>(p.Payload, JsonOptions)!)
            .Where(m => m.Kind == SignalingKind.Hangup)
            .ToList();

    /// <summary>
    /// A sender that reaches the other phone over a set number of routes, asking for a copy per route, and sends
    /// everything else the ordinary way.
    /// </summary>
    private sealed class RoutesSender : IMeshSender
    {
        private readonly int _routes;

        public RoutesSender(string localUhid, int routes)
        {
            _routes = routes;
            Ordinary = new FakeMeshSender(localUhid);
            Ordinary.AddPeer(new PeerInfo { Uhid = Remote });
        }

        public FakeMeshSender Ordinary { get; }

        /// <summary>Every copy handed to a route, in order.</summary>
        public List<MeshPacket> Copies { get; } = [];

        public string LocalUhid => Ordinary.LocalUhid;

        public IReadOnlyList<PeerInfo> GetConnectedPeers() => Ordinary.GetConnectedPeers();

        public Task<bool> SendAsync(MeshPacket packet, string nextHopUhid, CancellationToken cancellationToken = default)
            => Ordinary.SendAsync(packet, nextHopUhid, cancellationToken);

        public Task<int> BroadcastAsync(MeshPacket packet, CancellationToken cancellationToken = default)
            => Ordinary.BroadcastAsync(packet, cancellationToken);

        public async Task<int> SendOverEveryRouteAsync(
            string toUhid, Func<CancellationToken, Task<MeshPacket?>> packetFor, CancellationToken cancellationToken = default)
        {
            var took = 0;
            for (var i = 0; i < _routes; i++)
            {
                if (await packetFor(cancellationToken) is not { } copy) break;
                lock (Copies) Copies.Add(copy);
                took++;
            }

            return took;
        }
    }
}
