using Android.Content;
using Android.Content.PM;
using Android.OS;
using Aether.Shared.Cache;
using AetherNetNodeService.Client;

namespace Aether.Platforms.Android;

/// <summary>
/// Calls AetherNetService across the binder: bind, send the call, read the answer — in the service's own format.
/// </summary>
/// <remarks>
/// It is also how the app tells whether AetherNetService is on the phone at all, for the install flow to offer it.
/// </remarks>
public sealed class AndroidServiceCall : IServiceCall, INodeConnector
{
    private const string ServicePackage = "com.bhengubv.aethernetservice";

    // How long a connect keeps binding while the service is away — restarted, updated — before it says it did not answer.
    private static readonly TimeSpan BindWithin = TimeSpan.FromMinutes(1);
    private const string BindAction = "com.bhengubv.aethernet.service.BIND";
    private const int Subscribe = 7;

    private readonly SemaphoreSlim _binding = new(1, 1);
    private IBinder? _service;
    private Callback? _callback;
    private Connection? _connection;
    private DeathWatch? _death;

    // This binding's wait until the service answers: bound is not answering, since a service that has just started has
    // its binder a moment before its classes.
    private Task? _answering;

    public event Action<int, byte[]>? Told;

    public event Action? Connected;

    public event Action? Disconnected;

    public bool IsConnected => _service is { IsBinderAlive: true } && _answering is { IsCompletedSuccessfully: true };

    // No MatchDefaultOnly: a service bound by its action carries no DEFAULT category, so that flag resolves nothing.
    public Task<bool> IsInstalledAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(global::Android.App.Application.Context.PackageManager?.ResolveService(BindIntent(), (PackageInfoFlags)0) is not null);

    // Reached, and answering this app: the node. Installed but not letting this app in yet: none.
    public async Task<AetherNetNodeService.IAetherNodeClient?> TryBindAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await BindAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AetherNetNodeService.AetherNodeException ex) when (ex.Code is AetherNetNodeService.AetherNodeErrorCode.GrantRequired
            or AetherNetNodeService.AetherNodeErrorCode.GrantDenied or AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable)
        {
            return null;
        }

        return ServiceMenu.Current is { } menu ? new AetherNetNodeService.NodeFromService(menu) : null;
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        // A service being updated or restarted is gone for a few seconds: bound again each second, for up to a minute,
        // before the person is told it did not answer. Reached the moment the old one died — PixieDust, 5 December, while
        // Android was still putting the update in — the one try failed at once, and the screen said "did not answer"
        // with a Try again, where in a moment it would have answered, locked, as every start is.
        var until = DateTime.UtcNow + BindWithin;
        while (true)
        {
            try
            {
                await BindAsync(cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (Exception ex) when (ex is AetherNetNodeService.AetherNodeException { Code: AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable }
                or TimeoutException && DateTime.UtcNow < until)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }

        // A wait that gave up is tried afresh when asked again.
        var answering = _answering;
        if (answering is null || answering.IsFaulted || answering.IsCanceled)
            _answering = answering = AnsweringAsync();
        await answering.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // Answering now: say so, so whoever listens can ask for what it shows.
    private async Task AnsweringAsync()
    {
        await ServiceMenu.UntilAnsweringAsync(this).ConfigureAwait(false);
        Connected?.Invoke();
    }

    public async Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default)
    {
        var op = (AetherNetNodeService.Ipc.NodeOp)code;
        var asked = global::System.Environment.TickCount64;
        var others = Interlocked.Increment(ref _inFlight) - 1;
        try
        {
            if (op != AetherNetNodeService.Ipc.NodeOp.AppVideoFrame)
                global::Android.Util.Log.Info(CallsTag, $"{op} asked, {others} other calls in flight");

            var service = await BindAsync(cancellationToken).ConfigureAwait(false);
            return await Task.Run(() =>
            {
                var sent = global::System.Environment.TickCount64;
                try
                {
                    return Transact(service, code, data =>
                    {
                        if (args is not null) data.WriteByteArray(args);
                    });
                }
                finally
                {
                    Answered(op, asked, sent);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    /// <summary>Where the calls to AetherNetService are written, in logcat: Aether's own logger writes only in Debug.</summary>
    private const string CallsTag = "Aether/ServiceCall";

    // Calls to AetherNetService still waiting for their answer, camera frames included.
    private static int _inFlight;

    // Slow camera frames since the last line about them, and when that line was written.
    private static int _slowFrames;
    private static long _framesSaidAt;

    // How long a call waited to be sent, and then for its answer. Hang up and Camera did nothing during a video call on
    // PixieDust and AngelDust (2026-12-09) and nothing said why. A camera frame is written only when slow, and then at most
    // once every two seconds with how many were, or thirty a second would bury everything else.
    private static void Answered(AetherNetNodeService.Ipc.NodeOp op, long asked, long sent)
    {
        var now = global::System.Environment.TickCount64;
        var waited = sent - asked;
        var took = now - sent;
        var others = Volatile.Read(ref _inFlight) - 1;
        if (op != AetherNetNodeService.Ipc.NodeOp.AppVideoFrame)
        {
            global::Android.Util.Log.Info(CallsTag, $"{op} waited {waited} ms to go and {took} ms for its answer, {others} other calls in flight");
            return;
        }

        if (waited + took < 1000) return;
        var slow = Interlocked.Increment(ref _slowFrames);
        var last = Interlocked.Read(ref _framesSaidAt);
        if (now - last < 2000 || Interlocked.CompareExchange(ref _framesSaidAt, now, last) != last) return;
        Interlocked.Exchange(ref _slowFrames, 0);
        global::Android.Util.Log.Warn(CallsTag, $"{slow} camera frames took a second or more; the latest waited {waited} ms to go and {took} ms for its answer, {others} other calls in flight");
    }

    // A binder call is made on the calling thread and answered there, the way Android's own bound services are.
    public byte[] Call(int code, byte[]? args = null)
    {
        if (_service is not { IsBinderAlive: true } service)
            throw new AetherNetNodeService.AetherNodeException(AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable, "AetherNetService is not connected yet");
        return Transact(service, code, data =>
        {
            if (args is not null) data.WriteByteArray(args);
        });
    }

    // The service answers 1 and the result, or 0, a code and what went wrong.
    private byte[] Transact(IBinder service, int code, Action<Parcel> write)
    {
        var data = Parcel.Obtain();
        var reply = Parcel.Obtain();
        try
        {
            write(data);
            try
            {
                service.Transact(code, data, reply, 0);
            }
            catch (RemoteException ex)
            {
                // The service's process is gone — killed, crashed, being updated. Said in the terms every caller already
                // handles, as BinderNodeClient says it, not as Android's DeadObjectException, which nothing here catches:
                // PixieDust, 5 December, the first tap after AetherNetService was updated put up "Something went wrong"
                // and nothing worked again until Reload. And the dead binding is let go, so the next call binds afresh.
                Lost(service);
                throw new AetherNetNodeService.AetherNodeException(AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable,
                    $"AetherNetService went away: {ex.Message}", ex);
            }

            if (reply.ReadInt() == 1) return reply.CreateByteArray() ?? [];
            var error = reply.ReadInt();
            throw new AetherNetNodeService.AetherNodeException((AetherNetNodeService.AetherNodeErrorCode)error, reply.ReadString() ?? "");
        }
        finally
        {
            data.Recycle();
            reply.Recycle();
        }
    }

    private static Intent BindIntent() => new Intent(BindAction).SetPackage(ServicePackage);

    // Aether is the app on screen; AetherNetService never is. From Android 14 the service may hold the microphone for a
    // call only with the on-screen rights of the app bound to it, and Android lends them only to a binding that asks
    // (API 29+). Without this the phone refused the call's microphone the moment a video call was answered, and the
    // service crashed with it (PixieDust, 2026-12-09).
    private static Bind BindFlags() =>
        OperatingSystem.IsAndroidVersionAtLeast(29) ? Bind.AutoCreate | Bind.IncludeCapabilities : Bind.AutoCreate;

    private async Task<IBinder> BindAsync(CancellationToken cancellationToken)
    {
        if (_service is { IsBinderAlive: true } bound) return bound;
        IBinder service;
        await _binding.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_service is { IsBinderAlive: true } again) return again;

            // The binding before this one, if any, goes first: one binding at a time, not one more for every time the
            // service went away.
            if (_connection is { } before)
            {
                _connection = null;
                try { global::Android.App.Application.Context.UnbindService(before); } catch (Java.Lang.Exception) { }
            }

            var connection = new Connection(this);
            if (!global::Android.App.Application.Context.BindService(BindIntent(), connection, BindFlags()))
                throw new AetherNetNodeService.AetherNodeException(AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable, "AetherNetService is not installed");
            _connection = connection;

            service = await connection.Bound.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            Adopt(service);
        }
        finally
        {
            _binding.Release();
        }

        // A fresh binding: wait, outside the lock, until the service answers it, and say so then.
        _answering = AnsweringAsync();
        return service;
    }

    /// <summary>Use this service: hear when it dies, and hand it a callback so it can tell the app when something changes.</summary>
    private void Adopt(IBinder service)
    {
        _service = service;
        _death = new DeathWatch(this, service);
        try { service.LinkToDeath(_death, 0); } catch (RemoteException) { /* already gone: the first call says so */ }

        _callback ??= new Callback(this);
        var callback = _callback;
        Transact(service, Subscribe, data => data.WriteStrongBinder(callback));
    }

    /// <summary>
    /// The service this binding held is gone: let go of it, so nothing is asked of a dead one — and say so, so the screens
    /// go back to reaching it rather than asking it.
    /// </summary>
    private void Lost(IBinder service)
    {
        if (!ReferenceEquals(_service, service)) return;
        _service = null;
        _answering = null;
        Disconnected?.Invoke();
    }

    /// <summary>
    /// Android handed the binding the service again: it restarted — updated, or killed and started again. Use the new one
    /// and say so when it answers, so the screens ask for what they show instead of waiting on the one that went.
    /// </summary>
    private void Restarted(Connection connection, IBinder service)
    {
        if (!ReferenceEquals(_connection, connection)) return;
        _ = Task.Run(() =>
        {
            try
            {
                Adopt(service);
                _answering = AnsweringAsync();
            }
            catch (AetherNetNodeService.AetherNodeException)
            {
                // Gone again before it answered: the next call binds afresh.
            }
        });
    }

    private sealed class Connection(AndroidServiceCall owner) : Java.Lang.Object, IServiceConnection
    {
        public TaskCompletionSource<IBinder> Bound { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnServiceConnected(ComponentName? name, IBinder? service)
        {
            if (service is null) return;
            if (!Bound.TrySetResult(service)) owner.Restarted(this, service);
        }

        public void OnServiceDisconnected(ComponentName? name)
        {
            // The service's process went. Android keeps the binding and connects it again when the service is back.
            if (owner._service is { } gone) owner.Lost(gone);
        }

        // The binding itself is dead: Android says so when the service's app is updated or reinstalled while a bind is
        // open or on its way, and nothing arrives on it again. A bind still waiting is told now — PixieDust, 5 December:
        // the bind made the moment the old service died was force-stopped as the update finished ("pkg removed"), and
        // Aether waited out its 20 seconds on it before binding afresh. The next bind lets this one go (BindAsync).
        public void OnBindingDied(ComponentName? name)
        {
            Bound.TrySetException(new AetherNetNodeService.AetherNodeException(AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable,
                "AetherNetService's binding died — its app was updated or reinstalled"));
            if (owner._service is { } gone) owner.Lost(gone);
        }

        // The service answered the bind with no interface at all: told now, not after the bind's 20 seconds.
        public void OnNullBinding(ComponentName? name)
            => Bound.TrySetException(new AetherNetNodeService.AetherNodeException(AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable,
                "AetherNetService answered the bind with nothing"));
    }

    private sealed class DeathWatch(AndroidServiceCall owner, IBinder service) : Java.Lang.Object, IBinderDeathRecipient
    {
        public void BinderDied() => owner.Lost(service);
    }

    private sealed class Callback(AndroidServiceCall owner) : Binder
    {
        protected override bool OnTransact(int code, Parcel? data, Parcel? reply, int flags)
        {
            var body = data?.CreateByteArray() ?? [];
            Heard(code, body.Length);
            owner.Told?.Invoke(code, body);
            return true;
        }
    }

    // Each kind of push from AetherNetService since the last line about it, and when that line was written.
    private static readonly object HeardGate = new();
    private static readonly Dictionary<int, (int Since, long SaidAt)> HeardKinds = new();

    // Each kind of push is written the first time it arrives, then at most every five seconds with how many came since.
    // A screen that does not change when the service says it changed has to show whether the word arrived at all:
    // AngelDust (2026-12-10) rang in the service for an incoming call that never reached Aether's screen.
    private static void Heard(int code, int bytes)
    {
        var now = global::System.Environment.TickCount64;
        int since;
        lock (HeardGate)
        {
            if (HeardKinds.TryGetValue(code, out var was) && now - was.SaidAt < 5000)
            {
                HeardKinds[code] = (was.Since + 1, was.SaidAt);
                return;
            }

            since = was.Since;
            HeardKinds[code] = (0, now);
        }

        var op = (AetherNetNodeService.Ipc.NodeOp)code;
        global::Android.Util.Log.Info(CallsTag, since > 0
            ? $"told {op} ({bytes} bytes), and {since} more since the last line about it"
            : $"told {op} ({bytes} bytes)");
    }
}
