// SPDX-License-Identifier: MIT
using System.Text.Json;
using Aether.Shared.Cache;
using Aether.Shared.Services;
using AetherNetNodeService.Ipc;
using Fluxor;
using Microsoft.Extensions.Logging;

namespace Aether.Shared.State.Calls;

/// <summary>
/// A person's taps on a call, taken to AetherNetService, and what it says afterwards, brought back.
/// </summary>
/// <remarks>
/// Every request is followed by a read. The screen then shows the service's answer even before its push arrives, and
/// shows the truth when a request fails, never what the tap hoped for.
/// </remarks>
public sealed class CallsEffects(IServiceCall line, ILogger<CallsEffects>? log = null, ICallHold? hold = null)
{
    /// <summary>What the service holds about calls now.</summary>
    [EffectMethod(typeof(ReadCallsAction))]
    public Task OnRead(IDispatcher dispatcher) => ReadAsync(dispatcher);

    /// <summary>Starts a call.</summary>
    [EffectMethod]
    public Task OnPlace(PlaceCallAction action, IDispatcher dispatcher)
        => AskAsync(dispatcher, NodeOp.CallCall, new { peerTag = action.PeerTag, withVideo = action.WithVideo });

    /// <summary>Answers the call that is ringing.</summary>
    /// <remarks>
    /// The call is held first (<see cref="CallHoldEffects"/>), while the tap still has Aether on the screen: a person who
    /// answers and leaves at once is heard all the same, where a hold asked for once the answer is read would come too late.
    /// </remarks>
    [EffectMethod(typeof(AnswerCallAction))]
    public Task OnAnswer(IDispatcher dispatcher)
    {
        hold?.Hold();
        return AskAsync(dispatcher, NodeOp.CallAnswer, null);
    }

    /// <summary>Turns down the call that is ringing.</summary>
    [EffectMethod(typeof(DeclineCallAction))]
    public Task OnDecline(IDispatcher dispatcher) => AskAsync(dispatcher, NodeOp.CallDecline, null);

    /// <summary>Ends the call.</summary>
    [EffectMethod]
    public Task OnHangUp(HangUpCallAction action, IDispatcher dispatcher)
        => AskAsync(dispatcher, NodeOp.CallHangUp, new { reason = action.Reason });

    /// <summary>Puts the call away to a bar, or brings it back.</summary>
    [EffectMethod]
    public Task OnMinimise(MinimiseCallAction action, IDispatcher dispatcher)
        => AskAsync(dispatcher, NodeOp.CallSetMinimised, new { minimised = action.Minimised });

    /// <summary>Mutes or unmutes the microphone.</summary>
    [EffectMethod]
    public Task OnMute(MuteCallAction action, IDispatcher dispatcher)
        => AskAsync(dispatcher, NodeOp.CallSetMuted, new { muted = action.Muted });

    /// <summary>Turns the camera on or off.</summary>
    [EffectMethod]
    public Task OnVideo(SetCallVideoAction action, IDispatcher dispatcher)
        => AskAsync(dispatcher, NodeOp.CallSetVideo, new { on = action.On });

    /// <summary>Swaps between the front and the back camera.</summary>
    [EffectMethod(typeof(SwitchCallCameraAction))]
    public Task OnFlip(IDispatcher dispatcher) => AskAsync(dispatcher, NodeOp.CallSwitchCamera, null);

    /// <summary>Moves the sound to the speaker, or back to the earpiece.</summary>
    [EffectMethod]
    public Task OnSpeaker(SetCallSpeakerphoneAction action, IDispatcher dispatcher)
        => AskAsync(dispatcher, NodeOp.SetCallSpeakerphoneOn, new { value = action.On });

    // The arguments go as JSON named as the service's own parameters, the way the menu has always sent them.
    private async Task AskAsync(IDispatcher dispatcher, NodeOp op, object? args)
    {
        try
        {
            var bytes = args is null ? null : JsonSerializer.SerializeToUtf8Bytes(args, ServiceMenu.Json);
            await line.CallAsync((int)op, bytes).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "AetherNetService did not take {Op}", op);
        }

        await ReadAsync(dispatcher).ConfigureAwait(false);
    }

    private async Task ReadAsync(IDispatcher dispatcher)
    {
        try
        {
            var said = await line.CallAsync((int)NodeOp.GetCall).ConfigureAwait(false);
            if (ServiceMenu.Read<CallsState>(said) is { } state) dispatcher.Dispatch(new CallsToldAction(state));
        }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "could not read the call from AetherNetService");
        }
    }
}
