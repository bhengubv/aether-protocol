using System.Runtime.CompilerServices;
using System.Text.Json;
using AetherNetNodeService.Ipc;

namespace Aether.Shared.Cache;

/// <summary>
/// The menu, as the app's pages use it: a request by its line on <see cref="NodeOp"/>, its arguments as JSON named as
/// the method's parameters, and its answer read back.
/// </summary>
/// <remarks>
/// <para>
/// The classes the pages call (<c>ChatService</c> and the rest) keep their names and their requests here, each one
/// line on the menu: the work is done in AetherNetService.
/// </para>
/// <para>
/// What each class holds is not kept here. It is the app's state (<c>Aether.Shared.State.Said</c>), taken from the
/// service's pushes and answers into the store its screens read and redraw from. A class only says, after a request,
/// that what it holds may have changed (<see cref="AskAgain"/>), and the state asks the service again. A copy kept here
/// was a second truth that a screen could read without ever hearing it change.
/// </para>
/// </remarks>
public sealed class ServiceMenu
{
    /// <summary>The same reading the service writes with: web names, enums as their numbers.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IServiceCall _service;

    public ServiceMenu(IServiceCall service)
    {
        _service = service;
        _service.Told += OnTold;
        Current = this;
    }

    /// <summary>
    /// The menu, for what a page makes for itself with <c>new</c> (a Lab) rather than being handed.
    /// </summary>
    public static ServiceMenu? Current { get; private set; }

    /// <summary>The menu, for what is made with <c>new</c>; says so when the app has not connected it yet.</summary>
    public static ServiceMenu Now => Current
        ?? throw new AetherNetNodeService.AetherNodeException(AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable, "AetherNetService is not connected yet");

    /// <summary>The line to the service underneath.</summary>
    public IServiceCall Line => _service;

    /// <summary>What the service said changed: the push, and its bytes.</summary>
    public event Action<NodeOp, byte[]>? Told;

    /// <summary>Ask, and wait here for the answer.</summary>
    public T Call<T>(NodeOp op, object? args = null) => Read<T>(_service.Call((int)op, Bytes(args)));

    /// <summary>Ask, and wait here until it is done.</summary>
    public void Call(NodeOp op, object? args = null) => _service.Call((int)op, Bytes(args));

    /// <summary>Ask, and carry on until the answer comes.</summary>
    public async Task<T> CallAsync<T>(NodeOp op, object? args = null, CancellationToken cancellationToken = default)
        => Read<T>(await _service.CallAsync((int)op, Bytes(args), cancellationToken).ConfigureAwait(false));

    /// <summary>Ask, and carry on until it is done.</summary>
    public async Task CallAsync(NodeOp op, object? args = null, CancellationToken cancellationToken = default)
        => await _service.CallAsync((int)op, Bytes(args), cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// What the class whose pushes are <paramref name="changed"/> holds may have changed, because a page just asked it to
    /// do something: its state asks the service again. Its push may follow, and may not.
    /// </summary>
    public void AskAgain(NodeOp changed) => Stale?.Invoke(changed, false);

    /// <summary>
    /// The class whose pushes are <paramref name="changed"/> was just made afresh in the service (a Lab its page opened):
    /// what its state said belongs to the one before, so it is forgotten, then asked for.
    /// </summary>
    public void AskAfresh(NodeOp changed) => Stale?.Invoke(changed, true);

    /// <summary>
    /// A class's state is to be asked for again, and whether forgotten first: heard by the app's state, which asks.
    /// </summary>
    public event Action<NodeOp, bool>? Stale;

    /// <summary>A push's bytes, read as what it carries.</summary>
    public static T Read<T>(byte[] body)
        => body is { Length: > 0 } ? JsonSerializer.Deserialize<T>(body, Json)! : default!;

    /// <summary>
    /// Until AetherNetService answers its menu. A service that has just started is reachable before its classes are
    /// made, and says so ("still starting"); this asks again until it answers, for up to a minute.
    /// </summary>
    /// <remarks>
    /// A service that is locked — AetherNet works only on a device with a screen lock, and opens nothing until that lock
    /// has been passed since it started — says so too, and why (<see cref="LockChanged"/>): this keeps asking for as long
    /// as it is locked, because the unlock is the person's to make, and says when it is not locked any more. A key the
    /// device destroyed is not waited out: it needs the 24 recovery words, so it is thrown for the screen to ask.
    /// </remarks>
    /// <exception cref="AetherNetNodeService.AetherNodeException">
    /// It did not answer within the minute, or said no — <c>NodeLocked</c> with <see cref="AetherNetNodeService.NodeLockWords.KeyLost"/>
    /// when the key is gone.
    /// </exception>
    public static async Task UntilAnsweringAsync(IServiceCall line, CancellationToken cancellationToken = default)
    {
        var until = DateTime.UtcNow + AnswerWithin;
        var kept = Locks.GetValue(line, _ => new StrongBox<AetherNetNodeService.LockReason?>());
        AetherNetNodeService.LockReason? locked = null;
        try
        {
            while (true)
            {
                try
                {
                    await line.CallAsync((int)NodeOp.GetWarmUp, null, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (AetherNetNodeService.AetherNodeException ex)
                    when (ex.Code == AetherNetNodeService.AetherNodeErrorCode.NodeUnavailable && DateTime.UtcNow < until)
                {
                    await Task.Delay(AskAgainAfter, cancellationToken).ConfigureAwait(false);
                }
                catch (AetherNetNodeService.AetherNodeException ex)
                    when (ex.Code == AetherNetNodeService.AetherNodeErrorCode.NodeLocked
                        && AetherNetNodeService.NodeLockWords.ReasonOf(ex.Message) is var reason
                        && reason is AetherNetNodeService.LockReason.Locked or AetherNetNodeService.LockReason.NoScreenLock)
                {
                    if (locked != reason)
                    {
                        locked = reason;
                        lock (kept) kept.Value = reason;
                        LockChanged?.Invoke(reason);
                    }

                    // Waiting on the person: as long as it takes, asked again each second, and the minute for "still
                    // starting" counted from when it unlocks.
                    until = DateTime.UtcNow + AnswerWithin;
                    await Task.Delay(AskAgainWhileLocked, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (locked is not null)
            {
                lock (kept) kept.Value = null;
                LockChanged?.Invoke(null);
            }
        }
    }

    /// <summary>
    /// AetherNetService is locked, and why (<see cref="AetherNetNodeService.LockReason.Locked"/> waiting for the device's
    /// unlock, or <see cref="AetherNetNodeService.LockReason.NoScreenLock"/>); null once it is not any more.
    /// </summary>
    /// <remarks>
    /// Said once, when it changes, to whoever listens then. A screen made later reads where things stand with
    /// <see cref="LockOf"/> as it starts listening.
    /// </remarks>
    public static event Action<AetherNetNodeService.LockReason?>? LockChanged;

    /// <summary>
    /// Why the AetherNetService on <paramref name="line"/> is locked, as it last said while it was waited for; null when it
    /// is not, or has not said.
    /// </summary>
    /// <remarks>
    /// The app reaches AetherNetService as it starts, before its first screen is made, so a locked one says so before
    /// anything listens. Heard by nothing, Aether showed "Reaching AetherNetService…" for good, with no Unlock, on
    /// AngelDust and PixieDust (2026-12-04): the screen joined a wait that had already been told.
    /// </remarks>
    public static AetherNetNodeService.LockReason? LockOf(IServiceCall line)
    {
        if (!Locks.TryGetValue(line, out var kept)) return null;
        lock (kept) return kept.Value;
    }

    // Per line, and gone with it: a test's lines do not tell another test's screen anything.
    private static readonly ConditionalWeakTable<IServiceCall, StrongBox<AetherNetNodeService.LockReason?>> Locks = new();

    private static readonly TimeSpan AnswerWithin = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan AskAgainWhileLocked = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A function a page hands to a request, answered here for every key the service will ask of it: the service
    /// cannot call back across the line, so it is sent the answers instead.
    /// </summary>
    public static Dictionary<string, T> Answer<T>(Func<string, T> ask, IEnumerable<string> keys)
    {
        var answers = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            answers[key] = ask(key);
        }

        return answers;
    }

    private static byte[]? Bytes(object? args) => args is null ? null : JsonSerializer.SerializeToUtf8Bytes(args, Json);

    private void OnTold(int code, byte[] body)
    {
        var op = (NodeOp)code;

        // A class's push goes to its state first, and is told here once the state has it (Forward): a page that reads
        // the state when it hears the push then reads the new word, not the one before it.
        if (StateTakesPushes && global::Aether.Shared.State.Said.SaidRegistry.ByChanged.ContainsKey(op)) return;
        Told?.Invoke(op, body);
    }

    /// <summary>
    /// Whether the app's state takes the classes' pushes first (its listener is drawn): they are then told here by it,
    /// through <see cref="Forward"/>, after the state has them. Without it every push is told here as it comes.
    /// </summary>
    public bool StateTakesPushes { get; set; }

    /// <summary>
    /// What a class holds changed, now that its state has it: from a push, or from asking again after a request.
    /// </summary>
    public void Forward(NodeOp op, byte[] body) => Told?.Invoke(op, body);
}
