// SPDX-License-Identifier: MIT
using Aether.Shared.Services;
using Aether.Shared.State.Said;
using AetherNet.Voice.Models;
using Fluxor;

namespace Aether.Shared.State.Calls;

/// <summary>
/// Keeps a call's microphone while Aether is off the screen: AetherNetService is asked to hold the call while Aether is on
/// it (<see cref="ICallHold"/> says why).
/// </summary>
/// <remarks>
/// <para>
/// Asked as a call this phone places starts calling, as a call connects, as a group call is joined, and again each time
/// Aether comes back on the screen during one. Answering asks first of all, in <see cref="CallsEffects"/>, before the answer
/// reaches the service.
/// </para>
/// <para>
/// Each call is asked for once while it lasts, and again only after Aether was away or an ask was refused: a call is told
/// about many times while it lasts, and not every word about it is an ask.
/// </para>
/// </remarks>
public sealed class CallHoldEffects : IDisposable
{
    private readonly ICallHold? _hold;
    private readonly object _gate = new();

    // The one-to-one call as last told while it is live, and the call last held.
    private Guid? _call;
    private Guid? _heldCall;

    // In a group call as last said, and whether that call is held.
    private bool _inGroup;
    private bool _heldGroup;

    public CallHoldEffects(ICallHold? hold = null)
    {
        _hold = hold;
        if (_hold is not null) _hold.Back += OnBack;
    }

    /// <summary>What AetherNetService says about the call: one calling or connected, and not held yet, is held.</summary>
    [EffectMethod]
    public Task OnTold(CallsToldAction action, IDispatcher dispatcher)
    {
        var call = action.Said.Current is { State: CallState.Outgoing or CallState.Connected } live ? live.Id : (Guid?)null;
        bool ask;
        lock (_gate)
        {
            _call = call;
            if (call is null) _heldCall = null;
            ask = call is not null && call != _heldCall;
        }

        if (ask) HoldCall(call!.Value);
        return Task.CompletedTask;
    }

    /// <summary>What AetherNetService says about group calls: one joined, and not held yet, is held.</summary>
    [EffectMethod]
    public Task OnSaid(SaidAction action, IDispatcher dispatcher)
    {
        if (action.Said is not GroupCallState group) return Task.CompletedTask;

        bool ask;
        lock (_gate)
        {
            _inGroup = group.Joined;
            if (!_inGroup) _heldGroup = false;
            ask = _inGroup && !_heldGroup;
        }

        if (ask) HoldGroup();
        return Task.CompletedTask;
    }

    // Back on the screen during a call: asked again, whatever was asked before. An ask that was not needed changes nothing,
    // and one refused while Aether was away is only ever put right from here.
    private void OnBack()
    {
        Guid? call;
        bool group;
        lock (_gate)
        {
            call = _call;
            group = _inGroup;
        }

        if (call is { } id) HoldCall(id);
        else if (group) HoldGroup();
    }

    private void HoldCall(Guid id)
    {
        if (_hold?.Hold() != true) return;
        lock (_gate)
        {
            if (_call == id) _heldCall = id;
        }
    }

    private void HoldGroup()
    {
        if (_hold?.Hold() != true) return;
        lock (_gate)
        {
            if (_inGroup) _heldGroup = true;
        }
    }

    public void Dispose()
    {
        if (_hold is not null) _hold.Back -= OnBack;
    }
}
