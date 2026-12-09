// SPDX-License-Identifier: MIT
using System.Text;
using AetherNet.Aware;
using AetherNet.Transport;
using AetherNet.Browser;
using AetherNetNodeService.Host;
using AetherNetNodeService.Host.Cast;
using Xunit;

namespace AetherNetService.Tests;

/// <summary>
/// What a node announces to anyone listening, before any session.
/// </summary>
/// <remarks>
/// The privacy design: a node is byte-indistinguishable — none of our names on the wire — because "a network whose
/// members are individually flaggable isn't private" (AppInfo/AetherNet/PRIVACY_HARDENING_DESIGN.md,
/// PRIVACY_THREAT_MODEL.md).
/// </remarks>
public class NothingOnTheAirNamesUsTests
{
    private static readonly string[] OurNames = ["aether", "bhengu"];

    /// <summary>AetherNetService starts the cast receiver itself, and it answers the network it is on.</summary>
    [Fact]
    public void The_cast_receiver_does_not_say_whose_software_it_runs()
    {
        var udn = UpnpRenderer.Udn("ABCDE-FGHJK");
        var location = "http://192.0.2.10:49152/device.xml";
        var said = string.Join("\n",
            UpnpRenderer.DeviceDescription("Living room", udn),
            UpnpRenderer.NotifyAlive(location, "upnp:rootdevice", udn + "::upnp:rootdevice"),
            UpnpRenderer.SearchResponse(location, "upnp:rootdevice", udn + "::upnp:rootdevice"));

        var named = OurNames.Where(name => said.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();

        Assert.True(named.Count == 0, $"the cast receiver's announcements name {string.Join(" and ", named)}:\n{said}");
    }

    public static TheoryData<string, Guid> BluetoothIds => new()
    {
        { "Quiet help's advert, on Android", HelpAdvert.ServiceUuid },
        { "Quiet help's advert, its second half, on Android", HelpAdvert.ServiceUuidRest },
        { "the Bluetooth service, on Windows", BleGattConstants.ServiceUuid },
        { "the Bluetooth send characteristic, on Windows", BleGattConstants.TxCharacteristic },
        { "the Bluetooth receive characteristic, on Windows", BleGattConstants.RxCharacteristic },
        { "the NFC link's Bluetooth service", NfcGattConstants.ServiceUuid },
        { "the NFC link's write characteristic", NfcGattConstants.WriteCharacteristic },
        { "the NFC link's notify characteristic", NfcGattConstants.NotifyCharacteristic },
    };

    [Theory]
    [MemberData(nameof(BluetoothIds))]
    public void A_bluetooth_id_on_the_air_does_not_spell_our_name(string what, Guid id)
    {
        var spelled = Encoding.ASCII.GetString(Convert.FromHexString(id.ToString("N")));

        Assert.False(spelled.Contains("aether", StringComparison.OrdinalIgnoreCase),
            $"{what} is {id}, whose first bytes spell \"{spelled[..6]}\"");
    }
    public static TheoryData<string, string> NamesANodeIsFoundBy => new()
    {
        { "the announcement on a local network", OnTheAirNames.WifiAnnouncement },
        { "the Wi-Fi Aware service", OnTheAirNames.WifiAwareService },
        { "the Wi-Fi Direct service", OnTheAirNames.WifiDirectInstance },
        { "the NFC app", Encoding.Latin1.GetString(Convert.FromHexString(NfcGattConstants.Aid)) },
    };

    [Theory]
    [MemberData(nameof(NamesANodeIsFoundBy))]
    public void A_name_a_node_is_found_by_does_not_spell_our_name(string what, string name) =>
        Assert.False(OurNames.Any(ours => name.Contains(ours, StringComparison.OrdinalIgnoreCase)), $"{what} is \"{name}\"");

    /// <summary>
    /// Everything two phones say to each other while they use Aether: adding each other, a message, a photo and a card.
    /// </summary>
    [Fact]
    public async Task Nothing_two_phones_say_to_each_other_spells_our_name()
    {
        using var root = new TempRoot();
        await using var a = Phone.Start(root.For("a"));
        await using var b = Phone.Start(root.For("b"));
        await a.Service<ContactService>().AddAsync(b.Tag, "typed");
        await b.Service<ContactService>().AddAsync(a.Tag, "typed");
        Phone.Meet(a, b);

        var heard = b.Service<ChatService>();
        await a.Service<ChatService>().SendAsync(b.Tag, "hello");
        Assert.True(await Wait.UntilAsync(() => heard.Conversation(a.Tag).Any(m => !m.Mine && m.Body == "hello")),
            "the message never arrived. a's log: " + Said(a) + " b's log: " + Said(b));

        var photo = new byte[16 * 1024];
        Random.Shared.NextBytes(photo);
        await a.Service<ChatService>().SendNoteAsync(b.Tag, photo, "image/jpeg", "photo.jpg");
        Assert.True(await Wait.UntilAsync(() => heard.Conversation(a.Tag).Any(m => !m.Mine && m.AttachmentHash is not null)),
            "the photo never arrived");

        var mine = a.Service<MeshWebService>();
        var theirs = b.Service<MeshWebService>();
        await mine.EnsureReadyAsync();
        await theirs.EnsureReadyAsync();
        var page = await mine.OpenAsync(theirs.HomeAddress);
        Assert.True(page.Ok, $"the card did not open: {page.Error}");
        await Task.Delay(TimeSpan.FromSeconds(1));

        var named = a.Air.OnTheAir.Concat(b.Air.OnTheAir)
            .Select(frame => Encoding.UTF8.GetString(frame))
            .SelectMany(text => OurNames.Where(name => text.Contains(name, StringComparison.OrdinalIgnoreCase))
                .Select(name => Around(text, name)))
            .Distinct()
            .ToList();
        Assert.True(named.Count == 0,
            $"{named.Count} things on the air spell our name:\n  " + string.Join("\n  ", named.Take(15)));
    }

    // What a phone's node said about sessions, messages and the radio, for a failure to say where a message stopped.
    private static string Said(Phone phone) => string.Join(" | ", phone.Said
        .Where(l => l.Contains("Messaging") || l.Contains("ession") || l.Contains("radio") || l.Contains("Holding")
            || l.Contains("decrypt") || l.Contains("kept") || l.Contains("routing key") || l.Contains("bundle"))
        .TakeLast(12));

    // The bytes around where a name was found, so a failure says what carried it.
    private static string Around(string text, string name)
    {
        var at = text.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        var from = Math.Max(0, at - 8);
        var piece = text.Substring(from, Math.Min(text.Length - from, name.Length + 16));
        return new string(piece.Select(c => char.IsControl(c) || c == '�' ? '.' : c).ToArray());
    }
}
