// SPDX-License-Identifier: MIT

using System.Text.Json;
using AetherNet.Core.Tests.Fakes;
using AetherNet.Models;
using AetherNet.Protocol;
using AetherNet.Routing;
using AetherNet.Voice;
using AetherNet.Voice.Models;
using Xunit;

namespace AetherNet.Core.Tests;

/// <summary>
/// A video call says so in its offer, so the phone it rings knows before anyone answers: it says so on its ringing screen,
/// and turns its own camera on as it answers.
/// </summary>
/// <remarks>
/// AngelDust, 2026-12-12: it answered a video call from PixieDust and sent no picture for the whole call. The offer never
/// said "video", so the answering phone only found out from the caller's picture, after connecting, and nothing on it
/// turned its own camera on. Said only when set, so a voice call's offer is the bytes it always was, and a phone that
/// predates it rings as for a voice call.
/// </remarks>
public sealed class VideoCallOfferTests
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

    // The offers this phone sent, as their bytes.
    private static List<string> OffersSent(FakeMeshSender sender) =>
        sender.Broadcasts.Concat(sender.Unicasts.Select(u => u.Packet))
            .Where(p => p.Type == PacketType.VoiceSignaling)
            .Select(p => System.Text.Encoding.UTF8.GetString(p.Payload))
            .Where(json => JsonSerializer.Deserialize<VoiceSignalingMessage>(json, Json)!.Kind == SignalingKind.Offer)
            .ToList();

    private static async Task<VoiceCallSession> Rang(VoiceCallService callee, VoiceSignalingMessage offer)
    {
        VoiceCallSession? rang = null;
        callee.IncomingCall += (_, s) => rang = s;
        await callee.HandleAsync(Signal(offer));
        return Assert.IsType<VoiceCallSession>(rang);
    }

    [Fact]
    public async Task A_video_call_says_so_in_its_offer()
    {
        var (caller, sent) = Phone(Caller, Callee);

        var session = await caller.PlaceAsync(Callee, ["opus"], withVideo: true);

        Assert.True(session.WithVideo);
        var offers = OffersSent(sent);
        Assert.NotEmpty(offers);
        Assert.All(offers, offer => Assert.Contains("\"with_video\":true", offer));
    }

    [Fact]
    public async Task A_voice_call_offer_is_the_bytes_it_always_was()
    {
        var (caller, sent) = Phone(Caller, Callee);

        var session = await caller.PlaceAsync(Callee, ["opus"]);

        Assert.False(session.WithVideo);
        var offers = OffersSent(sent);
        Assert.NotEmpty(offers);
        Assert.All(offers, offer => Assert.DoesNotContain("with_video", offer));
    }

    [Fact]
    public async Task The_phone_a_video_call_rings_knows_it_is_one_before_anyone_answers()
    {
        var (callee, _) = Phone(Callee, Caller);

        var rang = await Rang(callee, new VoiceSignalingMessage
        {
            Kind = SignalingKind.Offer, CallId = Guid.NewGuid(), FromUhid = Caller, ToUhid = Callee,
            ProposedCodecs = ["opus"], WithVideo = true,
        });

        Assert.Equal(CallState.Incoming, rang.State);
        Assert.True(rang.WithVideo);
    }

    /// <summary>An offer from a phone that predates video in the offer: it rings as a voice call.</summary>
    [Fact]
    public async Task An_offer_that_says_nothing_rings_as_a_voice_call()
    {
        var (callee, _) = Phone(Callee, Caller);

        var rang = await Rang(callee, new VoiceSignalingMessage
        {
            Kind = SignalingKind.Offer, CallId = Guid.NewGuid(), FromUhid = Caller, ToUhid = Callee,
            ProposedCodecs = ["opus"],
        });

        Assert.False(rang.WithVideo);
    }

    /// <summary>Only an offer carries it, and only when the call is a video call.</summary>
    [Fact]
    public void Only_a_video_call_offer_says_video()
    {
        var answer = JsonSerializer.Serialize(new VoiceSignalingMessage { Kind = SignalingKind.Answer, SelectedCodec = "opus" }, Json);
        var voice = JsonSerializer.Serialize(new VoiceSignalingMessage { Kind = SignalingKind.Offer, ProposedCodecs = ["opus"] }, Json);
        var video = JsonSerializer.Serialize(new VoiceSignalingMessage { Kind = SignalingKind.Offer, ProposedCodecs = ["opus"], WithVideo = true }, Json);

        Assert.DoesNotContain("with_video", answer);
        Assert.DoesNotContain("with_video", voice);
        Assert.Contains("\"with_video\":true", video);
    }
}
