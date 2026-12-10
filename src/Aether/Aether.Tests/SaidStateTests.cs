// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.Json;
using Aether.Shared.Cache;
using Aether.Shared.Data;
using Aether.Shared.Services;
using Aether.Shared.State;
using Aether.Shared.State.Calls;
using Aether.Shared.State.Said;
using AetherNetNodeService.Ipc;
using Bunit;
using Fluxor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aether.Tests;

/// <summary>
/// What a class holds lives in the app's store, filled from AetherNetService's pushes and answers, and the screens
/// redraw from it: no copy kept anywhere a screen can read without hearing it change.
/// </summary>
public sealed class SaidStateTests : IDisposable
{
    private readonly Bunit.TestContext _ctx = new();
    private readonly Line _line = new();

    public SaidStateTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<IServiceCall>(_line);
        _ctx.Services.AddSingleton<ServiceMenu>();
        _ctx.Services.AddSingleton<ContactService>();
        _ctx.Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        _ctx.Services.AddFluxor(options => options.ScanAssemblies(typeof(ServiceMenu).Assembly));
        _ctx.Services.GetRequiredService<IStore>().InitializeAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _ctx.Dispose();

    private ContactState Contacts => _ctx.Services.GetRequiredService<IState<ContactState>>().Value;

    private static byte[] Contact(string invite) => Encoding.UTF8.GetBytes($$"""{"myInvite":"{{invite}}"}""");

    [Fact]
    public void A_push_is_the_class_state_once_the_listener_is_drawn()
    {
        _line.Answers[NodeOp.GetContact] = Contact("first");
        _ctx.RenderComponent<ServicePushes>();
        Assert.True(Contacts.Known, "asked for as soon as the service is reached");
        Assert.Equal("first", Contacts.MyInvite);

        _line.Push(NodeOp.EventContact, Contact("second"));

        Assert.Equal("second", Contacts.MyInvite);
    }

    /// <summary>
    /// A page that builds its rows when it hears a class read the word before the push: the class heard the push
    /// first, and the state took it after. The class now hears it once the state has it.
    /// </summary>
    [Fact]
    public void A_class_hears_its_push_only_after_its_state_has_it()
    {
        _line.Answers[NodeOp.GetContact] = Contact("first");
        _ctx.RenderComponent<ServicePushes>();
        var contacts = _ctx.Services.GetRequiredService<ContactService>();
        string? readWhenHeard = null;
        contacts.Changed += () => readWhenHeard = Contacts.MyInvite;

        _line.Push(NodeOp.EventContact, Contact("second"));

        Assert.Equal("second", readWhenHeard);
    }

    /// <summary>The same push again changes nothing, so nothing redraws; the class still hears it.</summary>
    [Fact]
    public void The_same_push_again_does_not_change_the_state_but_is_still_heard()
    {
        _line.Answers[NodeOp.GetContact] = Contact("first");
        _ctx.RenderComponent<ServicePushes>();
        var state = _ctx.Services.GetRequiredService<IState<ContactState>>();
        var changes = 0;
        state.StateChanged += (_, _) => changes++;
        var heard = 0;
        _ctx.Services.GetRequiredService<ContactService>().Changed += () => heard++;

        _line.Push(NodeOp.EventContact, Contact("second"));
        _line.Push(NodeOp.EventContact, Contact("second"));

        Assert.Equal(1, changes);
        Assert.Equal(2, heard);
    }

    /// <summary>After a page asks a class to do something, its state is asked for again, off the screen's thread.</summary>
    [Fact]
    public void Asking_again_reads_the_class_state_from_the_service()
    {
        _line.Answers[NodeOp.GetContact] = Contact("first");
        _ctx.RenderComponent<ServicePushes>();

        _line.Answers[NodeOp.GetContact] = Contact("after the request");
        _ctx.Services.GetRequiredService<ServiceMenu>().AskAgain(NodeOp.EventContact);

        Assert.Equal("after the request", Contacts.MyInvite);
    }

    /// <summary>Reached again after it went away: what it said before is forgotten and asked for afresh.</summary>
    [Fact]
    public void Reaching_the_service_again_asks_for_every_class_afresh()
    {
        _line.Answers[NodeOp.GetContact] = Contact("before");
        _ctx.RenderComponent<ServicePushes>();

        _line.Answers[NodeOp.GetContact] = Contact("after");
        _line.Reach();

        Assert.Equal("after", Contacts.MyInvite);
    }

    // ── the calls list ───────────────────────────────────────────────────────

    private static CallRecord Call(bool outgoing, long connectedMs, string reason, string endedBy, string why, bool missed = false, bool declined = false)
        => new("c" + Guid.NewGuid().ToString("N")[..6], "JRQZ1-J0XF0", outgoing, 1_000, connectedMs, 2_000, reason, endedBy, why)
        {
            Missed = missed,
            Declined = declined,
            Connected = connectedMs > 0,
            StartedAt = DateTimeOffset.Now,
        };

    /// <summary>
    /// Each phone's words, without saying a thing twice: a call turned down is "Declined", not "Missed · you declined";
    /// one nobody picked up is "Missed" or "No answer"; how a connected call ended is said after it.
    /// </summary>
    [Fact]
    public void The_calls_list_says_how_each_call_went_once()
    {
        var page = _ctx.RenderComponent<Aether.Shared.Pages.Calls>();
        _ctx.Services.GetRequiredService<IDispatcher>().Dispatch(new CallHistoryToldAction(
        [
            Call(outgoing: false, connectedMs: 0, "Declined", "me", "you declined", declined: true),
            Call(outgoing: true, connectedMs: 0, "Declined", "them", "they declined", declined: true),
            Call(outgoing: false, connectedMs: 0, "Timeout", "nobody", "you didn't answer", missed: true),
            Call(outgoing: true, connectedMs: 0, "Timeout", "nobody", "they didn't answer"),
            Call(outgoing: true, connectedMs: 1_500, "Normal", "me", "you hung up"),
            Call(outgoing: false, connectedMs: 0, "Busy", "them", "they were on another call", missed: true),
        ], Missed: 2));

        page.WaitForAssertion(() =>
        {
            var said = page.FindAll(".cwhen").Select(e => e.TextContent.Trim()).ToArray();
            Assert.Equal(6, said.Length);
            Assert.StartsWith("Declined · ", said[0]);
            Assert.DoesNotContain("you declined", said[0]);
            Assert.StartsWith("Declined · ", said[1]);
            Assert.DoesNotContain("they declined", said[1]);
            Assert.StartsWith("Missed · ", said[2]);
            Assert.DoesNotContain("answer", said[2]);
            Assert.StartsWith("No answer · ", said[3]);
            Assert.DoesNotContain("didn't", said[3]);
            Assert.StartsWith("Outgoing · ", said[4]);
            Assert.EndsWith(" · you hung up", said[4]);
            Assert.EndsWith(" · they were on another call", said[5]);
        });
    }

    /// <summary>A call that ends while the list is open is in it: the list was read once, when it opened.</summary>
    [Fact]
    public void The_calls_list_shows_a_call_that_ended_while_it_was_open()
    {
        var page = _ctx.RenderComponent<Aether.Shared.Pages.Calls>();
        var dispatch = _ctx.Services.GetRequiredService<IDispatcher>();
        dispatch.Dispatch(new CallHistoryToldAction([], Missed: 0));
        page.WaitForAssertion(() => Assert.Contains("No calls yet", page.Markup));

        dispatch.Dispatch(new CallHistoryToldAction([Call(outgoing: false, connectedMs: 0, "Declined", "me", "you declined", declined: true)], Missed: 0));

        page.WaitForAssertion(() => Assert.Single(page.FindAll(".crow")));
    }

    // ── the chats list ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("2026-12-10T17:30:00+02:00", "17:30")]
    [InlineData("2026-12-09T21:57:00+02:00", "Yesterday")]
    [InlineData("2026-12-06T09:00:00+02:00", "Sun")]
    [InlineData("2026-11-20T09:00:00+02:00", "20/11")]
    public void The_chats_list_says_when_by_the_calendar(string sent, string shown)
    {
        var now = DateTimeOffset.Parse("2026-12-10T17:56:00+02:00", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(shown, Aether.Shared.Pages.Home.Stamp(DateTimeOffset.Parse(sent, System.Globalization.CultureInfo.InvariantCulture), now));
    }

    // ── what the picture did ─────────────────────────────────────────────────

    [Fact]
    public void The_video_stats_say_the_size_the_bitrate_and_what_was_drawn()
    {
        using var doc = JsonDocument.Parse("""
            {"encoded":150,"sentToNet":148,"encodeSkipped":1,"interopBusy":1,"played":140,"drawn":139,"awaitingKey":0,"decodeErrors":0,
             "session":{"size":"720x1280","bitrate":1200000},"peers":[{"who":"JRQZ1-J0XF0"}]}
            """);

        var line = WebVideoIo.DescribeStats(doc.RootElement);

        Assert.Equal("sending 720x1280 at 1200 kbps: 150 frames made, 148 sent, 2 skipped; showing 1: 140 frames in, 139 drawn, 0 waiting for a keyframe, 0 decode errors", line);
    }

    [Fact]
    public void With_no_video_running_the_stats_say_nothing()
    {
        using var doc = JsonDocument.Parse("""{"encoded":0,"played":0,"session":null,"peers":[]}""");

        Assert.Null(WebVideoIo.DescribeStats(doc.RootElement));
    }

    /// <summary>The service's side of the menu, answering each class's read from <see cref="Answers"/>.</summary>
    private sealed class Line : IServiceCall
    {
        public Dictionary<NodeOp, byte[]> Answers { get; } = new();

        public bool IsConnected => true;

        public event Action? Connected;

        public event Action<int, byte[]>? Told;

        public void Push(NodeOp op, byte[] body) => Told?.Invoke((int)op, body);

        public void Reach() => Connected?.Invoke();

        public Task<byte[]> CallAsync(int code, byte[]? args = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Answers.TryGetValue((NodeOp)code, out var said) ? said
                : code == (int)NodeOp.StoreGetCalls ? "[]"u8.ToArray()
                : code == (int)NodeOp.StoreCountMissed ? "0"u8.ToArray()
                : "{}"u8.ToArray());

        public byte[] Call(int code, byte[]? args = null) => CallAsync(code, args).GetAwaiter().GetResult();

        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
