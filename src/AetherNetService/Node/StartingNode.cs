// SPDX-License-Identifier: MIT
using AetherNet.Identity;          // AetherNetTag
using AetherNetNodeService;
using Microsoft.Extensions.Logging;

namespace AetherNetService;

/// <summary>
/// The node as a bound app reaches it while AetherNetService is still starting. Every call says "AetherNetService is
/// still starting" until the node is ready, then every call is the node's.
/// </summary>
/// <remarks>
/// <para>
/// Why it exists: Android gives a starting app fifteen seconds to finish <c>Application.onCreate</c>, once extended by
/// the time it spent waiting for the processor, and kills it as "failed to complete startup" after that. The node was
/// built there, and on a Pixel Watch 3 that took up to 26 s: StarDust was killed so on 2026-12-02 at 10:33, just after
/// it restarted. So the node is built on its own thread now, and a bind is answered at once by this.
/// </para>
/// <para>
/// It answers rather than waits. The binder serves each call under one lock, so a call held here until the node is ready
/// would hold every other call with it, and tie up the binder threads Android also reaches this process on. The answer
/// is the services menu's own (<c>NodeAnswers</c>: the same code, <see cref="AetherNodeErrorCode.NodeUnavailable"/>, and
/// the same words), and apps already ask again on it: Aether every quarter of a second for up to a minute, and the
/// connector other apps use keeps the binding and lets the call be tried again.
/// </para>
/// <para>
/// A subscription is the one thing kept: it is handed to the node the moment the node is ready, so the app that
/// subscribed hears everything from then on without subscribing again.
/// </para>
/// <para>
/// Every member of <see cref="IAetherNodeClient"/> is passed on here, the ones with a default body included; left out,
/// the contract's default (mostly a refusal) would answer instead of the node. A test holds that.
/// </para>
/// </remarks>
internal sealed class StartingNode : IAetherNodeClient
{
    /// <summary>What a call is told until the node is ready: the services menu's own words, so an app reads one answer.</summary>
    public const string StillStarting = "AetherNetService is still starting";

    private readonly ILogger? _log;
    private readonly object _gate = new();
    private readonly List<Held> _held = [];
    private IAetherNodeClient? _node;
    private Exception? _failed;
    private Func<AetherNodeException>? _shut;

    public StartingNode(ILogger? log = null) => _log = log;

    /// <summary>
    /// While AetherNet is locked, what every call is told instead of "still starting": that it is locked, and why
    /// (<see cref="NodeLock.Answer"/>). Asked afresh on each call, so the answer follows the lock.
    /// </summary>
    public void WhileShut(Func<AetherNodeException> answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        lock (_gate) _shut = answer;
    }

    /// <summary>The node is ready: every call from now on is its, and each subscription kept so far is handed to it.</summary>
    /// <exception cref="InvalidOperationException">It was already ready, or already failed.</exception>
    public void Ready(IAetherNodeClient node)
    {
        ArgumentNullException.ThrowIfNull(node);
        Held[] waiting;
        lock (_gate)
        {
            Unsettled();
            _node = node;
            waiting = [.. _held];
            _held.Clear();
        }

        foreach (var held in waiting)
        {
            try
            {
                held.HandTo(node);
            }
            catch (Exception ex)
            {
                // One app's subscription refused must not keep the node from the rest, nor from starting.
                _log?.LogError(ex, "a subscription made while AetherNetService was starting did not reach the node");
            }
        }
    }

    /// <summary>The node could not start: every call says so, with why, from now on. Subscriptions kept are let go.</summary>
    /// <exception cref="InvalidOperationException">It was already ready, or already failed.</exception>
    public void Failed(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_gate)
        {
            Unsettled();
            _failed = error;
            _held.Clear();
        }
    }

    public Task<AetherNetTag> GetTagAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.GetTagAsync(cancellationToken));

    public Task<byte[]> GetPublicKeyAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.GetPublicKeyAsync(cancellationToken));

    public Task<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        => Pass(node => node.SignAsync(data, cancellationToken));

    public Task<OutboundResult> SendAsync(
        AetherNetTag to, ReadOnlyMemory<byte> payload, Guid messageId, CancellationToken cancellationToken = default)
        => Pass(node => node.SendAsync(to, payload, messageId, cancellationToken));

    public Task<OutboundResult> SendAsync(AetherNetTag to, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
        => Pass(node => node.SendAsync(to, payload, cancellationToken));

    public Task MeetAsync(IReadOnlyList<NodeContact> contacts, CancellationToken cancellationToken = default)
        => Pass(node => node.MeetAsync(contacts, cancellationToken));

    public Task<IReadOnlyList<InboundMessage>> GetInboxAsync(int limit = 50, CancellationToken cancellationToken = default)
        => Pass(node => node.GetInboxAsync(limit, cancellationToken));

    public Task<NodeLinkStatus> GetLinkAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.GetLinkAsync(cancellationToken));

    public Task<string> GetRecoveryPhraseAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.GetRecoveryPhraseAsync(cancellationToken));

    public Task SetNearbyAsync(bool on, CancellationToken cancellationToken = default)
        => Pass(node => node.SetNearbyAsync(on, cancellationToken));

    public Task SetRadioAsync(string radio, bool on, CancellationToken cancellationToken = default)
        => Pass(node => node.SetRadioAsync(radio, on, cancellationToken));

    public Task<HelpReport> GetHelpAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.GetHelpAsync(cancellationToken));

    public Task<bool> StartHelpAsync(HelpKind kind, CancellationToken cancellationToken = default)
        => Pass(node => node.StartHelpAsync(kind, cancellationToken));

    public Task MarkSafeAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.MarkSafeAsync(cancellationToken));

    public Task SetHelpGuardiansAsync(IReadOnlyList<HelpGuardian> guardians, CancellationToken cancellationToken = default)
        => Pass(node => node.SetHelpGuardiansAsync(guardians, cancellationToken));

    public Task SetHelpOptionsAsync(
        HelpTriggers triggers, AetherNetNodeService.HelpAdvertForm advert, CancellationToken cancellationToken = default)
        => Pass(node => node.SetHelpOptionsAsync(triggers, advert, cancellationToken));

    public Task<AwareReport> GetAwareAsync(CancellationToken cancellationToken = default)
        => Pass(node => node.GetAwareAsync(cancellationToken));

    /// <summary>
    /// The node's subscription once it is ready. Before, the listener is kept and handed over when it is — the one
    /// call that is not answered "still starting", because an app subscribes once, as it binds, and never asks again.
    /// </summary>
    /// <exception cref="AetherNodeException"><see cref="AetherNodeErrorCode.Internal"/>: the node could not start.</exception>
    public IDisposable Subscribe(IAetherNodeEvents listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        IAetherNodeClient? node;
        lock (_gate)
        {
            node = _node;
            if (node is null)
            {
                if (_failed is { } failed) throw CouldNotStart(failed);
                var held = new Held(this, listener);
                _held.Add(held);
                return held;
            }
        }

        return node.Subscribe(listener);
    }

    // A call's answer, in its task: the node's own once it is ready, and until then "still starting" (or, if it could
    // not start, why). Never thrown from the call itself, so a caller that awaits later still sees it.
    private Task<T> Pass<T>(Func<IAetherNodeClient, Task<T>> call)
        => Node(out var why) is { } node ? call(node) : Task.FromException<T>(why!);

    private Task Pass(Func<IAetherNodeClient, Task> call)
        => Node(out var why) is { } node ? call(node) : Task.FromException(why!);

    private IAetherNodeClient? Node(out AetherNodeException? why)
    {
        lock (_gate)
        {
            why = _node is not null ? null
                : _failed is { } failed ? CouldNotStart(failed)
                : _shut?.Invoke() ?? new AetherNodeException(AetherNodeErrorCode.NodeUnavailable, StillStarting);
            return _node;
        }
    }

    private static AetherNodeException CouldNotStart(Exception failed)
        => new(AetherNodeErrorCode.Internal, $"AetherNetService could not start: {failed.Message}", failed);

    private void Unsettled()
    {
        if (_node is not null || _failed is not null)
            throw new InvalidOperationException("The node is ready, or has failed, once.");
    }

    private void Forget(Held held)
    {
        lock (_gate)
        {
            _held.Remove(held);
        }
    }

    /// <summary>A subscription made while the node was starting: kept, then handed to the node.</summary>
    private sealed class Held(StartingNode owner, IAetherNodeEvents listener) : IDisposable
    {
        private readonly object _gate = new();
        private IDisposable? _subscription;
        private bool _ended;

        public void HandTo(IAetherNodeClient node)
        {
            var subscription = node.Subscribe(listener);
            lock (_gate)
            {
                if (!_ended)
                {
                    _subscription = subscription;
                    return;
                }
            }

            // Ended while it was being handed over: ended at the node too.
            subscription.Dispose();
        }

        public void Dispose()
        {
            IDisposable? subscription;
            lock (_gate)
            {
                if (_ended) return;
                _ended = true;
                subscription = _subscription;
                _subscription = null;
            }

            if (subscription is null) owner.Forget(this);
            else subscription.Dispose();
        }
    }
}
