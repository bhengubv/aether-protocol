// SPDX-License-Identifier: MIT
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AetherNetService.Tests;

/// <summary>
/// The node every app on the phone is bound to (txtMe!, Aether, Circle AI), sending to another phone's node.
/// </summary>
/// <remarks>
/// The first test is the control: in range, a message arrives. The rest are the ledger's store-and-forward
/// (01_CURRENT_STATE §11: "falls back to DTN custody when no internet route exists"; 02_REMAINING_WORK §0a: a
/// serverless messenger that works with no towers): someone out of range gets the message when they are back, a phone
/// that meets both carries it, and a message the node has taken is not lost when the service restarts.
/// </remarks>
public class WhatTheNodeCarriesTests
{
    [Fact]
    public async Task A_message_reaches_the_other_phone_in_range()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);
        Phone.Meet(a, b);

        var sent = await a.Node.SendAsync(b.Address, Text("hello"), Guid.NewGuid());

        Assert.True(await Wait.UntilAsync(() => inbox.Has("hello")),
            $"b's node never heard it (a's node said \"{sent.Detail}\")");
    }

    [Fact]
    public async Task A_message_for_someone_out_of_range_reaches_them_when_they_are_back()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);
        await MeetAndTalkAsync(a, b, inbox);
        Phone.Part(a, b);

        var sent = await a.Node.SendAsync(b.Address, Text("while you were away"), Guid.NewGuid());
        Phone.Meet(a, b);

        Assert.True(await Wait.UntilAsync(() => inbox.Has("while you were away")),
            $"b was back in range and never got it (a's node said \"{sent.Detail}\" while b was away)");
    }

    /// <summary>
    /// What txtMe! does with a message not yet answered: sends it again, every half minute, with the same id.
    /// </summary>
    [Fact]
    public async Task A_message_for_someone_out_of_range_reaches_them_when_the_app_sends_it_again()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);
        await MeetAndTalkAsync(a, b, inbox);
        Phone.Part(a, b);

        var id = Guid.NewGuid();
        var first = await a.Node.SendAsync(b.Address, Text("sent again"), id);
        Phone.Meet(a, b);
        var again = await a.Node.SendAsync(b.Address, Text("sent again"), id);

        Assert.True(await Wait.UntilAsync(() => inbox.Has("sent again")),
            $"b was back in range, the app sent it again, and b never got it " +
            $"(a's node said \"{first.Detail}\" while b was away and \"{again.Detail}\" once b was back)");
    }

    /// <summary>The control for the restart below: a message for someone never met is held, and goes when they meet.</summary>
    [Fact]
    public async Task A_message_for_someone_never_met_reaches_them_when_they_meet()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);

        var sent = await a.Node.SendAsync(b.Address, Text("before we met"), Guid.NewGuid());
        Phone.Meet(a, b);

        Assert.True(await Wait.UntilAsync(() => inbox.Has("before we met")),
            $"b met a and never got it (a's node said \"{sent.Detail}\")");
    }

    [Fact]
    public async Task A_phone_that_meets_both_carries_a_message_between_them()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        await using var c = Phone.Start(root.For("c"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);
        await MeetAndTalkAsync(a, b, inbox);
        Phone.Part(a, b);

        // a meets only c, and sends to b; c then walks over to b.
        Phone.Meet(a, c);
        var sent = await a.Node.SendAsync(b.Address, Text("carried by c"), Guid.NewGuid());
        await Task.Delay(TimeSpan.FromSeconds(2));
        var keptByA = await Kept(a);
        var heldByC = await Kept(c);
        Phone.Part(a, c);
        Phone.Meet(c, b);

        Assert.True(await Wait.UntilAsync(() => inbox.Has("carried by c")),
            $"b met the phone that had met a, and never got a's message (a's node said \"{sent.Detail}\"; " +
            $"when a and c parted, a kept {keptByA} and c held {heldByC}). c's log: " +
            string.Join(" | ", c.Said.Where(l => l.Contains("DTN") || l.Contains("ropped") || l.Contains("handler")).TakeLast(8)) +
            " a's log: " + string.Join(" | ", a.Said.Where(l => l.Contains("DTN") || l.Contains("bundle") || l.Contains("radio") || l.Contains("kept back") || l.Contains("Holding") || l.Contains("routing key")).TakeLast(10)));
    }

    [Fact]
    public async Task A_message_the_node_took_is_not_lost_when_the_service_restarts()
    {
        using var root = new TempRoot();
        var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var inbox = new Inbox();
        using var listening = b.Node.Subscribe(inbox);

        // Held, as in the control above: the two have not met.
        var sent = await a.Node.SendAsync(b.Address, Text("kept through a restart"), Guid.NewGuid());

        // The service restarts — an update, the phone restarting, Android stopping it — before b is back.
        await a.DisposeAsync();
        await using var again = Phone.Start(root.For("a"));
        Phone.Meet(again, b);

        Assert.True(await Wait.UntilAsync(() => inbox.Has("kept through a restart")),
            $"lost: a's node said \"{sent.Detail}\" before the restart, and b never got it after");
    }

    /// <summary>In range, a first message, so the two have a session, as two people who have talked do.</summary>
    private static async Task MeetAndTalkAsync(Phone a, Phone b, Inbox bHears)
    {
        Phone.Meet(a, b);
        await a.Node.SendAsync(b.Address, Text("first"), Guid.NewGuid());
        Assert.True(await Wait.UntilAsync(() => bHears.Has("first")), "the first message, in range, never arrived");
    }

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    // What a phone's node keeps to carry, for a failure to say where a carried message stopped.
    private static async Task<string> Kept(Phone phone)
    {
        var kept = await phone.NodeServices.GetRequiredService<AetherNet.Dtn.IDtnService>().GetActiveBundlesAsync();
        return kept.Count == 0
            ? "nothing"
            : string.Join(", ", kept.Select(b => $"one for {(b.RecipientUhid == phone.Tag ? "itself" : "another")} copied {b.CopyCount}x"));
    }
}
