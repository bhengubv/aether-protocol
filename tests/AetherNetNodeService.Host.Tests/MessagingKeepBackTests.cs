// SPDX-License-Identifier: MIT

using System.Text.Json;
using AetherNet.Dtn;
using AetherNet.Mesh;
using AetherNet.Messaging;
using AetherNet.Messaging.Models;
using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Routing;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A message whose person is not here is kept for store-and-forward, once (<see cref="MessagingOptions.KeepBackFor"/>).
/// Once a message for a phone that was away was no longer handed to whichever phone was linked (5 December), a chat
/// retrying two messages every half minute sealed each again — a ratchet step every time — and kept one more bundle each
/// time: 240 an hour, every one held for three days.
/// </summary>
public class MessagingKeepBackTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Away = "YVPZ1-WRZ6M";

    [Fact]
    public async Task A_message_sent_again_while_it_is_kept_for_later_is_not_sealed_or_kept_again()
    {
        var (messaging, cipher, dtn) = New(TimeSpan.FromMinutes(30));
        var id = Guid.NewGuid();

        for (var i = 0; i < 10; i++)
            Assert.True(await messaging.SendAsync(new MeshMessage { Id = id, RecipientUhid = Away }, [1, 2, 3]));

        Assert.Equal(1, cipher.Sealed);
        Assert.Single(dtn.Created);
        Assert.Empty(dtn.Forgotten);
    }

    [Fact]
    public async Task Once_the_keeping_is_over_a_message_sent_again_replaces_its_old_copy()
    {
        var (messaging, cipher, dtn) = New(TimeSpan.Zero);
        var id = Guid.NewGuid();

        for (var i = 0; i < 3; i++)
            await messaging.SendAsync(new MeshMessage { Id = id, RecipientUhid = Away }, [1, 2, 3]);

        Assert.Equal(3, cipher.Sealed);
        Assert.Equal(3, dtn.Created.Count);
        Assert.Equal(dtn.Created.Take(2), dtn.Forgotten);   // one kept copy at a time: the newest
    }

    [Fact]
    public async Task Different_messages_are_each_kept_once()
    {
        var (messaging, _, dtn) = New(TimeSpan.FromMinutes(30));
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        foreach (var id in new[] { first, second, first, second, first })
            await messaging.SendAsync(new MeshMessage { Id = id, RecipientUhid = Away }, [7]);

        Assert.Equal(2, dtn.Created.Count);
    }

    [Fact]
    public async Task A_receipt_ends_the_keeping()
    {
        var (messaging, cipher, _) = New(TimeSpan.FromMinutes(30));
        var id = Guid.NewGuid();
        await messaging.SendAsync(new MeshMessage { Id = id, RecipientUhid = Away }, [1]);

        await messaging.HandleAsync(new MeshPacket
        {
            Type = PacketType.Ack,
            SourceUhid = Away,
            DestinationUhid = Me,
            Payload = JsonSerializer.SerializeToUtf8Bytes(new DeliveryReceipt { MessageId = id, SenderUhid = Me, RecipientUhid = Away },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }),
        });
        await messaging.SendAsync(new MeshMessage { Id = id, RecipientUhid = Away }, [1]);

        Assert.Equal(2, cipher.Sealed);
    }

    private static (MessagingService Messaging, CountingCipher Cipher, RecordingDtn Dtn) New(TimeSpan keepBackFor)
    {
        var cipher = new CountingCipher();
        var dtn = new RecordingDtn();
        var messaging = new MessagingService(new NobodyLinked(), new OneHopRoutingService(), cipher: cipher, dtn: dtn,
            options: new MessagingOptions { EnableDtnFallback = true, EnableBackendRelay = false, KeepBackFor = keepBackFor });
        return (messaging, cipher, dtn);
    }

    /// <summary>A radio with nobody linked: a message to its person only goes nowhere (RadioMeshSender.ToThePersonOnly).</summary>
    private sealed class NobodyLinked : IMeshSender
    {
        public string LocalUhid => Me;
        public Task<bool> SendAsync(MeshPacket packet, string nextHopUhid, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<int> BroadcastAsync(MeshPacket packet, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    /// <summary>A session that seals everything, counting each seal: each one is a ratchet step.</summary>
    private sealed class CountingCipher : IMessageEnvelopeCipher
    {
        public int Sealed { get; private set; }

        public Task<byte[]?> EncryptAsync(string recipientUhid, byte[] plaintext, CancellationToken cancellationToken = default)
        {
            Sealed++;
            return Task.FromResult<byte[]?>([.. plaintext, (byte)Sealed]);
        }

        public bool HasSession(string peerUhid) => true;
    }

    /// <summary>Store-and-forward, remembering every bundle made and every bundle let go.</summary>
    private sealed class RecordingDtn : IDtnService
    {
        public List<Guid> Created { get; } = [];
        public List<Guid> Forgotten { get; } = [];

#pragma warning disable CS0067 // what the contract carries and this test does not raise
        public event EventHandler<DtnDeliveryReceipt>? BundleDelivered;
        public event EventHandler<DtnBundleReceivedEventArgs>? BundleReceived;
#pragma warning restore CS0067

        public Task<DtnBundle> CreateBundleAsync(string recipientUhid, byte[] encryptedPayload, BundlePriority priority = BundlePriority.Normal,
            string? recipientLastGeohash = null, CancellationToken cancellationToken = default)
        {
            var bundle = new DtnBundle { RecipientUhid = recipientUhid, EncryptedPayload = encryptedPayload };
            Created.Add(bundle.Id);
            return Task.FromResult(bundle);
        }

        public Task ForgetBundleAsync(Guid bundleId, CancellationToken cancellationToken = default)
        {
            Forgotten.Add(bundleId);
            return Task.CompletedTask;
        }

        public Task HandleAsync(MeshPacket packet, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RunDeliveryScanAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> ExpireStaleAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<IReadOnlyList<DtnBundle>> GetActiveBundlesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DtnBundle>>([]);
    }
}
