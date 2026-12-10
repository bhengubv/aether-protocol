// SPDX-License-Identifier: MIT
using AetherNet.Voice.Models;

namespace Aether.Shared.State.Calls;

/// <summary>What AetherNetService says about calls now, pushed or asked for. It replaces what was held.</summary>
public sealed record CallsToldAction(CallsState Said);

/// <summary>Ask AetherNetService what it holds about calls now.</summary>
public sealed record ReadCallsAction;

/// <summary>Call <paramref name="PeerTag"/>, with the camera on from the start when <paramref name="WithVideo"/>.</summary>
public sealed record PlaceCallAction(string PeerTag, bool WithVideo = false);

/// <summary>Answer the call that is ringing.</summary>
public sealed record AnswerCallAction;

/// <summary>Turn down the call that is ringing.</summary>
public sealed record DeclineCallAction;

/// <summary>End the call.</summary>
public sealed record HangUpCallAction(HangupReason Reason = default);

/// <summary>Put the call away to a bar, or bring it back.</summary>
public sealed record MinimiseCallAction(bool Minimised);

/// <summary>Mute or unmute this phone's microphone in the call.</summary>
public sealed record MuteCallAction(bool Muted);

/// <summary>Turn this phone's camera on or off in the call.</summary>
public sealed record SetCallVideoAction(bool On);

/// <summary>Swap between the front and the back camera.</summary>
public sealed record SwitchCallCameraAction;

/// <summary>Move the call's sound to the speaker, or back to the earpiece.</summary>
public sealed record SetCallSpeakerphoneAction(bool On);
