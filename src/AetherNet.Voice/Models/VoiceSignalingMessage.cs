// SPDX-License-Identifier: MIT

namespace AetherNet.Voice.Models;

/// <summary>
/// Kind of voice signaling message. Carried in the JSON payload of a
/// <see cref="AetherNet.Protocol.PacketType.VoiceSignaling"/> packet under the <c>kind</c> field.
/// </summary>
public enum SignalingKind : byte
{
    /// <summary>Caller initiates a call. Includes proposed codec list.</summary>
    Offer = 0,
    /// <summary>Callee accepts. Includes the chosen codec.</summary>
    Answer = 1,
    /// <summary>Either party ends the call.</summary>
    Hangup = 2,
    /// <summary>Either party rings out / tears down due to timeout. Equivalent to a Hangup with <see cref="HangupReason.Timeout"/>.</summary>
    Timeout = 3,
    /// <summary>Caller cancels before answer.</summary>
    Cancel = 4,
    /// <summary>
    /// A goodbye (<see cref="Hangup"/>, <see cref="Timeout"/> or <see cref="Cancel"/>) was heard. The phone that said it
    /// says it again until it hears this, so one lost packet never leaves the other phone in a call that is over. A phone
    /// that does not know it ignores it, and the goodbye is simply said a few more times.
    /// </summary>
    HangupAck = 5,
}

/// <summary>
/// Signaling envelope serialized into <see cref="AetherNet.Protocol.PacketType.VoiceSignaling"/>
/// packet payloads. JSON-encoded with snake_case property names so other-language
/// implementations can produce / consume identical bytes.
/// </summary>
public sealed class VoiceSignalingMessage
{
    /// <summary>Discriminator — drives the state-machine transition on receive.</summary>
    public SignalingKind Kind { get; set; }

    /// <summary>Call this message refers to.</summary>
    public Guid CallId { get; set; }

    /// <summary>UHID of the node that sent this signaling message.</summary>
    public string FromUhid { get; set; } = string.Empty;

    /// <summary>UHID of the node addressed by this signaling message.</summary>
    public string ToUhid { get; set; } = string.Empty;

    /// <summary>For <see cref="SignalingKind.Offer"/>: codec names this caller can encode/decode, in preference order. Ignored for other kinds.</summary>
    public IReadOnlyList<string> ProposedCodecs { get; set; } = Array.Empty<string>();

    /// <summary>For <see cref="SignalingKind.Answer"/>: the single codec the callee chose from the proposal. Empty for other kinds.</summary>
    public string SelectedCodec { get; set; } = string.Empty;

    /// <summary>For <see cref="SignalingKind.Answer"/>: sample rate the callee will encode at. 0 for other kinds.</summary>
    public int SampleRateHz { get; set; }

    /// <summary>
    /// The voice frame, in milliseconds. In an <see cref="SignalingKind.Offer"/>, the longest frame the caller sends and
    /// plays; in an <see cref="SignalingKind.Answer"/>, the frame both phones use from then on. 0 — and absent from the
    /// JSON — for other kinds and from a phone that predates it, which uses
    /// <see cref="AetherNet.Constants.ProtocolConstants.VoiceFrameDurationMs"/>; written only when set, so every other
    /// message is the bytes it always was, and a port that does not know it reads past it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int FrameDurationMs { get; set; }

    /// <summary>
    /// For <see cref="SignalingKind.Offer"/>: the call is a video call, so the phone it rings says so before anyone answers,
    /// and turns its camera on as it answers. False — and absent from the JSON — for a voice call, for other kinds, and from
    /// a phone that predates it, whose call rings as a voice call; written only when set, so every other message is the
    /// bytes it always was, and a port that does not know it reads past it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WithVideo { get; set; }

    /// <summary>For <see cref="SignalingKind.Hangup"/> and <see cref="SignalingKind.Timeout"/>: reason code.</summary>
    public HangupReason Reason { get; set; } = HangupReason.Unknown;

    /// <summary>UTC timestamp of the signaling message.</summary>
    public DateTime SentAt { get; set; } = DateTime.UtcNow;
}
