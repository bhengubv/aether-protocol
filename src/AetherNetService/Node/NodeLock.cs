// SPDX-License-Identifier: MIT
using AetherNetNodeService;
using AetherNetNodeService.Host;

namespace AetherNetService;

/// <summary>Where AetherNetService's lock stands.</summary>
internal enum LockState
{
    /// <summary>Started, and waiting for the device to be unlocked.</summary>
    Locked,

    /// <summary>The device has no screen lock, so AetherNet does not run on it.</summary>
    NoScreenLock,

    /// <summary>The screen lock was removed and the device destroyed the key with it.</summary>
    KeyLost,

    /// <summary>Unlocked: the data key is open and the node can start.</summary>
    Open,
}

/// <summary>
/// Where the device keeps the key that opens AetherNetService's data, and how its own lock opens it. On a phone it is a
/// key in its secure hardware that works only once the screen lock has been passed; on a computer, Windows for the
/// person signed in.
/// </summary>
internal interface INodeSeal
{
    /// <summary>
    /// Open the data key now, if the device's lock allows it: <see cref="LockState.Open"/> with the key, or why not. The
    /// first time, a new key is made and sealed.
    /// </summary>
    LockState TryOpen(out byte[]? dataKey);

    /// <summary>
    /// For a restart AetherNetService makes itself (a radio switched): the open key, handed to the next process so it
    /// does not ask again. It lasts a minute and opens once.
    /// </summary>
    void HandOver(byte[] dataKey);

    /// <summary>
    /// Throw away the sealed key, after the device destroyed what opened it: the next <see cref="TryOpen"/> makes a new
    /// one. What was sealed under the old key cannot be opened again.
    /// </summary>
    void Forget();
}

/// <summary>
/// The lock in front of AetherNet. AetherNetService works only on a device with a screen lock, and opens nothing of
/// itself — the identity, the sessions with each contact, the radios — until that lock has been passed since it
/// started. Until then every call is answered <see cref="AetherNodeErrorCode.NodeLocked"/>, in words that say which of
/// the three it is (<see cref="NodeLockWords"/>).
/// </summary>
/// <remarks>
/// Access to the device is not the gate; access to AetherNet is. A device that is taken, or left unlocked, must not
/// hand over the person's other nodes — that would undo the point of a mesh with no centre.
/// </remarks>
internal sealed class NodeLock
{
    private readonly INodeSeal _seal;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<SealedFiles> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private byte[]? _key;

    public NodeLock(INodeSeal seal) => _seal = seal ?? throw new ArgumentNullException(nameof(seal));

    /// <summary>Where the lock stands now.</summary>
    public LockState State { get; private set; } = LockState.Locked;

    /// <summary>Completes once the lock is open, with the files sealed under its key.</summary>
    public Task<SealedFiles> Opened => _opened.Task;

    /// <summary>The sealed files, once open.</summary>
    /// <exception cref="AetherNodeException"><see cref="AetherNodeErrorCode.NodeLocked"/>: it is not open yet.</exception>
    public SealedFiles Files => _opened.Task.IsCompletedSuccessfully ? _opened.Task.Result : throw Answer();

    /// <summary>Raised when the state changes, after the change.</summary>
    public event Action<LockState>? Changed;

    /// <summary>
    /// Ask the device again whether the lock opens — after an unlock, a confirmed prompt, a screen lock set. True once
    /// open; it stays open for the life of the process.
    /// </summary>
    public bool TryOpen()
    {
        LockState before, after;
        lock (_gate)
        {
            before = State;
            if (before == LockState.Open) return true;
            after = _seal.TryOpen(out var key);
            if (after == LockState.Open)
            {
                if (key is not { Length: SealedFiles.KeyLength })
                    throw new InvalidOperationException("The device opened the lock without a data key.");
                _key = key;
                _opened.TrySetResult(new SealedFiles(key));
            }

            State = after;
        }

        if (after != before) Changed?.Invoke(after);
        return after == LockState.Open;
    }

    /// <summary>
    /// The device destroyed the key (its screen lock was removed): start again with a new one. The identity sealed under
    /// the old key is gone from this device; the 24 recovery words bring it back.
    /// </summary>
    /// <exception cref="InvalidOperationException">The lock is not in <see cref="LockState.KeyLost"/>.</exception>
    public void StartAgain()
    {
        lock (_gate)
        {
            if (State != LockState.KeyLost)
                throw new InvalidOperationException("Only a lost key is started again.");
            _seal.Forget();
            State = LockState.Locked;
        }

        Changed?.Invoke(LockState.Locked);
    }

    /// <summary>For a restart AetherNetService makes itself: the open key handed to the next process. Nothing while shut.</summary>
    public void HandOver()
    {
        byte[]? key;
        lock (_gate) key = _key;
        if (key is not null) _seal.HandOver(key);
    }

    /// <summary>What a call is told while AetherNet is shut, in the words every app reads alike.</summary>
    public AetherNodeException Answer() => State switch
    {
        LockState.NoScreenLock => new(AetherNodeErrorCode.NodeLocked, NodeLockWords.NoScreenLock),
        LockState.KeyLost => new(AetherNodeErrorCode.NodeLocked, NodeLockWords.KeyLost),
        LockState.Open => new(AetherNodeErrorCode.NodeUnavailable, StartingNode.StillStarting),
        _ => new(AetherNodeErrorCode.NodeLocked, NodeLockWords.Locked),
    };
}
