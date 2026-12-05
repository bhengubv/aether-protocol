// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text.Json;
using AetherNet.PreKeys;
using AetherNet.Protocol;
using AetherNet.Routing;
using AetherNet.Security.Models;
using AetherNet.Security.Services;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// A pre-key bundle is adopted only on its owner's word: the key the AetherTag it names is worked out from, vouching for
/// its Signal identity keys (<see cref="PreKeyOwnership"/>). And a node answers only requests meant for it.
/// </summary>
/// <remarks>
/// Found 2026-12-04, reviewing device pairing: a session was stored under whatever tag a bundle claimed, and a node
/// answered any request that reached it — so a device that saw a request could answer for somebody else's tag, get a
/// session as them, and read what was sent to them.
/// </remarks>
public sealed class PreKeyOwnershipTests
{
    // ── the owner's word ──────────────────────────────────────────────────────

    [Fact]
    public void A_bundle_its_owner_vouched_for_is_its_own()
    {
        var me = new FakeIdentity();

        var bundle = PreKeyOwnership.Attest(BundleFor(me.AetherTag), me.PublicKey, me.Sign);

        Assert.True(PreKeyOwnership.IsOwnedByClaimedTag(bundle));
    }

    [Fact]
    public void A_bundle_claiming_somebody_elses_tag_is_refused()
    {
        var victim = new FakeIdentity();
        var intruder = new FakeIdentity();

        var forged = PreKeyOwnership.Attest(BundleFor(victim.AetherTag), intruder.PublicKey, intruder.Sign);

        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(forged));
        // The victim's real key on it changes nothing without the victim's private half behind the signature.
        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(forged with { OwnerKey = victim.PublicKey }));
    }

    [Fact]
    public void Identity_keys_swapped_after_the_owner_signed_are_refused()
    {
        var me = new FakeIdentity();
        var bundle = PreKeyOwnership.Attest(BundleFor(me.AetherTag), me.PublicKey, me.Sign);
        var (_, otherIdentity) = Ed25519SigningService.GenerateKeyPair();

        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(bundle with { IdentityKey = otherIdentity }));
        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(bundle with { IdentityKeyX25519 = RandomNumberGenerator.GetBytes(32) }));
    }

    [Fact]
    public void A_bundle_without_its_owners_word_is_refused()
    {
        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(BundleFor(new FakeIdentity().AetherTag)));
        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(null));
    }

    /// <summary>A tag pinned by hand is not worked out from the key, so nothing that key signs speaks for it.</summary>
    [Fact]
    public void A_key_whose_tag_is_another_does_not_speak_for_it()
    {
        var pinned = new FakeIdentity("KXJB7-MN2P4");

        var bundle = PreKeyOwnership.Attest(BundleFor(pinned.AetherTag), pinned.PublicKey, pinned.Sign);

        Assert.False(PreKeyOwnership.IsOwnedByClaimedTag(bundle));
    }

    [Fact]
    public void The_owners_word_crosses_the_wire_with_the_bundle()
    {
        var me = new FakeIdentity();
        var bundle = PreKeyOwnership.Attest(BundleFor(me.AetherTag), me.PublicKey, me.Sign);

        var wire = JsonSerializer.SerializeToUtf8Bytes(PreKeyResponsePayload.FromBundle(Guid.NewGuid(), bundle));
        var back = JsonSerializer.Deserialize<PreKeyResponsePayload>(wire)!.ToBundle();

        Assert.True(PreKeyOwnership.IsOwnedByClaimedTag(back));
    }

    /// <summary>The response's bytes are pinned across languages; one without the owner's word is what it always was.</summary>
    [Fact]
    public void A_bundle_without_the_owners_word_is_byte_for_byte_what_it_was()
    {
        var bundle = BundleFor("KXJB7-MN2P4");

        var json = JsonSerializer.Serialize(PreKeyResponsePayload.FromBundle(Guid.Empty, bundle));

        Assert.DoesNotContain("owner_", json);
        Assert.EndsWith($"\"signed_pre_key_signature\":\"{Convert.ToBase64String(bundle.SignedPreKeySignature)}\"}}", json);
    }

    // ── the exchange ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_request_meant_for_another_node_is_not_answered()
    {
        var me = new FakeIdentity();
        var sender = new RecordingSender(me.AetherTag);
        var exchange = new PreKeyExchangeService(sender);
        exchange.SetLocalBundle(PreKeyOwnership.Attest(BundleFor(me.AetherTag), me.PublicKey, me.Sign));

        Assert.False(await exchange.HandleAsync(Request(from: "M4QZ1-T8WXP", to: "Y6TK9-EW9KK")));
        Assert.Empty(sender.Sent);

        Assert.True(await exchange.HandleAsync(Request(from: "M4QZ1-T8WXP", to: me.AetherTag)));
        var answer = Assert.Single(sender.Sent);
        Assert.Equal("M4QZ1-T8WXP", answer.DestinationUhid);
    }

    [Fact]
    public async Task A_response_whose_bundle_is_not_its_owners_is_refused_and_not_kept()
    {
        var victim = new FakeIdentity();
        var intruder = new FakeIdentity();
        var exchange = new PreKeyExchangeService(new RecordingSender(new FakeIdentity().AetherTag));
        var raised = 0;
        exchange.BundleReceived += (_, _) => raised++;

        var forged = PreKeyOwnership.Attest(BundleFor(victim.AetherTag), intruder.PublicKey, intruder.Sign);
        Assert.False(await exchange.HandleAsync(Response(forged, from: intruder.AetherTag)));
        Assert.False(await exchange.HandleAsync(Response(BundleFor(victim.AetherTag), from: victim.AetherTag)));
        Assert.Equal(0, raised);
        Assert.Null(exchange.GetReceivedBundle(victim.AetherTag));

        var genuine = PreKeyOwnership.Attest(BundleFor(victim.AetherTag), victim.PublicKey, victim.Sign);
        Assert.True(await exchange.HandleAsync(Response(genuine, from: victim.AetherTag)));
        Assert.Equal(1, raised);
        Assert.NotNull(exchange.GetReceivedBundle(victim.AetherTag));
    }

    private static PreKeyBundle BundleFor(string uhid)
    {
        var (_, identityKey) = Ed25519SigningService.GenerateKeyPair();
        return new PreKeyBundle(uhid, identityKey, RandomNumberGenerator.GetBytes(32), 1, RandomNumberGenerator.GetBytes(32),
            2, RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(64));
    }

    private static MeshPacket Request(string from, string to) => new()
    {
        Type = PacketType.PreKeyRequest,
        SourceUhid = from,
        DestinationUhid = to,
        Payload = JsonSerializer.SerializeToUtf8Bytes(new PreKeyRequestPayload { RequestId = Guid.NewGuid(), RequesterUhid = from }),
    };

    private static MeshPacket Response(PreKeyBundle bundle, string from) => new()
    {
        Type = PacketType.PreKeyResponse,
        SourceUhid = from,
        DestinationUhid = "KXJB7-MN2P4",
        Payload = JsonSerializer.SerializeToUtf8Bytes(PreKeyResponsePayload.FromBundle(Guid.NewGuid(), bundle)),
    };

    private sealed class RecordingSender(string me) : IMeshSender
    {
        public string LocalUhid => me;

        public List<MeshPacket> Sent { get; } = [];

        public Task<bool> SendAsync(MeshPacket packet, string nextHopUhid, CancellationToken cancellationToken = default)
        {
            Sent.Add(packet);
            return Task.FromResult(true);
        }

        public Task<int> BroadcastAsync(MeshPacket packet, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }
}
