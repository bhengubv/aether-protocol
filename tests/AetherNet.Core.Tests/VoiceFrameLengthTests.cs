// SPDX-License-Identifier: MIT

using System.Text.Json;
using AetherNet.Constants;
using AetherNet.Core.Tests.Fakes;
using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Routing;
using AetherNet.Voice;
using AetherNet.Voice.Models;
using Xunit;

namespace AetherNet.Core.Tests;

/// <summary>
/// A call agrees its voice frame in the offer and the answer: forty milliseconds between two phones that both offer it,
/// twenty with a phone that predates the offer.
/// </summary>
/// <remarks>
/// Each frame is its own packet, and a 20 ms frame of speech — about 48 bytes of Opus — went out wrapped in about 124
/// bytes of headers and encryption before TCP, IPv6 and Wi-Fi added theirs: some 290 bytes on the air fifty times a
/// second, about seven times the codec's own rate (PixieDust and AngelDust over Wi-Fi Aware, 2026-12-12). Forty halves
/// the packets. Agreed rather than assumed, because a phone still on twenty decodes twenty and nothing else.
/// </remarks>
public sealed class VoiceFrameLengthTests
{
    private const string Caller = "caller-uhid";
    private const string Callee = "callee-uhid";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private static (VoiceCallService Svc, FakeMeshSender Sender) Phone(string me, string them)
    {
        var sender = new FakeMeshSender(me);
        sender.AddPeer(new PeerInfo { Uhid = them });
        return (new VoiceCallService(sender, new RoutingService(sender)) { GoodbyeAgainAfter = [] }, sender);
    }

    private static MeshPacket Signal(VoiceSignalingMessage message) => new()
    {
        Type = PacketType.VoiceSignaling,
        SourceUhid = message.FromUhid,
        DestinationUhid = message.ToUhid,
        Payload = JsonSerializer.SerializeToUtf8Bytes(message, Json),
    };

    private static VoiceSignalingMessage Sent(FakeMeshSender sender, SignalingKind kind) =>
        sender.Broadcasts.Concat(sender.Unicasts.Select(u => u.Packet))
            .Where(p => p.Type == PacketType.VoiceSignaling)
            .Select(p => JsonSerializer.Deserialize<VoiceSignalingMessage>(p.Payload, Json)!)
            .First(m => m.Kind == kind);

    private static async Task<VoiceCallSession> Offered(VoiceCallService callee, Guid callId, int frameMs)
    {
        VoiceCallSession? rang = null;
        callee.IncomingCall += (_, s) => rang = s;
        await callee.HandleAsync(Signal(new VoiceSignalingMessage
        {
            Kind = SignalingKind.Offer, CallId = callId, FromUhid = Caller, ToUhid = Callee,
            ProposedCodecs = ["opus"], FrameDurationMs = frameMs,
        }));
        return Assert.IsType<VoiceCallSession>(rang);
    }

    [Fact]
    public async Task A_call_offers_forty_millisecond_frames()
    {
        var (caller, sent) = Phone(Caller, Callee);

        var session = await caller.PlaceAsync(Callee, ["opus"]);

        Assert.Equal(ProtocolConstants.PreferredVoiceFrameDurationMs, Sent(sent, SignalingKind.Offer).FrameDurationMs);
        Assert.Equal(40, ProtocolConstants.PreferredVoiceFrameDurationMs);

        // Until the answer says both use it, the call is on the frame every phone plays.
        Assert.Equal(ProtocolConstants.VoiceFrameDurationMs, session.FrameDurationMs);
    }

    [Fact]
    public async Task Two_phones_that_both_offer_it_speak_in_forty_millisecond_frames()
    {
        var (callee, calleeSent) = Phone(Callee, Caller);
        var rang = await Offered(callee, Guid.NewGuid(), 40);
        Assert.Equal(40, rang.FrameDurationMs);

        Assert.True(await callee.AnswerAsync(rang.Id, "opus", 16_000));
        var answer = Sent(calleeSent, SignalingKind.Answer);
        Assert.Equal(40, answer.FrameDurationMs);

        var (caller, _) = Phone(Caller, Callee);
        var placed = await caller.PlaceAsync(Callee, ["opus"]);
        answer.CallId = placed.Id;
        answer.FromUhid = Callee;
        answer.ToUhid = Caller;
        await caller.HandleAsync(Signal(answer));

        Assert.Equal(CallState.Connected, placed.State);
        Assert.Equal(40, placed.FrameDurationMs);
    }

    /// <summary>An offer from a phone that predates the frame in it: the call is on twenty, and the answer says so.</summary>
    [Fact]
    public async Task A_phone_whose_offer_says_nothing_is_answered_in_twenty_millisecond_frames()
    {
        var (callee, sent) = Phone(Callee, Caller);

        var rang = await Offered(callee, Guid.NewGuid(), frameMs: 0);
        await callee.AnswerAsync(rang.Id, "opus", 16_000);

        Assert.Equal(20, rang.FrameDurationMs);
        Assert.Equal(20, Sent(sent, SignalingKind.Answer).FrameDurationMs);
    }

    /// <summary>An answer from a phone that predates the frame in it: the caller stays on twenty, the frame it decodes.</summary>
    [Fact]
    public async Task An_answer_that_says_nothing_keeps_the_caller_on_twenty_millisecond_frames()
    {
        var (caller, _) = Phone(Caller, Callee);
        var placed = await caller.PlaceAsync(Callee, ["opus"]);

        await caller.HandleAsync(Signal(new VoiceSignalingMessage
        {
            Kind = SignalingKind.Answer, CallId = placed.Id, FromUhid = Callee, ToUhid = Caller,
            SelectedCodec = "opus", SampleRateHz = 16_000,
        }));

        Assert.Equal(CallState.Connected, placed.State);
        Assert.Equal(20, placed.FrameDurationMs);
    }

    /// <summary>A longer frame offered is met at the longest this phone offers; one it does not play falls back to twenty.</summary>
    [Theory]
    [InlineData(60, 40)]
    [InlineData(40, 40)]
    [InlineData(20, 20)]
    [InlineData(10, 20)]
    [InlineData(37, 20)]
    public async Task The_frame_answered_is_the_shorter_of_the_two_offers(int offered, int agreed)
    {
        var (callee, _) = Phone(Callee, Caller);

        var rang = await Offered(callee, Guid.NewGuid(), offered);

        Assert.Equal(agreed, rang.FrameDurationMs);
    }

    /// <summary>
    /// Every message that does not carry a frame is the bytes it always was, so the other language ports and every phone
    /// before this read them as they did.
    /// </summary>
    [Fact]
    public void Only_a_message_that_carries_a_frame_says_one()
    {
        var hangup = JsonSerializer.Serialize(new VoiceSignalingMessage { Kind = SignalingKind.Hangup, CallId = Guid.Empty }, Json);
        var offer = JsonSerializer.Serialize(new VoiceSignalingMessage { Kind = SignalingKind.Offer, FrameDurationMs = 40 }, Json);

        Assert.DoesNotContain("frame_duration_ms", hangup);
        Assert.Contains("\"frame_duration_ms\":40", offer);
    }
}
