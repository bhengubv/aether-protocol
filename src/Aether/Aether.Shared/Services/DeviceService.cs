// The app's side of the person's own devices (IDENTITY_AND_DATA_SOVEREIGNTY.md §3), on AetherNetService's menu (NodeOp):
// every member is one line on it, and the work is done in the service.
using NodeOp = AetherNetNodeService.Ipc.NodeOp;

namespace Aether.Shared.Services;

/// <summary>One of the person's other devices, as the service lists it.</summary>
/// <param name="Tag">Its AetherTag.</param>
/// <param name="Name">What it is called.</param>
/// <param name="AddedAtMs">When this device learned of it.</param>
public sealed record OwnDevice(string Tag, string Name, long AddedAtMs);

/// <summary>
/// Pairing this device with the person's others: show a code here for one of them to read, or read the code another
/// shows. Both ends confirm it is the person, each on AetherNetService's own prompt on its own device — so neither
/// device is paired on the quiet by whoever is holding it.
/// </summary>
public sealed class DeviceService
{
    private readonly global::Aether.Shared.Cache.ServiceMenu _menu;
    private readonly global::AetherNetNodeService.Client.IOwnerCheck? _owner;

    public DeviceService(global::Aether.Shared.Cache.ServiceMenu menu, global::AetherNetNodeService.Client.IOwnerCheck? owner = null)
    {
        _menu = menu;
        _owner = owner;
        _menu.Told += OnTold;
    }

    /// <summary>Raised when the person's devices change: one paired, or forgotten.</summary>
    public event Action? Changed;

    /// <summary>The person's other devices.</summary>
    public Task<IReadOnlyList<OwnDevice>> ListAsync()
        => _menu.CallAsync<IReadOnlyList<OwnDevice>>(NodeOp.DeviceList, null);

    /// <summary>
    /// A pairing code for this device, good for five minutes, as the link its QR carries: the person confirms on
    /// AetherNetService's own prompt first, as the device that reads it will.
    /// </summary>
    /// <exception cref="global::AetherNetNodeService.Client.OwnerNotConfirmedException">The person did not confirm; no code was made.</exception>
    public async Task<string> ShowCodeAsync()
    {
        await ConfirmAsync(global::AetherNetNodeService.NodeLockWords.PairThisDevice).ConfigureAwait(false);
        try
        {
            return await _menu.CallAsync<string>(NodeOp.DevicePairShow, null).ConfigureAwait(false);
        }
        catch (global::AetherNetNodeService.AetherNodeException ex) when (ex.Code == global::AetherNetNodeService.AetherNodeErrorCode.NodeLocked)
        {
            // AetherNetService did not see the person confirm on its own prompt (the minute ran out): no code, as when
            // the phone's check says no.
            throw new global::AetherNetNodeService.Client.OwnerNotConfirmedException(global::AetherNetNodeService.Client.OwnerCheck.NotConfirmed);
        }
    }

    /// <summary>
    /// Add the device whose code was read: the person confirms on AetherNetService's own prompt, then this waits until
    /// that device answers (up to three minutes: device to device, the two may have to swap who hosts first).
    /// </summary>
    /// <exception cref="global::AetherNetNodeService.Client.OwnerNotConfirmedException">The person did not confirm; nothing was sent.</exception>
    /// <exception cref="global::AetherNetNodeService.AetherNodeException">The pairing did not happen; its message says why.</exception>
    public async Task<OwnDevice> PairAsync(string code)
    {
        await ConfirmAsync(global::AetherNetNodeService.NodeLockWords.AddDevice).ConfigureAwait(false);
        try
        {
            return await _menu.CallAsync<OwnDevice>(NodeOp.DevicePair, new { card = code }).ConfigureAwait(false);
        }
        catch (global::AetherNetNodeService.AetherNodeException ex) when (ex.Code == global::AetherNetNodeService.AetherNodeErrorCode.NodeLocked)
        {
            // AetherNetService did not see the person confirm on its own prompt (the minute ran out): not added, as when
            // the phone's check says no.
            throw new global::AetherNetNodeService.Client.OwnerNotConfirmedException(global::AetherNetNodeService.Client.OwnerCheck.NotConfirmed);
        }
    }

    // The phone's own prompt, put up by AetherNetService, for one thing. Where there is none (a computer), the service
    // asks nothing either, and the device's own sign-in is the check.
    private async Task ConfirmAsync(string purpose)
    {
        if (_owner is null) return;
        var said = await _owner.ConfirmAsync(purpose).ConfigureAwait(false);
        if (said != global::AetherNetNodeService.Client.OwnerCheck.Confirmed)
            throw new global::AetherNetNodeService.Client.OwnerNotConfirmedException(said);
    }

    /// <summary>Whether a scanned code is a device's pairing code rather than a person's invite.</summary>
    public static bool IsPairingCode(string? code)
        => code is not null && code.StartsWith("aether://", StringComparison.OrdinalIgnoreCase)
            && code.Contains("/pair?", StringComparison.OrdinalIgnoreCase);

    /// <summary>Forget one of the person's devices on this device.</summary>
    public Task<bool> ForgetAsync(string tag) => _menu.CallAsync<bool>(NodeOp.DeviceForget, new { tag });

    private void OnTold(NodeOp op, byte[] body)
    {
        if (op == NodeOp.EventDevices) Changed?.Invoke();
    }
}
