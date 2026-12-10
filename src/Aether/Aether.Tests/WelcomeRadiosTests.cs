// SPDX-License-Identifier: MIT

extern alias service;

using Aether.Shared.Pages;
using Aether.Shared.Services;
using Aether.Tests.Fakes;
using AetherNetNodeService.Client;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using service::AetherNet.Identity;
using service::AetherNetNodeService;
using service::AetherNetNodeService.Host.Tests.Fakes;
using Xunit;
using AetherStore = service::AetherNetNodeService.Host.Data.AetherStore;
using PermissionPage = global::AetherNetNodeService.PermissionPage;   // the page's own: Allow takes it there
using RadioStatus = service::AetherNetNodeService.RadioStatus;   // what AetherNetService reports, not the mesh's own

namespace Aether.Tests;

/// <summary>
/// The welcome's radios, on a phone where they are AetherNetService's.
///
/// <para>
/// A radio held back by a permission offers Allow, and a radio switched off at the phone offers Switch on. Either one has
/// AetherNetService put up the phone's own prompt over the welcome — its "Allow?", its switch — and nothing more: the
/// phone keeps a permission per app and asks only for the app whose screen asks, so the prompt is the service's. Asked of
/// AetherNetService through the menu, both buttons did nothing at all (Aether 1.4 and 1.5; seen on a P30, 2026-10-23);
/// then Allow opened the service's App info and left the person to find the switch there (1.6 as first built).
/// </para>
///
/// <para>
/// An AetherNetService from before it could ask (1.5 and older) still gets a way there: its page in the phone's settings
/// for a permission, the phone's own page for a switch. And where no switch on this phone would help — the internet
/// waiting on somebody in the Circle to relay — nothing is offered, and the radio says it is waiting.
/// </para>
/// </summary>
[Collection(ServiceInProcessCollection.Name)]
public sealed class WelcomeRadiosTests : IDisposable
{
    private const string Me = "KXJB7-MN2P4";

    private readonly Bunit.TestContext _ctx = new();
    private readonly AetherStore _store = AetherStore.InMemory();
    private readonly FakeNode _node = new();
    private readonly FakeServiceSettings _settings = new();
    private readonly FakePhoneSettings _phone = new();

    public WelcomeRadiosTests()
    {
        // What Welcome.razor @injects, made on AetherNetService's side and reached through the menu. The radios are the
        // service's own NodeRadioSetup, made as AetherNetService makes it: with no settings page of its own to open.
        var service = new ServiceCollection();
        service.AddSingleton(_store);
        service.AddSingleton<service::AetherNet.Mesh.IIdentityService>(new FakeIdentity(Me));
        service.AddSingleton<IAetherNodeClient>(_node);
        service.AddSingleton<service::AetherNet.Mesh.IRadioSetup>(new service::AetherNetNodeService.Client.NodeRadioSetup(_node));
        _ctx.Services.AddServiceInProcess(service);
    }

    public void Dispose()
    {
        _ctx.Dispose();
        _store.Dispose();
    }

    /// <summary>The two radios a P30 had waiting on its first run, as AetherNetService reports them.</summary>
    private static NodeLinkStatus Waiting() => new(false, null, [Held("Wi-Fi Direct"), Held("BLE")]);

    private static RadioStatus Held(string name) =>
        new(name, false, false, 0) { Reason = "needs permission to find phones nearby", Fixable = true, NeedsPermission = true };

    /// <summary>The same radios once the permission is allowed.</summary>
    private static NodeLinkStatus Allowed() =>
        new(true, "BLE", [new RadioStatus("Wi-Fi Direct", true, false, 0), new RadioStatus("BLE", true, true, 1_000_000)]);

    /// <summary>A radio held back by a switch at the phone, in AetherNetService's words.</summary>
    private static RadioStatus Off(string name, string why) => new(name, false, false, 0) { Reason = why, Fixable = true };

    /// <summary>The radio's button, once nothing the last press started is still running.</summary>
    private static void Settled(IRenderedComponent<Welcome> cut, string radio) =>
        cut.WaitForAssertion(() => Assert.False(Card(cut, radio).QuerySelector("button.r-btn")?.HasAttribute("disabled") ?? false));

    /// <summary>The welcome, walked to its radios: past the hello, the AetherTag and the AetherNet switch.</summary>
    private IRenderedComponent<Welcome> AtTheRadios()
    {
        _ctx.StartStore();
        var cut = _ctx.RenderComponent<Welcome>();
        foreach (var next in new[] { "Your name on Aether", "Switch on AetherNet?", "Switch on your radios" })
        {
            cut.Find(".wiz-foot button.primary").Click();
            cut.WaitForAssertion(() => Assert.Equal(next, cut.Find(".pane h1").TextContent));
        }
        return cut;
    }

    /// <summary>One radio's card, found by its name.</summary>
    private static AngleSharp.Dom.IElement Card(IRenderedComponent<Welcome> cut, string name) =>
        cut.FindAll(".radio").Single(c => c.QuerySelector(".r-name")?.TextContent == name);

    [Fact]
    public void Allow_has_AetherNetService_put_up_the_phones_prompt_over_the_welcome()
    {
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _node.Link = Waiting();
        var cut = AtTheRadios();

        var allow = Card(cut, "Wi-Fi Direct").QuerySelector("button.r-btn")!;
        Assert.Equal("Allow", allow.TextContent);
        allow.Click();

        Assert.Equal(["Wi-Fi Direct"], _settings.Asked);
        Assert.Empty(_settings.Pages);   // nothing opened in the phone's settings
        Assert.Equal("Switch on your radios", cut.Find(".pane h1").TextContent);
    }

    [Fact]
    public void With_an_AetherNetService_that_cannot_ask_Allow_opens_its_page_in_the_phone_settings()
    {
        _settings.Asks = false;
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _node.Link = Waiting();
        var cut = AtTheRadios();

        Card(cut, "Wi-Fi Direct").QuerySelector("button.r-btn")!.Click();

        Assert.Equal([PermissionPage.AppInfo], _settings.Pages);
    }

    /// <summary>
    /// The phone tells no app when a permission is allowed on its own page; AetherNetService looks again every few
    /// seconds and says so. Back on the welcome, the radios show it with nothing pressed.
    /// </summary>
    [Fact]
    public void Radios_allowed_on_the_phone_show_as_soon_as_AetherNetService_says_so()
    {
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _node.Link = Waiting();
        var cut = AtTheRadios();
        Card(cut, "BLE").QuerySelector("button.r-btn")!.Click();

        _node.Push(Allowed());

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("ready", Card(cut, "Wi-Fi Direct").QuerySelector(".r-pill")!.TextContent);
            Assert.Equal("ready", Card(cut, "BLE").QuerySelector(".r-pill")!.TextContent);
            Assert.Empty(cut.FindAll("button.r-btn"));
        });
    }

    /// <summary>A phone that will not open the page: the person is told where it is, not left with nothing.</summary>
    [Fact]
    public void When_the_phone_will_not_open_the_page_the_person_is_told_where_it_is()
    {
        _settings.Asks = false;
        _settings.Opens = false;
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _node.Link = Waiting();
        var cut = AtTheRadios();

        Card(cut, "Wi-Fi Direct").QuerySelector("button.r-btn")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("find AetherNetService under Settings, then Apps", cut.Markup));
    }

    /// <summary>Four radios each waiting on a switch at the phone, in AetherNetService's words.</summary>
    private static NodeLinkStatus SwitchedOff() => new(false, null,
    [
        Off("BLE", "Bluetooth is switched off"),
        Off("Wi-Fi Direct", "Android needs Location switched on to find phones over Wi-Fi"),
        Off("NFC", "NFC is switched off"),
        Off("Internet", "no internet on this phone"),
    ]);

    /// <summary>Taps Switch on for each of <see cref="SwitchedOff"/>'s radios, one after the other.</summary>
    private static void SwitchOnEach(IRenderedComponent<Welcome> cut)
    {
        foreach (var radio in new[] { "BLE", "Wi-Fi Direct", "NFC", "Internet" })
        {
            var button = Card(cut, radio).QuerySelector("button.r-btn")!;
            Assert.Equal("Switch on", button.TextContent);
            button.Click();
            Settled(cut, radio);
        }
    }

    [Fact]
    public void Switch_on_has_AetherNetService_put_up_the_phones_switch_over_the_welcome()
    {
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _ctx.Services.AddSingleton<IPhoneSettings>(_phone);
        _node.Link = SwitchedOff();
        var cut = AtTheRadios();

        SwitchOnEach(cut);

        Assert.Equal(["BLE", "Wi-Fi Direct", "NFC", "Internet"], _settings.Asked);
        Assert.Empty(_phone.Opened);     // no page of the phone's settings
        Assert.Empty(_settings.Pages);   // nor AetherNetService's
    }

    [Fact]
    public void With_an_AetherNetService_that_cannot_ask_Switch_on_opens_the_phone_page_for_the_switch()
    {
        _settings.Asks = false;
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _ctx.Services.AddSingleton<IPhoneSettings>(_phone);
        _node.Link = SwitchedOff();
        var cut = AtTheRadios();

        SwitchOnEach(cut);

        Assert.Equal([PhoneSetting.Bluetooth, PhoneSetting.Location, PhoneSetting.Nfc, PhoneSetting.Internet], _phone.Opened);
        Assert.Empty(_settings.Pages);   // none of them is AetherNetService's page
    }

    [Fact]
    public void The_internet_waiting_on_a_relay_offers_nothing_to_switch_on()
    {
        _ctx.Services.AddSingleton<IPhoneSettings>(_phone);
        _node.Link = new(false, null, [Off("Internet", "nobody in your Circle is offering to relay yet")]);
        var cut = AtTheRadios();

        var internet = Card(cut, "Internet");
        Assert.Null(internet.QuerySelector("button.r-btn"));
        Assert.Equal("waiting", internet.QuerySelector(".r-pill")!.TextContent);
    }

    /// <summary>
    /// AetherNetService hears nothing when Bluetooth is switched on at the phone, so coming back to the app is what has
    /// the radios asked again.
    /// </summary>
    [Fact]
    public void Back_in_the_app_the_radios_are_asked_again()
    {
        _ctx.Services.AddSingleton<IPhoneSettings>(_phone);
        _node.Link = new(false, null, [Off("BLE", "Bluetooth is switched off")]);
        var cut = AtTheRadios();
        Card(cut, "BLE").QuerySelector("button.r-btn")!.Click();
        Settled(cut, "BLE");

        _node.Link = new(true, "BLE", [new RadioStatus("BLE", true, true, 1_000_000)]);   // switched on; nothing pushed
        Assert.Equal("switched off", Card(cut, "BLE").QuerySelector(".r-pill")!.TextContent);

        _phone.ComeBack();

        cut.WaitForAssertion(() => Assert.Equal("ready", Card(cut, "BLE").QuerySelector(".r-pill")!.TextContent));
    }

    [Fact]
    public void When_the_phone_will_not_open_a_switch_the_person_is_told_where_it_is()
    {
        _phone.Opens = false;
        _ctx.Services.AddSingleton<IPhoneSettings>(_phone);
        _node.Link = new(false, null, [Off("NFC", "NFC is switched off")]);
        var cut = AtTheRadios();

        Card(cut, "NFC").QuerySelector("button.r-btn")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("switch it on from the phone", cut.Markup));
    }

    /// <summary>The phone's own switches, recording which page was asked for.</summary>
    private sealed class FakePhoneSettings : IPhoneSettings
    {
        /// <summary>Which pages were asked for, in order.</summary>
        public List<PhoneSetting> Opened { get; } = [];

        public bool Opens { get; set; } = true;

        public event Action? Back;

        public bool Open(PhoneSetting setting)
        {
            Opened.Add(setting);
            return Opens;
        }

        /// <summary>The person returns to the app.</summary>
        public void ComeBack() => Back?.Invoke();
    }

    /// <summary>
    /// AetherNetService's settings: the phone's prompts it puts up, by radio, and its page, counting how often it was
    /// opened.
    /// </summary>
    private sealed class FakeServiceSettings : IAetherNetServiceSettings
    {
        public int Opened { get; private set; }

        public bool Opens { get; set; } = true;

        /// <summary>Whether this AetherNetService can put up the phone's prompt; one from 1.5 or older cannot.</summary>
        public bool Asks { get; set; } = true;

        /// <summary>The radios a prompt was put up for, in order.</summary>
        public List<string> Asked { get; } = [];

        public string PermissionName => "Location";

        public bool Ask(string radio)
        {
            Asked.Add(radio);
            return Asks;
        }

        /// <summary>Which pages were asked for, in order.</summary>
        public List<PermissionPage> Pages { get; } = [];

        public bool Open()
        {
            Opened++;
            return Opens;
        }

        public bool Open(PermissionPage page)
        {
            Pages.Add(page);
            return Open();
        }
    }

    /// <summary>
    /// What the ledger asks of setup (AppInfo/AetherNet/02_REMAINING_WORK.md §0a, step 1): it "sets up AetherNet across
    /// all radios, can't be skipped". With every radio still waiting on the phone's permission, the person cannot move
    /// past them.
    /// </summary>
    [Fact]
    public void Setup_cannot_move_past_the_radios_while_every_one_is_waiting()
    {
        _ctx.Services.AddSingleton<IAetherNetServiceSettings>(_settings);
        _node.Link = Waiting();
        var cut = AtTheRadios();

        Assert.True(cut.Find(".wiz-foot button.primary").HasAttribute("disabled"),
            "Continue is on while every radio is still waiting for the phone's permission");
    }

    /// <summary>The node as AetherNetService holds it: a link state, and a way to push a new one.</summary>
    private sealed class FakeNode : IAetherNodeClient
    {
        private readonly List<IAetherNodeEvents> _listeners = [];

        public NodeLinkStatus Link { get; set; } = NodeLinkStatus.Offline;

        public void Push(NodeLinkStatus status)
        {
            Link = status;
            foreach (var listener in _listeners.ToArray()) listener.OnLinkChanged(status);
        }

        public Task<NodeLinkStatus> GetLinkAsync(CancellationToken cancellationToken = default) => Task.FromResult(Link);

        public Task SetNearbyAsync(bool on, CancellationToken cancellationToken = default)
        {
            Link = Link with { NearbyOn = on };
            return Task.CompletedTask;
        }

        public Task SetRadioAsync(string radio, bool on, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public IDisposable Subscribe(IAetherNodeEvents listener)
        {
            _listeners.Add(listener);
            return new Unsubscribe(() => _listeners.Remove(listener));
        }

        public Task<AetherNetTag> GetTagAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<byte[]> GetPublicKeyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<byte[]> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<OutboundResult> SendAsync(AetherNetTag to, ReadOnlyMemory<byte> payload, Guid messageId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<InboundMessage>> GetInboxAsync(int limit = 50, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private sealed class Unsubscribe(Action undo) : IDisposable
        {
            public void Dispose() => undo();
        }
    }
}
