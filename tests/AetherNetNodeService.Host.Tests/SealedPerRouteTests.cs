// SPDX-License-Identifier: MIT

using System.Text;
using AetherNet.Protocol;
using AetherNetNodeService.Host;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A message sent over every route — a call's goodbye — is sealed once for each route, never handed to two as the same
/// sealed bytes (<see cref="EncryptedMeshSender.SendOverEveryRouteAsync"/>).
/// </summary>
/// <remarks>
/// A sealed message the session has opened once does not open again: the ratchet has moved past it. The same sealed bytes
/// arriving over two radios would reach the other phone as one goodbye and one message that will not open, which it
/// reads as a broken session and repairs.
/// </remarks>
public sealed class SealedPerRouteTests
{
    private const string Me = "QAVYZ-K8YFY";
    private const string Them = "KSQMM-T9G3E";

    /// <summary>Two routes to them, each asking for a copy of its own.</summary>
    private sealed class TwoRoutes : AetherNet.Routing.IMeshSender
    {
        public List<MeshPacket> Copies { get; } = [];

        public string LocalUhid => Me;

        public Task<bool> SendAsync(MeshPacket packet, string nextHopUhid, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<int> BroadcastAsync(MeshPacket packet, CancellationToken cancellationToken = default)
            => Task.FromResult(1);

        public async Task<int> SendOverEveryRouteAsync(
            string toUhid, Func<CancellationToken, Task<MeshPacket?>> packetFor, CancellationToken cancellationToken = default)
        {
            for (var route = 0; route < 2; route++)
            {
                if (await packetFor(cancellationToken) is { } copy) Copies.Add(copy);
            }

            return Copies.Count;
        }
    }

    private static MeshPacket AGoodbyeTo(string peer) => new()
    {
        Type = PacketType.VoiceSignaling,
        SourceUhid = Me,
        DestinationUhid = peer,
        Ttl = 7,
        Payload = Encoding.UTF8.GetBytes("""{"kind":"hangup"}"""),
    };

    [Fact]
    public async Task Each_route_gets_a_copy_sealed_on_its_own()
    {
        var routes = new TwoRoutes();
        var signal = new FakeSignalProtocol();
        signal.OpenSessionWith(Them);
        var goodbye = AGoodbyeTo(Them);

        var took = await new EncryptedMeshSender(routes, signal)
            .SendOverEveryRouteAsync(Them, _ => Task.FromResult<MeshPacket?>(goodbye));

        Assert.Equal(2, took);
        Assert.Equal(2, signal.Encrypted.Count);   // sealed twice: one message for each copy
        Assert.All(signal.Encrypted, sealedFor => Assert.Equal(Them, sealedFor.Item1));
        Assert.False(ReferenceEquals(routes.Copies[0], routes.Copies[1]), "one sealed packet handed to two routes");
        Assert.All(routes.Copies, copy => Assert.NotEqual(goodbye.Payload, copy.Payload));
    }

    /// <summary>No session with them: nothing can be sealed, so nothing goes on any route.</summary>
    [Fact]
    public async Task With_no_session_nothing_goes_on_any_route()
    {
        var routes = new TwoRoutes();

        var took = await new EncryptedMeshSender(routes, new FakeSignalProtocol())
            .SendOverEveryRouteAsync(Them, _ => Task.FromResult<MeshPacket?>(AGoodbyeTo(Them)));

        Assert.Equal(0, took);
        Assert.Empty(routes.Copies);
    }
}
