// SPDX-License-Identifier: MIT

using AetherNet.Identity;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

public class AetherNodeServiceTests
{
    private sealed class FakeIdentity : INodeIdentity
    {
        public bool Locked;
        public byte[] Pub { get; } = new byte[32];
        public AetherNetTag Tag { get; } = AetherNetTag.FromPublicKey(new byte[32]);

        public ValueTask<AetherNetTag> GetOrMintAsync(CancellationToken cancellationToken = default)
            => Locked ? throw new NodeIdentityUnavailableException("locked") : ValueTask.FromResult(Tag);

        public ValueTask<byte[]> GetPublicKeyAsync(CancellationToken cancellationToken = default)
            => Locked ? throw new NodeIdentityUnavailableException("locked") : ValueTask.FromResult(Pub);

        public ValueTask<byte[]> SignAsync(byte[] data, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new[] { (byte)data.Length });

        public ValueTask<byte[]> DeriveKeyAsync(string purpose, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new byte[32]);
    }

    private sealed class FakeMessaging : INodeMessaging
    {
        public List<(AetherNetTag To, byte[] Payload)> Sent { get; } = new();
        public List<Guid> SentIds { get; } = new();
        public event Action<InboundMessage>? Inbound;
        public event Action<Guid>? Delivered;

        public void RaiseInbound(InboundMessage message) => Inbound?.Invoke(message);
        public void RaiseDelivered(Guid messageId) => Delivered?.Invoke(messageId);

        public Task<OutboundResult> SendAsync(AetherNetTag to, ReadOnlyMemory<byte> payload, Guid messageId, CancellationToken cancellationToken = default)
        {
            Sent.Add((to, payload.ToArray()));
            SentIds.Add(messageId);
            return Task.FromResult(OutboundResult.Queued);
        }

        public Task<IReadOnlyList<InboundMessage>> GetInboxAsync(int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<InboundMessage>>(System.Array.Empty<InboundMessage>());
    }

    private sealed class FakeLink : INodeLinkSource
    {
        private NodeLinkStatus _current = NodeLinkStatus.Offline;
        public event Action? Changed;
        public NodeLinkStatus Current => _current;
        public void Set(NodeLinkStatus status) { _current = status; Changed?.Invoke(); }
    }

    private sealed class Recorder : IAetherNodeEvents
    {
        public List<InboundMessage> Inbound { get; } = new();
        public List<NodeLinkStatus> Links { get; } = new();
        public List<GrantState> Grants { get; } = new();
        public List<Guid> Delivered { get; } = new();
        public void OnInbound(InboundMessage message) => Inbound.Add(message);
        public void OnLinkChanged(NodeLinkStatus status) => Links.Add(status);
        public void OnGrantChanged(GrantState state) => Grants.Add(state);
        public void OnDelivered(Guid messageId) => Delivered.Add(messageId);
    }

    private sealed class FakeMeeting : INodeMeeting
    {
        public List<IReadOnlyList<NodeContact>> Calls { get; } = new();
        public void Meet(IReadOnlyList<NodeContact> contacts) => Calls.Add(contacts);
    }

    private static AetherNodeService NewService(out FakeIdentity id, out FakeMessaging msg, out FakeLink link)
    {
        id = new FakeIdentity();
        msg = new FakeMessaging();
        link = new FakeLink();
        return new AetherNodeService(id, msg, link);
    }

    [Fact]
    public async Task GetTag_returns_the_identity_tag()
    {
        var svc = NewService(out var id, out _, out _);
        Assert.Equal(id.Tag, await svc.GetTagAsync());
    }

    [Fact]
    public async Task A_locked_node_reports_unavailable_not_absent()
    {
        var svc = NewService(out var id, out _, out _);
        id.Locked = true;
        var ex = await Assert.ThrowsAsync<AetherNodeException>(() => svc.GetTagAsync());
        Assert.Equal(AetherNodeErrorCode.NodeUnavailable, ex.Code);
    }

    [Fact]
    public async Task Sign_delegates_to_the_identity_and_never_exposes_a_key()
    {
        var svc = NewService(out _, out _, out _);
        var sig = await svc.SignAsync(new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 3 }, sig);
    }

    /// <summary>
    /// "This Signal identity is mine", signed for an app, would let the app stand in for this device in every secure
    /// session a peer opens with it (2026-12-04): only the node vouches for its own bundle.
    /// </summary>
    [Fact]
    public async Task An_app_cannot_have_the_node_vouch_for_secure_session_keys()
    {
        var svc = NewService(out _, out _, out _);
        var (_, someIdentity) = AetherNet.Security.Services.Ed25519SigningService.GenerateKeyPair();
        var body = AetherNet.PreKeys.PreKeyOwnership.SignedBody("ABCDE-FGHJK", someIdentity, new byte[32]);

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => svc.SignAsync(body));

        Assert.Equal(AetherNodeErrorCode.GrantDenied, refused.Code);
    }

    [Fact]
    public async Task An_app_cannot_have_the_node_vouch_for_a_device()
    {
        var svc = NewService(out _, out _, out _);
        var (_, someDevice) = AetherNet.Security.Services.Ed25519SigningService.GenerateKeyPair();
        var linkBody = AetherNet.Security.Sync.DeviceLinkCodec.SignedBody("ABCDE-FGHJK", someDevice, 1_700_000_000_000);

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => svc.SignAsync(linkBody));

        Assert.Equal(AetherNodeErrorCode.GrantDenied, refused.Code);
        // One byte more or less is not a link body, and is signed like anything else.
        Assert.Single(await svc.SignAsync(linkBody.Concat(new byte[] { 0 }).ToArray()));
        Assert.Single(await svc.SignAsync(linkBody[..^1]));
    }

    [Fact]
    public async Task An_app_cannot_have_the_node_cut_a_device_off()
    {
        var svc = NewService(out _, out _, out _);
        var (_, someDevice) = AetherNet.Security.Services.Ed25519SigningService.GenerateKeyPair();
        var revocationBody = AetherNet.Security.Sync.DeviceRevocationCodec.SignedBody("ABCDE-FGHJK", someDevice, 1_700_000_000_000, "lost");

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => svc.SignAsync(revocationBody));

        Assert.Equal(AetherNodeErrorCode.GrantDenied, refused.Code);
    }

    [Fact]
    public async Task Send_delegates_to_messaging_addressed_by_tag()
    {
        var svc = NewService(out _, out var msg, out _);
        var to = AetherNetTag.Parse("ABCDE-FGHJK");
        var result = await svc.SendAsync(to, new byte[] { 9 });
        Assert.True(result.Accepted);
        Assert.Single(msg.Sent);
        Assert.Equal(to, msg.Sent[0].To);
    }

    [Fact]
    public async Task GetLink_returns_the_current_status()
    {
        var svc = NewService(out _, out _, out var link);
        link.Set(new NodeLinkStatus(true, "Wi-Fi Direct", System.Array.Empty<RadioStatus>()));
        var status = await svc.GetLinkAsync();
        Assert.True(status.Linked);
        Assert.Equal("Wi-Fi Direct", status.Radio);
    }

    [Fact]
    public void Subscribe_delivers_inbound_and_link_changes_until_disposed()
    {
        var svc = NewService(out _, out var msg, out var link);
        var recorder = new Recorder();
        var subscription = svc.Subscribe(recorder);

        msg.RaiseInbound(new InboundMessage(default, new byte[] { 1 }, "text", System.DateTimeOffset.UnixEpoch, System.Guid.Empty));
        link.Set(new NodeLinkStatus(true, "BLE", System.Array.Empty<RadioStatus>()));
        Assert.Single(recorder.Inbound);
        Assert.Single(recorder.Links);
        Assert.True(recorder.Links[0].Linked);

        subscription.Dispose();
        msg.RaiseInbound(new InboundMessage(default, new byte[] { 2 }, "text", System.DateTimeOffset.UnixEpoch, System.Guid.Empty));
        link.Set(NodeLinkStatus.Offline);
        Assert.Single(recorder.Inbound);
        Assert.Single(recorder.Links);
    }

    private static AetherNetTag ParseTag(string value)
    {
        Assert.True(AetherNetTag.TryParse(value, out var tag));
        return tag;
    }

    [Fact]
    public async Task Send_hands_the_apps_message_id_to_the_messaging_seam()
    {
        var svc = NewService(out _, out var msg, out _);
        var id = System.Guid.NewGuid();

        await svc.SendAsync(ParseTag("9BWNJ-QPXG8"), new byte[] { 7 }, id);

        Assert.Equal(id, Assert.Single(msg.SentIds));
    }

    [Fact]
    public void A_confirmed_delivery_reaches_a_subscriber_by_its_message_id()
    {
        var svc = NewService(out _, out var msg, out _);
        var recorder = new Recorder();
        using var subscription = svc.Subscribe(recorder);
        var id = System.Guid.NewGuid();

        msg.RaiseDelivered(id);

        Assert.Equal(id, Assert.Single(recorder.Delivered));
    }

    [Fact]
    public async Task Meet_hands_the_contacts_to_the_radios()
    {
        var meeting = new FakeMeeting();
        var svc = new AetherNodeService(new FakeIdentity(), new FakeMessaging(), new FakeLink(), meeting);
        var contacts = new[] { new NodeContact(ParseTag("9BWNJ-QPXG8"), new byte[] { 1 }, true) };

        await svc.MeetAsync(contacts);

        Assert.Same(contacts, Assert.Single(meeting.Calls));
    }

    [Fact]
    public async Task Meet_is_a_quiet_no_op_on_a_host_with_no_radios()
    {
        var svc = NewService(out _, out _, out _);

        await svc.MeetAsync(new[] { new NodeContact(ParseTag("9BWNJ-QPXG8"), null, false) });
    }

    /// <summary>The recovery the service hands the phrase out of — one answer, or one way of failing.</summary>
    private sealed class FakeRecovery : INodeIdentityRecovery
    {
        public Exception? Fails;

        public ValueTask<string> ExportRecoveryPhraseAsync(CancellationToken cancellationToken = default)
            => Fails is { } ex ? ValueTask.FromException<string>(ex) : ValueTask.FromResult("twenty four words");

        public ValueTask<AetherNetTag> AdoptSeedAsync(byte[] seed, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public ValueTask<AetherNetTag> RestoreFromPhraseAsync(string recoveryPhrase, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private static AetherNodeService WithRecovery(FakeRecovery recovery)
        => new(new FakeIdentity(), new FakeMessaging(), new FakeLink(), null, recovery);

    [Fact]
    public async Task The_recovery_phrase_comes_from_the_same_identity()
    {
        Assert.Equal("twenty four words", await WithRecovery(new FakeRecovery()).GetRecoveryPhraseAsync());
    }

    [Fact]
    public async Task A_locked_identity_is_unavailable_and_a_missing_one_is_absent()
    {
        var locked = await Assert.ThrowsAsync<AetherNodeException>(() =>
            WithRecovery(new FakeRecovery { Fails = new NodeIdentityUnavailableException("locked") }).GetRecoveryPhraseAsync());
        var missing = await Assert.ThrowsAsync<AetherNodeException>(() =>
            WithRecovery(new FakeRecovery { Fails = new InvalidOperationException("none") }).GetRecoveryPhraseAsync());

        Assert.Equal(AetherNodeErrorCode.NodeUnavailable, locked.Code);
        Assert.Equal(AetherNodeErrorCode.IdentityAbsent, missing.Code);
    }

    [Fact]
    public async Task The_words_are_handed_out_only_right_after_the_owner_confirmed_on_the_service_own_prompt()
    {
        // The words are the identity: an app that skipped its own check, or never had one, is told to confirm first.
        var confirmed = false;
        var asked = new List<string>();
        var svc = new AetherNodeService(new FakeIdentity(), new FakeMessaging(), new FakeLink(), null, new FakeRecovery(),
            ownerConfirmed: purpose => { asked.Add(purpose); return confirmed; });

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => svc.GetRecoveryPhraseAsync());
        Assert.Equal(AetherNodeErrorCode.NodeLocked, refused.Code);
        Assert.Equal(NodeLockWords.ConfirmFirst, refused.Message);

        confirmed = true;
        Assert.Equal("twenty four words", await svc.GetRecoveryPhraseAsync());
        Assert.All(asked, purpose => Assert.Equal(NodeLockWords.ShowRecoveryWords, purpose));
    }

    [Fact]
    public async Task A_host_with_no_recovery_refuses_rather_than_guessing()
    {
        var svc = NewService(out _, out _, out _);

        await Assert.ThrowsAsync<AetherNodeException>(() => svc.GetRecoveryPhraseAsync());
    }

    /// <summary>The device's switch for its nearby radios, counting what it was asked.</summary>
    private sealed class FakeNearby : INodeNearby
    {
        public bool On { get; set; } = true;
        public List<bool> Asked { get; } = new();

        public void Set(bool on)
        {
            Asked.Add(on);
            On = on;
        }
    }

    private static AetherNodeService WithNearby(FakeNearby nearby, out FakeLink link)
    {
        link = new FakeLink();
        return new AetherNodeService(new FakeIdentity(), new FakeMessaging(), link, null, null, nearby);
    }

    [Fact]
    public async Task Switching_the_nearby_radios_goes_to_the_device_switch()
    {
        var nearby = new FakeNearby();
        var svc = WithNearby(nearby, out _);

        await svc.SetNearbyAsync(false);

        Assert.Equal(new[] { false }, nearby.Asked);
        Assert.False((await svc.GetLinkAsync()).NearbyOn);
    }

    /// <summary>Every connected app hears the switch as it stands, with the radios, in what is pushed to it.</summary>
    [Fact]
    public void A_pushed_link_carries_the_switch()
    {
        var nearby = new FakeNearby { On = false };
        var svc = WithNearby(nearby, out var link);
        var recorder = new Recorder();
        using var subscription = svc.Subscribe(recorder);

        link.Set(new NodeLinkStatus(false, null, [new RadioStatus("Internet", true, false, 0)]));

        Assert.False(Assert.Single(recorder.Links).NearbyOn);
    }

    /// <summary>A host with no switch runs its radios: it says they are on, and will not pretend to switch them.</summary>
    [Fact]
    public async Task A_host_with_no_switch_reports_on_and_refuses_to_switch()
    {
        var svc = NewService(out _, out _, out _);

        Assert.True((await svc.GetLinkAsync()).NearbyOn);
        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => svc.SetNearbyAsync(false));
        Assert.Equal(AetherNodeErrorCode.Internal, refused.Code);
    }

    // ── One radio at a time ─────────────────────────────────────────────────────

    /// <summary>The device's switch for each radio, counting what it was asked.</summary>
    private sealed class FakeRadios : INodeRadios
    {
        public HashSet<string> Off { get; } = new(StringComparer.Ordinal);
        public List<(string Radio, bool On)> Asked { get; } = new();

        public bool IsOn(string radio) => !Off.Contains(radio);

        public void Set(string radio, bool on)
        {
            Asked.Add((radio, on));
            if (on) Off.Remove(radio);
            else Off.Add(radio);
        }
    }

    private static AetherNodeService WithRadios(FakeRadios radios, out FakeLink link)
    {
        link = new FakeLink();
        return new AetherNodeService(new FakeIdentity(), new FakeMessaging(), link, null, null, null, radios);
    }

    [Fact]
    public async Task Switching_one_radio_goes_to_the_device_switch_and_shows_in_the_link()
    {
        var radios = new FakeRadios();
        var svc = WithRadios(radios, out var link);
        link.Set(new NodeLinkStatus(false, null, [new RadioStatus("BLE", true, false, 0), new RadioStatus("Wi-Fi", true, false, 0)]));

        await svc.SetRadioAsync("BLE", false);

        Assert.Equal(new[] { ("BLE", false) }, radios.Asked);
        var now = await svc.GetLinkAsync();
        Assert.False(now.Radios.Single(r => r.Name == "BLE").On);
        Assert.True(now.Radios.Single(r => r.Name == "Wi-Fi").On);
    }

    /// <summary>Every connected app hears which radios are on in what is pushed to it, as with the AetherNet switch.</summary>
    [Fact]
    public void A_pushed_link_carries_each_radio_switch()
    {
        var radios = new FakeRadios();
        radios.Off.Add("Wi-Fi Direct");
        var svc = WithRadios(radios, out var link);
        var recorder = new Recorder();
        using var subscription = svc.Subscribe(recorder);

        link.Set(new NodeLinkStatus(false, null, [new RadioStatus("Wi-Fi Direct", true, false, 0)]));

        Assert.False(Assert.Single(Assert.Single(recorder.Links).Radios).On);
    }

    [Fact]
    public async Task A_host_with_no_radio_switches_reports_every_radio_on_and_refuses_to_switch_one()
    {
        var svc = NewService(out _, out _, out var link);
        link.Set(new NodeLinkStatus(false, null, [new RadioStatus("BLE", true, false, 0)]));

        Assert.True(Assert.Single((await svc.GetLinkAsync()).Radios).On);
        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => svc.SetRadioAsync("BLE", false));
        Assert.Equal(AetherNodeErrorCode.Internal, refused.Code);
    }
}
