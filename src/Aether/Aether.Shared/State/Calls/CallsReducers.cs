// SPDX-License-Identifier: MIT
using Fluxor;

namespace Aether.Shared.State.Calls;

/// <summary>How what AetherNetService says becomes what the call screens draw.</summary>
public static class CallsReducers
{
    /// <summary>
    /// The service's word replaces what was held, whole: it is the truth about the call, not a change to merge into a
    /// guess.
    /// </summary>
    [ReducerMethod]
    public static CallsState OnTold(CallsState state, CallsToldAction action) => action.Said with { Known = true };
}
