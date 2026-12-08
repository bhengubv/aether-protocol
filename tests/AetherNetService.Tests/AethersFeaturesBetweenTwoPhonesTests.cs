// SPDX-License-Identifier: MIT
using AetherNet.Browser;
using AetherNetNodeService.Host;
using Xunit;

namespace AetherNetService.Tests;

/// <summary>
/// Aether's features between two phones in range of each other, answered from AetherNetService's services list as they
/// are on a phone since Aether became a thin client of the service (28a1829, 8 October).
/// </summary>
/// <remarks>
/// The first test is the control: a chat message goes through the node, and it arrives. The rest are what the
/// substrate promises (AppInfo/AetherNet/02_REMAINING_WORK.md §0a) and what Aether offers a person: two people who add
/// each other, a card one hosts and the other opens, a photo, and a call that sees the other phone.
/// </remarks>
public class AethersFeaturesBetweenTwoPhonesTests
{
    [Fact]
    public async Task A_chat_message_reaches_the_other_phone()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var heard = b.Service<ChatService>();
        await AddEachOtherAsync(a, b);
        Phone.Meet(a, b);

        await a.Service<ChatService>().SendAsync(b.Tag, "hello from a");

        Assert.True(await Wait.UntilAsync(() => Heard(heard, a, "hello from a")),
            "b's chat never showed the message a sent");
    }

    /// <summary>
    /// Calls, photos and files, cards, adding someone, help, watching together and casting all ask the services' radio
    /// whether another phone is in range (CallService.CannotCallReason: "no phone is connected to this one").
    /// </summary>
    [Fact]
    public async Task Aethers_features_see_that_the_other_phone_is_in_range()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        Phone.Meet(a, b);

        var radio = a.Service<IRadioMesh>();

        Assert.True(await Wait.UntilAsync(() => radio.IsLinked, 5),
            $"the radio Aether's features are given ({radio.GetType().Name}) says no phone is in range, " +
            $"while the phone's own radio is linked: {a.Air.IsLinked}");
    }

    [Fact]
    public async Task Two_people_who_add_each_other_are_contacts_both_ways()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        Phone.Meet(a, b);

        await AddEachOtherAsync(a, b);

        Assert.True(await Wait.UntilAsync(() => Mutual(a, b) && Mutual(b, a), 10),
            $"a has b both ways: {Mutual(a, b)}; b has a both ways: {Mutual(b, a)}");
    }

    [Fact]
    public async Task A_card_on_one_phone_opens_on_the_other()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        Phone.Meet(a, b);
        var mine = a.Service<MeshWebService>();
        var theirs = b.Service<MeshWebService>();
        await mine.EnsureReadyAsync();
        await theirs.EnsureReadyAsync();

        var page = await mine.OpenAsync(theirs.HomeAddress);

        Assert.True(page.Ok, $"a could not open {theirs.HomeAddress}: {page.Error}");
        Assert.Equal(b.Tag, page.AuthorTag);
    }

    [Fact]
    public async Task A_photo_reaches_the_other_phone()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        var heard = b.Service<ChatService>();
        await AddEachOtherAsync(a, b);
        Phone.Meet(a, b);

        // The two have chatted, as people do before one sends the other a picture.
        await a.Service<ChatService>().SendAsync(b.Tag, "a picture is coming");
        Assert.True(await Wait.UntilAsync(() => Heard(heard, a, "a picture is coming")),
            "the chat message before the photo never arrived, so the photo was not tried");

        var photo = new byte[48 * 1024];
        Random.Shared.NextBytes(photo);
        var sent = await a.Service<ChatService>().SendNoteAsync(b.Tag, photo, "image/jpeg", "photo.jpg");

        string? hash = null;
        var shown = await Wait.UntilAsync(() =>
        {
            hash = heard.Conversation(a.Tag).FirstOrDefault(m => !m.Mine && m.AttachmentHash is not null)?.AttachmentHash;
            return hash is not null;
        });
        Assert.True(shown, $"b's chat never showed the photo (a's chat said it was sent: {sent})");

        byte[]? got = null;
        var attachments = b.Service<AttachmentService>();
        await Wait.UntilAsync(() =>
        {
            got = attachments.GetAsync(hash!).GetAwaiter().GetResult();
            return got is not null;
        });
        Assert.Equal(photo, got);
    }

    private static async Task AddEachOtherAsync(Phone a, Phone b)
    {
        await a.Service<ContactService>().AddAsync(b.Tag, "typed");
        await b.Service<ContactService>().AddAsync(a.Tag, "typed");
    }

    private static bool Mutual(Phone on, Phone them) =>
        on.Service<ContactService>().Contacts.Any(c => c.Tag == them.Tag && c.IsMutual);

    private static bool Heard(ChatService chat, Phone from, string text) =>
        chat.Conversation(from.Tag).Any(m => !m.Mine && m.Body == text);
}
