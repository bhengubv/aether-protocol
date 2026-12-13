// SPDX-License-Identifier: MIT

extern alias service;

using Aether.Shared.Pages;
using Aether.Shared.Services;
using Aether.Tests.Fakes;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using service::AetherNetNodeService.Host;
using service::AetherNetNodeService.Host.Tests.Fakes;
using Xunit;
using AetherStore = service::AetherNetNodeService.Host.Data.AetherStore;
using CallService = service::AetherNetNodeService.Host.CallService;
using ChatMessage = service::AetherNetNodeService.Host.Data.ChatMessage;
using ContactService = service::AetherNetNodeService.Host.ContactService;
using GroupCallService = service::AetherNetNodeService.Host.GroupCallService;
using IRadioMesh = service::AetherNet.Mesh.IRadioMesh;

namespace Aether.Tests;

/// <summary>
/// bUnit component tests for the chat screen — the UI layer the service tests don't reach. Chat.razor is
/// rendered over the SAME converged stack the app runs (the reliable MessagingService, wired by
/// <see cref="ConvergedChat"/> over the fake radio + fake Signal), so the day-divider, the per-message
/// timestamps, and the send flow into the converged send path are exercised as rendered markup rather
/// than asserted on the service alone.
/// </summary>
[Collection(ServiceInProcessCollection.Name)]
public sealed class ChatComponentTests : IDisposable
{
    private const string Me = "KXJB7-MN2P4";
    private const string Peer = "DY5CF-84G9T";

    private readonly Bunit.TestContext _ctx = new();
    private readonly AetherStore _store = AetherStore.InMemory();
    private readonly FakeRadioMesh _radio = new(Me);
    private readonly FakeSignalProtocol _signal = new();
    private readonly service::AetherNetNodeService.Host.ChatService _chat;

    public ChatComponentTests()
    {
        // Chat.razor's scroll helpers are best-effort JS the component wraps in try/catch; loose mode
        // lets those calls no-op instead of the test having to stub each one.
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        var me = new FakeIdentity(Me);
        var signal = _signal;
        var chat = _chat = ConvergedChat.Build(_store, me, signal, new FakePreKeyExchange(), _radio);

        // The nine services Chat.razor @injects — the real ones where they construct cheaply from the
        // test fakes, so the component runs against genuine code, not hollow stand-ins. NavigationManager
        // and IJSRuntime are provided by bUnit's TestContext. AetherNetService's ones are made on its side, and the
        // page reaches them through the menu; the recorder and the file picker are the app's own.
        var service = new ServiceCollection();
        service.AddSingleton(chat);
        service.AddSingleton(new ContactService(_store, me, _radio));
        service.AddSingleton(new CallService(me, signal, new NullAudioIo()));
        service.AddSingleton(new GroupCallService(me, signal, new NullAudioIo()));
        service.AddSingleton<IRadioMesh>(_radio);
        _ctx.Services.AddServiceInProcess(service);
        _ctx.Services.AddSingleton<IMediaCapture>(new NullMediaCapture());
        _ctx.Services.AddSingleton<IFilePicker>(new NullFilePicker());
    }

    public void Dispose()
    {
        _ctx.Dispose();
        _store.Dispose();
    }

    private void Seed(string body, bool mine, long sentMs, string state) =>
        _store.SaveMessage(new ChatMessage(Guid.NewGuid().ToString("N"), Peer, body, mine, state, sentMs));

    [Fact]
    public void The_thread_heads_each_day_with_a_divider_and_stamps_every_message()
    {
        var today = DateTimeOffset.Now;
        var yesterday = today.AddDays(-1);
        Seed("was yesterday", mine: true, yesterday.ToUnixTimeMilliseconds(), ChatMessage.Sent);
        Seed("is today", mine: true, today.ToUnixTimeMilliseconds(), ChatMessage.Sent);

        _ctx.StartStore();
        var cut = _ctx.RenderComponent<Chat>(p => p.Add(c => c.Peer, Peer));

        // A divider heads each day, read from this phone's own clock — "Today" and "Yesterday" relative
        // to now, so a bare time is never ambiguous about which day it belongs to.
        var dividers = cut.FindAll(".daysep span").Select(e => e.TextContent).ToArray();
        Assert.Contains("Yesterday", dividers);
        Assert.Contains("Today", dividers);

        // One HH:mm stamp per message.
        var stamps = cut.FindAll(".btime").Select(e => e.TextContent).ToArray();
        Assert.Equal(2, stamps.Length);
        Assert.All(stamps, s => Assert.Matches(@"^\d{2}:\d{2}$", s));

        Assert.Contains(cut.FindAll(".bub").Select(e => e.TextContent.Trim()), t => t == "is today");
    }

    [Fact]
    public void Typing_a_message_and_pressing_send_puts_it_in_the_thread()
    {
        _ctx.StartStore();
        var cut = _ctx.RenderComponent<Chat>(p => p.Add(c => c.Peer, Peer));

        // The send button only appears once something is typed (the composer swaps mic → send). The
        // composer binds on `oninput`, so drive that event, not `onchange`.
        cut.Find(".cv-input").Input("no tower no wifi");
        cut.Find(".cv-send").Click();

        // Send goes through the converged ChatService.SendAsync — stored immediately, shown at once, and
        // pending until a session exists (there is none in this fixture, which is the point: the UI still
        // records and displays it).
        cut.WaitForAssertion(() =>
        {
            Assert.Contains(_store.GetMessages(Peer), m => m.Mine && m.Body == "no tower no wifi");
            Assert.Contains(cut.FindAll(".bub.mine").Select(e => e.TextContent.Trim()), t => t == "no tower no wifi");
        });
    }

    // ── a message that did not go: "Send again" beside it ───────────────────

    /// <summary>
    /// A red mark with nothing to do about it was a dead end (13 December 2026, the Redmi 12): every message of yours
    /// that has not gone — never confirmed, or still waiting for a secure session — says so and offers to go again.
    /// </summary>
    [Fact]
    public void A_message_that_did_not_go_offers_to_go_again_and_one_that_arrived_does_not()
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        Seed("never confirmed", mine: true, now - 3000, ChatMessage.Failed);
        Seed("waiting for a session", mine: true, now - 2000, ChatMessage.Pending);
        Seed("they have this", mine: true, now - 1000, ChatMessage.Delivered);
        Seed("theirs", mine: false, now, ChatMessage.Received);

        _ctx.StartStore();
        var cut = _ctx.RenderComponent<Chat>(p => p.Add(c => c.Peer, Peer));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".again").Count));
        Assert.All(cut.FindAll(".again"), b => Assert.Equal("Send again", b.TextContent.Trim()));
    }

    [Fact]
    public void Pressing_send_again_sends_the_message_that_did_not_go()
    {
        _signal.OpenSessionWith(Peer);
        _radio.PeerLabel = Peer;
        _radio.Link();
        Seed("try me again", mine: true, DateTimeOffset.Now.ToUnixTimeMilliseconds(), ChatMessage.Failed);

        _ctx.StartStore();
        var cut = _ctx.RenderComponent<Chat>(p => p.Add(c => c.Peer, Peer));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".again")));

        cut.Find(".again").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(ChatMessage.Sent, _store.GetMessages(Peer).Single().State);
            Assert.Empty(cut.FindAll(".again"));
        });
    }

    /// <summary>A group's messages go to each member their own way; a group chat offers no "Send again" of this kind.</summary>
    [Fact]
    public async Task A_group_message_that_did_not_go_offers_nothing_here()
    {
        var group = await _chat.CreateGroupAsync("Bench", [Peer]);
        _store.SaveMessage(new ChatMessage("g1", group.Id, "to all of us", true, ChatMessage.Failed, DateTimeOffset.Now.ToUnixTimeMilliseconds()));

        _ctx.StartStore();
        var cut = _ctx.RenderComponent<Chat>(p => p.Add(c => c.Peer, group.Id));

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".bub.mine"), e => e.TextContent.Contains("to all of us")));
        Assert.Empty(cut.FindAll(".again"));
    }
}
