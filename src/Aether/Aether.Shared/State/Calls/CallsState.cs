// SPDX-License-Identifier: MIT
using AetherNet.Voice.Models;
using Fluxor;

namespace Aether.Shared.State.Calls;

/// <summary>
/// The call, as AetherNetService last said it: what every call screen draws.
/// </summary>
/// <remarks>
/// <para>
/// Filled only from the service's own words, its push (<c>EventCall</c>) and its answer to <c>GetCall</c>, so a screen never
/// guesses at a call. The property names are the service's, so its words read straight into this.
/// </para>
/// <para>
/// It replaces a cache that kept the service's last bytes behind each class and asked again on the page's own thread.
/// That left AngelDust (2026-12-10) ringing in the service with nothing on its screen, and Call and Video call greyed out
/// over a link that was up. This is txtMe's way: a feature state that the service's word replaces whole, and that every
/// screen reads.
/// </para>
/// </remarks>
[FeatureState]
public sealed record CallsState
{
    /// <summary>False until AetherNetService has said anything about calls since the app reached it.</summary>
    public bool Known { get; init; }

    /// <summary>Whether a call can be started from this phone now.</summary>
    public bool CanCall { get; init; }

    /// <summary>Whether this phone's camera can be turned on in the call now.</summary>
    public bool CanSendVideo { get; init; }

    /// <summary>Whether the call's sound can move between the earpiece and the speaker.</summary>
    public bool CanSwitchSpeaker { get; init; }

    /// <summary>Why a call cannot be started, in the person's words; null when it can.</summary>
    public string? CannotCallReason { get; init; }

    /// <summary>Why the camera cannot be turned on, in the person's words; null when it can.</summary>
    public string? CannotSendVideoReason { get; init; }

    /// <summary>The call there is, ringing, calling or connected; null when there is none.</summary>
    public VoiceCallSession? Current { get; init; }

    /// <summary>How long the call had been connected when the service said this.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Whether this device has a camera, so a video call can be offered at all.</summary>
    public bool HasCamera { get; init; }

    /// <summary>Whether the call is put away to a bar.</summary>
    public bool IsMinimised { get; init; }

    /// <summary>Whether this phone's microphone is muted in the call.</summary>
    public bool IsMuted { get; init; }

    /// <summary>Whether the link under the call is struggling enough to say so.</summary>
    public bool LinkIsStruggling { get; init; }

    /// <summary>Who the call is with.</summary>
    public string? PeerTag { get; init; }

    /// <summary>Whether the call's sound is on the speaker.</summary>
    public bool SpeakerphoneOn { get; init; }

    /// <summary>Whether the other phone is sending its camera.</summary>
    public bool TheirVideoOn { get; init; }

    /// <summary>Whether this phone is sending its camera.</summary>
    public bool VideoOn { get; init; }
}
