// SPDX-License-Identifier: MIT

using AetherNet.Identity;
using AetherNet.Mesh;
using AetherNet.Messaging;
using AetherNet.Messaging.Models;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;
using MeshNodeMessaging = AetherNetService.MeshNodeMessaging;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// An app's messages, held by AetherNetService until there is a session and a path (<see cref="MeshNodeMessaging"/>).
/// 5 December: AngelDust held two messages for the Redmi12 124 times each — an app trying again every half minute for an
/// hour — and sent all 248 the moment a session came up.
/// </summary>
public class MeshNodeMessagingTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Redmi = "YVPZ1-WRZ6M";

    [Fact]
    public async Task A_message_an_app_sends_again_while_it_is_held_is_held_once_and_sent_once()
    {
        var core = new GatedMessaging();
        var radio = new FakeRadioMesh(Me) { PeerLabel = Redmi };
        using var node = NewNode(core, radio);
        var id = Guid.NewGuid();

        for (var i = 0; i < 124; i++)
            Assert.Equal(OutboundResult.Queued, await node.SendAsync(AetherNetTag.Parse(Redmi), new byte[] { 1, 2, (byte)i }, id));

        core.Open = true;
        radio.Link();   // the link comes up: what is held goes

        await Until(() => core.Delivered.Count >= 1);
        await Task.Delay(200);
        var sent = Assert.Single(core.Delivered);
        Assert.Equal(id, sent.Message.Id);
        Assert.Equal(new byte[] { 1, 2, 123 }, sent.Payload);   // the latest copy the app sent
    }

    [Fact]
    public async Task Different_messages_held_for_one_person_each_go_once_in_order()
    {
        var core = new GatedMessaging();
        var radio = new FakeRadioMesh(Me) { PeerLabel = Redmi };
        using var node = NewNode(core, radio);
        var (first, second, third) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        foreach (var id in new[] { first, second, first, third, second })
            await node.SendAsync(AetherNetTag.Parse(Redmi), new byte[] { 7 }, id);

        core.Open = true;
        radio.Link();

        await Until(() => core.Delivered.Count >= 3);
        await Task.Delay(200);
        Assert.Equal(new[] { first, second, third }, core.Delivered.Select(d => d.Message.Id));
    }

    private static MeshNodeMessaging NewNode(IMessagingService core, IRadioMesh radio)
    {
        var keeper = new MeshSessionKeeper(new FakeIdentity(Me), new FakeSignalProtocol(),
            new AetherNet.PreKeys.PreKeyExchangeService(new RadioMeshSender(Me, radio)), core);
        return new MeshNodeMessaging(core, keeper, radio);
    }

    private static async Task Until(Func<bool> done)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!done())
        {
            if (DateTime.UtcNow > until) Assert.Fail("It did not happen within five seconds.");
            await Task.Delay(20);
        }
    }

    /// <summary>The reliable core, refusing every send until there is a session (<see cref="Open"/>).</summary>
    private sealed class GatedMessaging : IMessagingService
    {
        public bool Open { get; set; }
        public List<(MeshMessage Message, byte[] Payload)> Delivered { get; } = [];

#pragma warning disable CS0067 // what the messaging contract carries and this test does not raise
        public event EventHandler<MeshMessage>? MessageReceived;
        public event EventHandler<DeliveryReceipt>? DeliveryConfirmed;
        public event EventHandler<string>? SessionRequired;
        public event EventHandler<string>? DecryptFailed;
#pragma warning restore CS0067

        public Task<bool> SendAsync(MeshMessage message, byte[] plaintext, CancellationToken cancellationToken = default)
        {
            if (!Open) return Task.FromResult(false);
            lock (Delivered) Delivered.Add((message, plaintext));
            return Task.FromResult(true);
        }

        public Task HandleAsync(AetherNet.Protocol.MeshPacket packet, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> ProcessOutboxAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<IReadOnlyList<MeshMessage>> GetInboxAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<MeshMessage>>([]);
        public Task<IReadOnlyList<MeshMessage>> GetOutboxAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<MeshMessage>>([]);
    }
}
