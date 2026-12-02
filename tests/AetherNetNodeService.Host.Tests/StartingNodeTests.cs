// SPDX-License-Identifier: MIT

using AetherNet.Identity;
using AetherNetService;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// What a bound app reaches while AetherNetService is still starting (<see cref="StartingNode"/>): every call answered at
/// once with "still starting" until the node is ready, the node's own answer from then on, and a subscription kept and
/// handed over. The node used to be built in <c>Application.onCreate</c>, and Android killed AetherNetService on a Pixel
/// Watch 3 for taking longer than its fifteen seconds there (StarDust, 2026-12-02).
/// </summary>
public class StartingNodeTests
{
    private static readonly AetherNetTag Someone = AetherNetTag.FromPublicKey(new byte[32]);

    [Fact]
    public void Every_member_of_the_contract_is_passed_on_not_left_to_its_default()
    {
        // A member with a default body that is not passed on would answer with the contract's default (mostly a refusal)
        // instead of the node's own answer — and nothing else would say so.
        var map = typeof(StartingNode).GetInterfaceMap(typeof(IAetherNodeClient));
        var left = map.TargetMethods.Where(m => m.DeclaringType != typeof(StartingNode)).Select(m => m.Name);
        Assert.Empty(left);
    }

    [Fact]
    public async Task Before_the_node_is_ready_a_call_says_it_is_still_starting()
    {
        var node = new StartingNode();

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => node.GetTagAsync());

        Assert.Equal(AetherNodeErrorCode.NodeUnavailable, refused.Code);
        Assert.Equal(StartingNode.StillStarting, refused.Message);
    }

    [Fact]
    public async Task Before_the_node_is_ready_a_member_with_a_default_still_says_still_starting()
    {
        // Quiet help's default report is "nothing", which an app would read as nobody asking for help.
        var node = new StartingNode();

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => node.GetHelpAsync());

        Assert.Equal(AetherNodeErrorCode.NodeUnavailable, refused.Code);
    }

    [Fact]
    public void A_call_made_while_starting_answers_in_its_task_rather_than_throwing()
    {
        var node = new StartingNode();

        var call = node.GetLinkAsync();

        Assert.True(call.IsFaulted);
    }

    [Fact]
    public async Task Once_ready_every_call_is_the_nodes()
    {
        var real = new RecordingNode();
        var node = new StartingNode();
        node.Ready(real);

        Assert.Equal(Someone, await node.GetTagAsync());
        Assert.Equal(new byte[] { 1 }, await node.GetPublicKeyAsync());
        Assert.Equal(new byte[] { 2 }, await node.SignAsync(new byte[] { 9 }));
        Assert.Same(OutboundResult.Sent, await node.SendAsync(Someone, new byte[] { 1 }, Guid.NewGuid()));
        Assert.Same(OutboundResult.Sent, await node.SendAsync(Someone, new byte[] { 1 }));
        await node.MeetAsync([]);
        Assert.Empty(await node.GetInboxAsync());
        await Assert.ThrowsAsync<FromTheNode>(() => node.GetLinkAsync());
        Assert.Equal("the words", await node.GetRecoveryPhraseAsync());
        await node.SetNearbyAsync(true);
        await node.SetRadioAsync("BLE", false);
        await Assert.ThrowsAsync<FromTheNode>(() => node.GetHelpAsync());
        Assert.True(await node.StartHelpAsync(HelpKind.Help));
        await node.MarkSafeAsync();
        await node.SetHelpGuardiansAsync([]);
        await node.SetHelpOptionsAsync(new HelpTriggers(), AetherNetNodeService.HelpAdvertForm.AetherNet128Pair);
        await Assert.ThrowsAsync<FromTheNode>(() => node.GetAwareAsync());

        Assert.Equal(
            new[]
            {
                "GetTag", "GetPublicKey", "Sign", "Send", "SendUntracked", "Meet", "GetInbox", "GetLink", "GetRecoveryPhrase",
                "SetNearby", "SetRadio", "GetHelp", "StartHelp", "MarkSafe", "SetHelpGuardians", "SetHelpOptions", "GetAware",
            },
            real.Calls);
    }

    [Fact]
    public void A_subscription_made_while_starting_is_handed_to_the_node_when_it_is_ready()
    {
        var real = new RecordingNode();
        var node = new StartingNode();
        var listener = new Listener();

        using var subscription = node.Subscribe(listener);
        Assert.Empty(real.Listeners);

        node.Ready(real);

        Assert.Same(listener, Assert.Single(real.Listeners));
    }

    [Fact]
    public void A_subscription_ended_while_starting_never_reaches_the_node()
    {
        var real = new RecordingNode();
        var node = new StartingNode();

        node.Subscribe(new Listener()).Dispose();
        node.Ready(real);

        Assert.Empty(real.Listeners);
    }

    [Fact]
    public void A_subscription_ended_after_the_handover_ends_at_the_node_once()
    {
        var real = new RecordingNode();
        var node = new StartingNode();
        var subscription = node.Subscribe(new Listener());
        node.Ready(real);

        subscription.Dispose();
        subscription.Dispose();

        Assert.Equal(1, real.Ended);
    }

    [Fact]
    public void Once_ready_a_subscription_is_the_nodes_own()
    {
        var real = new RecordingNode();
        var node = new StartingNode();
        node.Ready(real);
        var listener = new Listener();

        node.Subscribe(listener).Dispose();

        Assert.Same(listener, Assert.Single(real.Listeners));
        Assert.Equal(1, real.Ended);
    }

    [Fact]
    public void A_subscription_the_node_refuses_does_not_keep_the_others_from_it()
    {
        var real = new RecordingNode { RefuseFirst = true };
        var node = new StartingNode();
        node.Subscribe(new Listener());
        var second = new Listener();
        node.Subscribe(second);

        node.Ready(real);

        Assert.Same(second, Assert.Single(real.Listeners));
    }

    [Fact]
    public async Task A_node_that_could_not_start_says_why_on_every_call()
    {
        var node = new StartingNode();

        node.Failed(new IOException("the identity file could not be read"));

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => node.GetTagAsync());
        Assert.Equal(AetherNodeErrorCode.Internal, refused.Code);
        Assert.Contains("the identity file could not be read", refused.Message);
        Assert.Equal(AetherNodeErrorCode.Internal, Assert.Throws<AetherNodeException>(() => node.Subscribe(new Listener())).Code);
    }

    [Fact]
    public void The_node_is_ready_or_fails_once()
    {
        var node = new StartingNode();
        node.Ready(new RecordingNode());

        Assert.Throws<InvalidOperationException>(() => node.Ready(new RecordingNode()));
        Assert.Throws<InvalidOperationException>(() => node.Failed(new Exception("late")));
    }

    private sealed class FromTheNode(string member) : Exception(member);

    /// <summary>A node that says which of its calls were made, in order, and answers each with something of its own.</summary>
    private sealed class RecordingNode : IAetherNodeClient
    {
        private bool _refused;

        public List<string> Calls { get; } = [];

        public List<IAetherNodeEvents> Listeners { get; } = [];

        public int Ended { get; private set; }

        public bool RefuseFirst { get; init; }

        public Task<AetherNetTag> GetTagAsync(CancellationToken cancellationToken = default) => Said("GetTag", Someone);

        public Task<byte[]> GetPublicKeyAsync(CancellationToken cancellationToken = default) => Said("GetPublicKey", new byte[] { 1 });

        public Task<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
            => Said("Sign", new byte[] { 2 });

        public Task<OutboundResult> SendAsync(
            AetherNetTag to, ReadOnlyMemory<byte> payload, Guid messageId, CancellationToken cancellationToken = default)
            => Said("Send", OutboundResult.Sent);

        public Task<OutboundResult> SendAsync(AetherNetTag to, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
            => Said("SendUntracked", OutboundResult.Sent);

        public Task MeetAsync(IReadOnlyList<NodeContact> contacts, CancellationToken cancellationToken = default) => Did("Meet");

        public Task<IReadOnlyList<InboundMessage>> GetInboxAsync(int limit = 50, CancellationToken cancellationToken = default)
            => Said<IReadOnlyList<InboundMessage>>("GetInbox", []);

        public Task<NodeLinkStatus> GetLinkAsync(CancellationToken cancellationToken = default) => Threw<NodeLinkStatus>("GetLink");

        public Task<string> GetRecoveryPhraseAsync(CancellationToken cancellationToken = default) => Said("GetRecoveryPhrase", "the words");

        public Task SetNearbyAsync(bool on, CancellationToken cancellationToken = default) => Did("SetNearby");

        public Task SetRadioAsync(string radio, bool on, CancellationToken cancellationToken = default) => Did("SetRadio");

        public Task<HelpReport> GetHelpAsync(CancellationToken cancellationToken = default) => Threw<HelpReport>("GetHelp");

        public Task<bool> StartHelpAsync(HelpKind kind, CancellationToken cancellationToken = default) => Said("StartHelp", true);

        public Task MarkSafeAsync(CancellationToken cancellationToken = default) => Did("MarkSafe");

        public Task SetHelpGuardiansAsync(IReadOnlyList<HelpGuardian> guardians, CancellationToken cancellationToken = default)
            => Did("SetHelpGuardians");

        public Task SetHelpOptionsAsync(
            HelpTriggers triggers, AetherNetNodeService.HelpAdvertForm advert, CancellationToken cancellationToken = default)
            => Did("SetHelpOptions");

        public Task<AwareReport> GetAwareAsync(CancellationToken cancellationToken = default) => Threw<AwareReport>("GetAware");

        public IDisposable Subscribe(IAetherNodeEvents listener)
        {
            if (RefuseFirst && !_refused)
            {
                _refused = true;
                throw new InvalidOperationException("refused");
            }

            Listeners.Add(listener);
            return new Handle(this);
        }

        private Task<T> Said<T>(string call, T answer)
        {
            Calls.Add(call);
            return Task.FromResult(answer);
        }

        private Task Did(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }

        private Task<T> Threw<T>(string call)
        {
            Calls.Add(call);
            return Task.FromException<T>(new FromTheNode(call));
        }

        private sealed class Handle(RecordingNode node) : IDisposable
        {
            public void Dispose() => node.Ended++;
        }
    }

    private sealed class Listener : IAetherNodeEvents
    {
        public void OnInbound(InboundMessage message) { }

        public void OnLinkChanged(NodeLinkStatus status) { }

        public void OnGrantChanged(GrantState state) { }
    }
}
