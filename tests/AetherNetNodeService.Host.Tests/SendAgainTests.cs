// SPDX-License-Identifier: MIT

using AetherNetNodeService.Host.Data;
using AetherNetNodeService.Host;
using AetherNetNodeService.Host.Tests.Fakes;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// The person's "Send again" on a message that did not go (<see cref="ChatService.SendAgainAsync"/>).
/// </summary>
/// <remarks>
/// The service sends what a person has not had yet when a session with them comes up, or when something arrives from
/// them. A message that went out over a healthy session and was never confirmed waited for that under a red mark that
/// nothing on the screen could move: on 13 December 2026 the Redmi 12's message for PixieDust, sent while its Wi-Fi
/// link was named after AngelDust, sat there after the link was put right.
/// </remarks>
public sealed class SendAgainTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Them = "DY5CF-84G9T";
    private const string Someone = "M4QZ1-T8WXP";

    private sealed class Rig : IDisposable
    {
        public AetherStore Store { get; } = AetherStore.InMemory();
        public FakeSignalProtocol Signal { get; } = new();
        public FakePreKeyExchange PreKeys { get; } = new();
        public FakeRadioMesh Radio { get; } = new(Me);
        public ChatService Chat { get; }

        public Rig() => Chat = ConvergedChat.Build(Store, new FakeIdentity(Me), Signal, PreKeys, Radio);

        public string StateOf(string id) => Store.GetMessages(Them).Single(m => m.Id == id).State;

        public void Dispose() => Store.Dispose();
    }

    private static async Task<bool> Eventually(Func<bool> condition, int withinMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(withinMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(10);
        }
        return condition();
    }

    /// <summary>Went out over a healthy session, never confirmed, called failed: it goes again when the person asks.</summary>
    [Fact]
    public async Task A_message_that_did_not_go_goes_again_when_the_person_asks()
    {
        using var rig = new Rig();
        rig.Signal.OpenSessionWith(Them);
        rig.Radio.PeerLabel = Them;
        rig.Radio.Link();
        await rig.Chat.SendAsync(Them, "into the void");
        var id = rig.Store.GetMessages(Them).Single().Id;
        await rig.Chat.GiveUpIfUnconfirmedAsync(id, Them);
        Assert.Equal(ChatMessage.Failed, rig.StateOf(id));
        var before = rig.Radio.Sent.Count;

        await rig.Chat.SendAgainAsync(Them);

        Assert.True(rig.Radio.Sent.Count > before, "the message that did not go was not sent again");
        Assert.Equal(ChatMessage.Sent, rig.StateOf(id));
    }

    /// <summary>What they confirmed they have does not go to them twice.</summary>
    [Fact]
    public async Task What_they_already_have_is_not_sent_again()
    {
        using var rig = new Rig();
        rig.Signal.OpenSessionWith(Them);
        rig.Radio.PeerLabel = Them;
        rig.Radio.Link();
        rig.Store.SaveMessage(new ChatMessage("id1", Them, "they have this", Mine: true, ChatMessage.Delivered, 1));
        var before = rig.Radio.Sent.Count;

        await rig.Chat.SendAgainAsync(Them);

        Assert.Equal(before, rig.Radio.Sent.Count);
        Assert.Equal(ChatMessage.Delivered, rig.StateOf("id1"));
    }

    /// <summary>One still in the air, its receipt not yet due, is not put on the link a second time.</summary>
    [Fact]
    public async Task A_message_still_on_its_way_is_not_sent_twice()
    {
        using var rig = new Rig();
        rig.Signal.OpenSessionWith(Them);
        rig.Radio.PeerLabel = Them;
        rig.Radio.Link();
        await rig.Chat.SendAsync(Them, "already on its way");
        var afterTheSend = rig.Radio.Sent.Count;

        await rig.Chat.SendAgainAsync(Them);

        Assert.Equal(afterTheSend, rig.Radio.Sent.Count);
    }

    /// <summary>Still waiting for a secure session: asking sends for the session, and the message goes when it is up.</summary>
    [Fact]
    public async Task A_message_waiting_for_a_session_asks_for_one_and_goes_when_it_is_up()
    {
        using var rig = new Rig();
        rig.Radio.PeerLabel = Them;
        rig.Radio.Link();
        rig.Store.SaveMessage(new ChatMessage("id1", Them, "no session yet", Mine: true, ChatMessage.Pending, 1));

        await rig.Chat.SendAgainAsync(Them);

        Assert.Contains(Them, rig.PreKeys.Requested);
        Assert.Equal(ChatMessage.Pending, rig.StateOf("id1"));

        rig.PreKeys.RaiseBundleReceived(Them);

        Assert.True(await Eventually(() => rig.StateOf("id1") == ChatMessage.Sent),
            "the session came up and the message that was waiting for it did not go");
    }

    /// <summary>A group's messages go to each member their own way: its id is not a person to send again to.</summary>
    [Fact]
    public async Task A_group_is_not_sent_again_to_as_if_it_were_a_person()
    {
        using var rig = new Rig();
        rig.Signal.OpenSessionWith(Them);
        rig.Radio.PeerLabel = Them;
        rig.Radio.Link();
        var group = await rig.Chat.CreateGroupAsync("Bench", [Them, Someone]);
        rig.Store.SaveMessage(new ChatMessage("g1", group.Id, "to all of us", Mine: true, ChatMessage.Failed, 1));
        var before = rig.Radio.Sent.Count;

        await rig.Chat.SendAgainAsync(group.Id);

        Assert.Equal(before, rig.Radio.Sent.Count);
        Assert.DoesNotContain(group.Id, rig.PreKeys.Requested);
    }
}
