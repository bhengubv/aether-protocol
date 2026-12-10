// SPDX-License-Identifier: MIT
using System.Text.Json;
using Aether.Shared.Cache;
using Aether.Shared.Data;
using AetherNetNodeService.Ipc;
using Fluxor;
using Microsoft.Extensions.Logging;

namespace Aether.Shared.State.Calls;

/// <summary>
/// The calls this phone has made and taken, newest first, and how many it missed: what the Calls list and the missed
/// badge draw, from AetherNetService's own record of each call.
/// </summary>
/// <remarks>
/// The Calls list read the record once, when it opened, and the badge each time the chats changed: a call declined
/// with the list open was not in it until it was opened again (PixieDust, 2026-12-10). Kept here, it is read again
/// whenever the service says anything about a call, and every screen that shows it redraws.
/// </remarks>
[FeatureState]
public sealed record CallHistoryState
{
    /// <summary>Whether the service has said yet.</summary>
    public bool Known { get; init; }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CallRecord> Calls { get; init; } = [];

    /// <summary>Calls that rang here and were never seen: not the ones this phone turned down.</summary>
    public int Missed { get; init; }
}

/// <summary>Ask AetherNetService for its record of calls.</summary>
public sealed record ReadCallHistoryAction;

/// <summary>AetherNetService's record of calls, as it said it.</summary>
public sealed record CallHistoryToldAction(IReadOnlyList<CallRecord> Calls, int Missed);

/// <summary>The record replaces what was held, whole.</summary>
public static class CallHistoryReducers
{
    [ReducerMethod]
    public static CallHistoryState OnTold(CallHistoryState state, CallHistoryToldAction action)
        => new() { Known = true, Calls = action.Calls, Missed = action.Missed };
}

/// <summary>Reading the record, and reading it again whenever a call changes.</summary>
public sealed class CallHistoryEffects(IServiceCall line, ILogger<CallHistoryEffects>? log = null)
{
    private int _reading;
    private int _again;

    /// <summary>A call rang, connected or ended: the record may have a new line.</summary>
    [EffectMethod]
    public Task OnCallTold(CallsToldAction action, IDispatcher dispatcher)
    {
        dispatcher.Dispatch(new ReadCallHistoryAction());
        return Task.CompletedTask;
    }

    /// <summary>The record as it is now; one read at a time, and one more if asked while reading.</summary>
    [EffectMethod(typeof(ReadCallHistoryAction))]
    public async Task OnRead(IDispatcher dispatcher)
    {
        if (Interlocked.Exchange(ref _reading, 1) == 1)
        {
            Interlocked.Exchange(ref _again, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _again, 0);
                try
                {
                    var calls = ServiceMenu.Read<IReadOnlyList<CallRecord>>(
                        await line.CallAsync((int)NodeOp.StoreGetCalls, JsonSerializer.SerializeToUtf8Bytes(new { limit = 200 }, ServiceMenu.Json)).ConfigureAwait(false)) ?? [];
                    var missed = ServiceMenu.Read<int>(await line.CallAsync((int)NodeOp.StoreCountMissed).ConfigureAwait(false));
                    dispatcher.Dispatch(new CallHistoryToldAction(calls, missed));
                }
                catch (Exception ex)
                {
                    log?.LogInformation("could not read the calls from AetherNetService: {Why}", ex.Message);
                }
            }
            while (Interlocked.CompareExchange(ref _again, 0, 1) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _reading, 0);
        }
    }
}
