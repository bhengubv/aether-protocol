// SPDX-License-Identifier: MIT
#if ANDROID
using System.Linq;
using Android.Content.PM;
using Android.OS;
using AetherNetNodeService;
using AetherNetNodeService.Host;
using AetherNetNodeService.Ipc;

namespace AetherNetNodeService.Android;

/// <summary>
/// The transaction surface behind the bound node service. One <see cref="NodeOp"/> per transaction code;
/// arguments and results are byte arrays carried by <see cref="NodeWire"/>. The caller's identity is taken
/// from the binder itself (<c>Binder.CallingUid</c>), never from anything the caller sends, so the grant it
/// is checked against cannot be spoofed. A reply carries an ok flag then either the result bytes or a typed
/// <see cref="AetherNodeErrorCode"/> + message — <c>NodeUnavailable</c> and <c>IdentityAbsent</c> stay
/// distinct across the wire, so a locked node is never mistaken for an absent identity.
/// </summary>
/// <remarks>
/// Every app binds the service with the same intent, so Android hands this one binder to all of them. The node's pushes go
/// to every app process that subscribed, each its own (<see cref="PushSubscribers{T}"/>), until it unsubscribes or
/// Android says its process has gone.
/// </remarks>
internal sealed class NodeServiceBinder : Binder
{
    /// <summary>Where what happens to the apps' subscriptions is written, in logcat.</summary>
    private const string Tag = "AetherNetService/Pushes";

    private readonly IAetherNodeClient _host;
    private readonly IGrantStore _grants;
    private readonly PackageManager _packages;
    private readonly int _ownUid = Process.MyUid();
    private readonly object _gate = new();

    /// <summary>Where the node's pushes go: every app process that subscribed, each its own.</summary>
    private readonly PushSubscribers<Subscriber> _subscribers = new();

    public NodeServiceBinder(IAetherNodeClient host, IGrantStore grants, PackageManager packages)
    {
        _host = host;
        _grants = grants;
        _packages = packages;
    }

    protected override bool OnTransact(int code, Parcel? data, Parcel? reply, int flags)
    {
        var op = (NodeOp)code;
        var caller = new PushCaller(Binder.CallingUid, Binder.CallingPid);

        // The app calling is awake: its pushes, paused while it was frozen, go again at once. Its own and nobody else's:
        // another app calling says nothing about this one.
        _subscribers.Of(caller)?.Forwarder.Woke();
#if NET10_0_OR_GREATER
        // The requests of the classes that joined the node from the Aether app. Not under the node's gate: one can wait
        // on a person (a call being answered), and the node's own requests must not wait behind it.
        if (NodeAnswers.Knows(op))
        {
            var started = global::System.Environment.TickCount64;
            var others = Interlocked.Increment(ref _answering) - 1;
            if (IsATap(op))
                global::Android.Util.Log.Info(RequestsTag, $"{op} from pid {caller.Pid}, {others} other requests being answered");
            try
            {
                lock (_gate)
                {
                    RequireGrant();
                }

                WriteOk(reply, Block(NodeAnswers.AnswerAsync(op, data?.CreateByteArray() ?? [])));
            }
            catch (AetherNodeException ex)
            {
                WriteError(reply, ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                WriteError(reply, AetherNodeErrorCode.Internal, ex.Message);
            }
            finally
            {
                Interlocked.Decrement(ref _answering);
                Answered(op, started);
            }

            return true;
        }
#endif
        if (op is not (NodeOp.GetTag or NodeOp.GetPublicKey or NodeOp.Sign or NodeOp.Send
            or NodeOp.GetInbox or NodeOp.GetLink or NodeOp.Subscribe or NodeOp.Unsubscribe or NodeOp.Meet
            or NodeOp.GetRecoveryPhrase or NodeOp.SetNearby or NodeOp.SetRadio
            or NodeOp.GetHelp or NodeOp.StartHelp or NodeOp.MarkSafe or NodeOp.SetHelpGuardians
            or NodeOp.SetHelpOptions or NodeOp.GetAware))
        {
            return base.OnTransact(code, data, reply, flags);
        }

        try
        {
            // The host is single-instance; serialise so two binder threads never drive it at once.
            lock (_gate)
            {
                Dispatch(op, data, reply, caller);
            }
        }
        catch (AetherNodeException ex)
        {
            WriteError(reply, ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            WriteError(reply, AetherNodeErrorCode.Internal, ex.Message);
        }

        return true;
    }

#if NET10_0_OR_GREATER
    /// <summary>Where how the apps' requests are answered is written, in logcat.</summary>
    private const string RequestsTag = "AetherNetService/Requests";

    // Requests being answered right now, across every binder thread.
    private static int _answering;

    // Slow camera frames since the last line about them, and when that line was written.
    private static int _slowFrames;
    private static long _framesSaidAt;

    // What a person tapped during a call. Each is written when it arrives and when it is answered: during a video call on
    // PixieDust and AngelDust (2026-12-09) Hang up and Camera did nothing, and nothing said whether they arrived at all or
    // what they waited behind.
    private static bool IsATap(NodeOp op) => op is NodeOp.CallAnswer or NodeOp.CallCall or NodeOp.CallDecline
        or NodeOp.CallHangUp or NodeOp.CallSetMuted or NodeOp.CallSetVideo or NodeOp.CallSwitchCamera
        or NodeOp.CallSetMinimised or NodeOp.SetCallSpeakerphoneOn;

    // A tap is written when answered; anything else only when it took a second or more, camera frames at most once every
    // two seconds with how many were slow, or thirty a second would bury everything else.
    private static void Answered(NodeOp op, long started)
    {
        var now = global::System.Environment.TickCount64;
        var took = now - started;
        var others = Volatile.Read(ref _answering);
        if (IsATap(op))
        {
            global::Android.Util.Log.Info(RequestsTag, $"{op} answered in {took} ms, {others} other requests being answered");
            return;
        }

        if (took < 1000) return;
        if (op != NodeOp.AppVideoFrame)
        {
            global::Android.Util.Log.Warn(RequestsTag, $"{op} took {took} ms to answer, {others} other requests being answered");
            return;
        }

        var slow = Interlocked.Increment(ref _slowFrames);
        var last = Interlocked.Read(ref _framesSaidAt);
        if (now - last < 2000 || Interlocked.CompareExchange(ref _framesSaidAt, now, last) != last) return;
        Interlocked.Exchange(ref _slowFrames, 0);
        global::Android.Util.Log.Warn(RequestsTag, $"{slow} camera frames took a second or more to answer, the latest {took} ms; {others} other requests being answered");
    }
#endif

    private void Dispatch(NodeOp op, Parcel? data, Parcel? reply, PushCaller caller)
    {
        RequireGrant();   // throws AetherNodeException unless the calling app may bind

        switch (op)
        {
            case NodeOp.GetTag:
                WriteOk(reply, NodeWire.EncodeTag(Block(_host.GetTagAsync())));
                break;

            case NodeOp.GetPublicKey:
                WriteOk(reply, Block(_host.GetPublicKeyAsync()));
                break;

            case NodeOp.Sign:
                WriteOk(reply, Block(_host.SignAsync(data?.CreateByteArray() ?? [])));
                break;

            case NodeOp.Send:
            {
                var (to, payload, messageId) = NodeWire.DecodeSendArgument(data?.CreateByteArray() ?? []);
                if (messageId == Guid.Empty)
                {
                    messageId = Guid.NewGuid();   // an older client that does not track delivery
                }

                WriteOk(reply, NodeWire.EncodeOutbound(Block(_host.SendAsync(to, payload, messageId))));
                break;
            }

            case NodeOp.Meet:
                Block(_host.MeetAsync(NodeWire.DecodeMeet(data?.CreateByteArray() ?? [])));
                WriteOk(reply, []);
                break;

            // Any connected app may switch it: it is the device's switch, and the phone's lock is the gate.
            case NodeOp.SetNearby:
                Block(_host.SetNearbyAsync(NodeWire.DecodeFlag(data?.CreateByteArray())));
                WriteOk(reply, []);
                break;

            // And so may it switch one radio: the same device setting, one radio at a time.
            case NodeOp.SetRadio:
            {
                var (radio, on) = NodeWire.DecodeRadioSwitch(data?.CreateByteArray());
                Block(_host.SetRadioAsync(radio, on));
                WriteOk(reply, []);
                break;
            }

            // Quiet help. Starting one is the person's own action in whichever app they opened; the phone's lock
            // is the gate, as it is for every other call.
            case NodeOp.GetHelp:
                WriteOk(reply, NodeWire.EncodeHelpReport(Block(_host.GetHelpAsync())));
                break;

            // Aether Aware only ever reports. There is nothing to set: it is switched like a radio, in the radio list.
            case NodeOp.GetAware:
                WriteOk(reply, NodeWire.EncodeAwareReport(Block(_host.GetAwareAsync())));
                break;

            case NodeOp.StartHelp:
                WriteOk(reply, NodeWire.EncodeFlag(Block(_host.StartHelpAsync(NodeWire.DecodeHelpKind(data?.CreateByteArray())))));
                break;

            case NodeOp.MarkSafe:
                Block(_host.MarkSafeAsync());
                WriteOk(reply, []);
                break;

            case NodeOp.SetHelpGuardians:
                Block(_host.SetHelpGuardiansAsync(NodeWire.DecodeHelpGuardians(data?.CreateByteArray())));
                WriteOk(reply, []);
                break;

            case NodeOp.SetHelpOptions:
            {
                var (triggers, advert) = NodeWire.DecodeHelpOptions(data?.CreateByteArray());
                Block(_host.SetHelpOptionsAsync(triggers, advert));
                WriteOk(reply, []);
                break;
            }

            case NodeOp.GetInbox:
                WriteOk(reply, NodeWire.EncodeInbox(Block(_host.GetInboxAsync(data?.ReadInt() ?? 50))));
                break;

            case NodeOp.GetLink:
                WriteOk(reply, NodeWire.EncodeLink(Block(_host.GetLinkAsync())));
                break;

            // Whichever app asks, the node hands the words out only right after the person confirmed it is
            // them on AetherNetService's own prompt (AetherNodeService's owner confirmation); otherwise it
            // answers NodeLocked, "confirm it's you first".
            case NodeOp.GetRecoveryPhrase:
                WriteOk(reply, NodeWire.EncodePhrase(Block(_host.GetRecoveryPhraseAsync())));
                break;

            case NodeOp.Subscribe:
                Subscribe(caller, data?.ReadStrongBinder());
                WriteOk(reply, []);
                break;

            case NodeOp.Unsubscribe:
                if (_subscribers.Remove(caller) is { } gone)
                {
                    gone.Stop();
                    Say($"{gone.App} stopped listening");
                }

                WriteOk(reply, []);
                break;
        }
    }

    /// <summary>
    /// <paramref name="caller"/>'s pushes go to <paramref name="sink"/> from now on, in place of any it had before, until
    /// it unsubscribes or Android says its process has gone. Every other app's stay as they are.
    /// </summary>
    private void Subscribe(PushCaller caller, IBinder? sink)
    {
        // Its last subscription stops first, so nothing reaches it twice.
        var replaced = _subscribers.Remove(caller);
        replaced?.Stop();
        if (sink is null)
        {
            if (replaced is not null) Say($"{replaced.App} stopped listening");
            return;
        }

        var subscriber = new Subscriber(this, caller, App(caller), sink);
        try
        {
            sink.LinkToDeath(subscriber, 0);
        }
        catch (RemoteException)
        {
            Say($"{subscriber.App} had gone before it could listen");
            return;
        }

        try
        {
            subscriber.Start(_host);
        }
        catch
        {
            subscriber.Stop();
            throw;
        }

        _subscribers.Add(caller, subscriber);

        // Gone between the watch and now: its death notice found nothing to drop, so it is dropped here.
        if (!sink.IsBinderAlive && _subscribers.Remove(caller, subscriber))
        {
            subscriber.Stop();
            Say($"{subscriber.App} had gone before it could listen");
            return;
        }

        Say(replaced is null ? $"{subscriber.App} is listening" : $"{subscriber.App} is listening again, on a new callback");
    }

    /// <summary>Android's notice that the process behind a subscription has gone: its pushes stop, and nobody else's.</summary>
    private void Gone(Subscriber subscriber)
    {
        if (!_subscribers.Remove(subscriber.Caller, subscriber)) return;
        subscriber.Stop();
        Say($"{subscriber.App} has gone, so nothing more is pushed to it");
    }

    /// <summary>Writes what happened to a subscription, and how many apps are listening after it.</summary>
    private void Say(string what)
    {
        var listening = _subscribers.Count;
        global::Android.Util.Log.Info(Tag, $"{what}; {listening} {(listening == 1 ? "app is" : "apps are")} listening");
    }

    /// <summary>The calling app's package and its process, as the log names them.</summary>
    private string App(PushCaller caller)
    {
        string? package = null;
        try
        {
            package = _packages.GetPackagesForUid(caller.Uid)?.FirstOrDefault();
        }
        catch (Exception)
        {
            // Named by its user id instead.
        }

        return $"{package ?? $"uid {caller.Uid}"} (pid {caller.Pid})";
    }

    /// <summary>The calling app's package, checked against its grant. Throws when it may not bind.</summary>
    private void RequireGrant()
    {
        var uid = Binder.CallingUid;
        if (uid == _ownUid)
        {
            return;   // the node app itself is always allowed
        }

        var appId = _packages.GetPackagesForUid(uid)?.FirstOrDefault();
        if (string.IsNullOrEmpty(appId))
        {
            throw new AetherNodeException(AetherNodeErrorCode.GrantRequired, "the calling app could not be identified");
        }

        var grant = _grants.Get(appId);
        if (grant.CanBind)
        {
            return;
        }

        if (grant.State == GrantState.Revoked)
        {
            throw new AetherNodeException(AetherNodeErrorCode.GrantDenied, "this app's link was revoked");
        }

        // Record that this app is asking, so the node app can surface an approval to the user.
        if (grant.State == GrantState.Absent)
        {
            _grants.Save(AppGrant.Requested(appId));
        }

        throw new AetherNodeException(AetherNodeErrorCode.GrantRequired, "this app has not been granted a link yet");
    }

    private static T Block<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Block(Task task) => task.GetAwaiter().GetResult();

    private static void WriteOk(Parcel? reply, byte[] result)
    {
        reply?.WriteInt(1);
        reply?.WriteByteArray(result);
    }

    private static void WriteError(Parcel? reply, AetherNodeErrorCode code, string message)
    {
        reply?.WriteInt(0);
        reply?.WriteInt((int)code);
        reply?.WriteString(message);
    }

    /// <summary>
    /// One app process's subscription: the callback its pushes go to, the node's events hooked to it, and the watch on its
    /// process, through which Android says when it has gone.
    /// </summary>
    private sealed class Subscriber(NodeServiceBinder owner, PushCaller caller, string app, IBinder sink)
        : global::Java.Lang.Object, IBinderDeathRecipient
    {
        private IDisposable? _subscription;
#if NET10_0_OR_GREATER
        private Action<NodeOp, byte[]>? _told;
#endif

        /// <summary>The process that subscribed.</summary>
        public PushCaller Caller { get; } = caller;

        /// <summary>Its package and process, as the log names them.</summary>
        public string App { get; } = app;

        /// <summary>Its callback.</summary>
        public IBinder Sink { get; } = sink;

        /// <summary>What carries the pushes to its callback.</summary>
        public EventForwarder Forwarder { get; } = new(sink, app);

        /// <summary>The node's events, and what the classes that joined from the Aether app say changed, go to it from now.</summary>
        public void Start(IAetherNodeClient host)
        {
            _subscription = host.Subscribe(Forwarder);
#if NET10_0_OR_GREATER
            _told = Forwarder.Push;
            NodeAnswers.Told += _told;
#endif
        }

        /// <summary>Nothing more goes to it, and Android's notice of its death is no longer wanted.</summary>
        public void Stop()
        {
#if NET10_0_OR_GREATER
            if (Interlocked.Exchange(ref _told, null) is { } told) NodeAnswers.Told -= told;
#endif
            Interlocked.Exchange(ref _subscription, null)?.Dispose();
            try
            {
                Sink.UnlinkToDeath(this, 0);
            }
            catch (Exception)
            {
                // Never watched, or the notice has come already.
            }
        }

        /// <summary>Android's notice that the process behind the callback has gone.</summary>
        public void BinderDied() => owner.Gone(this);
    }

    /// <summary>Forwards node events to one app's callback binder as one-way transactions.</summary>
    private sealed class EventForwarder(IBinder sink, string app) : IAetherNodeEvents
    {
        private readonly PushBackoff _backoff = new();

        // 1 while pushes to the app fail: said once when they start failing, and once when they get through again.
        private int _failing;

        /// <summary>The app called in: it is awake, so pushes to it go again at once.</summary>
        public void Woke() => _backoff.Woke();

        public void OnInbound(InboundMessage message) => Push(NodeOp.EventInbound, NodeWire.EncodeInbound(message));

        public void OnLinkChanged(NodeLinkStatus status) => Push(NodeOp.EventLink, NodeWire.EncodeLink(status));

        public void OnGrantChanged(GrantState state) => Push(NodeOp.EventGrant, NodeWire.EncodeGrant(state));

        public void OnDelivered(Guid messageId) => Push(NodeOp.EventDelivered, NodeWire.EncodeDelivered(messageId));

        public void OnAwareChanged(AwareReport report) => Push(NodeOp.EventAware, NodeWire.EncodeAwareReport(report));

        public void OnHelpChanged(HelpReport report) => Push(NodeOp.EventHelp, NodeWire.EncodeHelpReport(report));

        /// <remarks>
        /// Each Parcel and each failure is a Java object this process holds a reference to, and a process may hold
        /// 51,200 before Android aborts it. Both are let go of here, at once, rather than whenever the collector gets
        /// round to them; and an app that fails is left alone, longer each time, until it calls in (<see cref="PushBackoff"/>).
        /// </remarks>
        public void Push(NodeOp op, byte[] payload)
        {
            var now = global::System.Environment.TickCount64;
            if (!_backoff.MayTry(now)) return;

            using var data = Parcel.Obtain();
            try
            {
                data.WriteByteArray(payload);
                if (sink.Transact((int)op, data, null, TransactionFlags.Oneway)) Delivered();
                else Failed(now, "its callback did not take it");
            }
            catch (global::Java.Lang.Throwable failed)
            {
                // Frozen in the background, or gone: its next call wakes it, or Android's notice that it has gone ends it.
                Failed(now, failed.GetType().Name);
                failed.Dispose();
            }
            catch (Exception failed)
            {
                Failed(now, failed.GetType().Name);
            }
            finally
            {
                data.Recycle();
            }
        }

        private void Delivered()
        {
            _backoff.Delivered();
            if (Interlocked.Exchange(ref _failing, 0) == 1)
                global::Android.Util.Log.Info(Tag, $"pushes to {app} get through again");
        }

        private void Failed(long now, string why)
        {
            _backoff.Failed(now);
            if (Interlocked.Exchange(ref _failing, 1) == 0)
                global::Android.Util.Log.Warn(Tag, $"a push to {app} failed ({why}): it is left alone, longer each time, until it calls in");
        }
    }
}
#endif
