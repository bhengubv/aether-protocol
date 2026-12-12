// SPDX-License-Identifier: MIT
using AetherNet.Browser;
using AetherNet.Content;
using AetherNet.Content.Sqlite;
using AetherNetNodeService.Host;
using AetherNetNodeService.Host.Data;
using AetherNetNodeService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AetherNetService;

/// <summary>
/// The services that moved here from the Aether app, started by their own list — beside the node's
/// (<see cref="NodeCore"/>), not merged into it.
/// </summary>
/// <remarks>
/// <para>
/// <b>The app's list, as it was.</b> Every registration and every warm-up step below is the one the app's startup
/// made for these classes, with the same arguments, so nothing a peer sees changes. The difference is where the node
/// is: the app reached it across the binder; these classes are handed it in this process.
/// </para>
/// <para>
/// <b>Its own list, because the two lists name the same things.</b> The app's list makes a message sender, Signal
/// sessions, messaging, routing and DTN for itself — and so does the node's. Put into one list, the later one would
/// replace the node's own, and the app's messaging ("send through the node") would leave the node sending through
/// itself. Kept apart, each side keeps what it has.
/// </para>
/// <para>
/// Left out: what was the app's own way of reaching this service — finding it, installing it, its settings screen,
/// the owner check before the recovery phrase. Those stay with the app, which still calls the service.
/// </para>
/// </remarks>
internal static class ServicesCore
{
    /// <summary>The services, once <see cref="Start"/> has made them; null before.</summary>
    public static IServiceProvider? Services { get; private set; }

    /// <summary>Makes the services on top of the started <paramref name="node"/>, then warms them off this thread.</summary>
    public static IServiceProvider Start(IServiceProvider nodeServices, IAetherNodeClient node, string dir)
    {
        var services = new ServiceCollection();
        services.AddSingleton(nodeServices.GetService<ILoggerFactory>()
            ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton(node);

        // The node's own identity: these classes run in the node, where a key derived from it may be used. The client's
        // stand-in an app holds refuses that by design, and with it chat, calls and the Circle did not start.
        services.AddSingleton(nodeServices.GetRequiredService<AetherNet.Identity.INodeIdentity>());

        Add(services, Path.Combine(dir, "services"), nodeServices);

        // Pairing the person's own devices (IDENTITY_AND_DATA_SOVEREIGNTY.md §3): answered from this list, as every request
        // is, but run on the node's own messaging, radios and sealed device list.
        services.AddSingleton(nodeServices.GetRequiredService<AetherNetNodeService.Host.Devices.OwnDevices>());
        services.AddSingleton(sp => new AetherNetNodeService.Host.Devices.DevicePairing(
            nodeServices.GetRequiredService<AetherNet.Identity.INodeIdentity>(),
            nodeServices.GetRequiredService<AetherNet.Messaging.IMessagingService>(),
            nodeServices.GetRequiredService<AetherNet.Mesh.IRadioMesh>(),
            sp.GetRequiredService<AetherNetNodeService.Host.Devices.OwnDevices>(),
            new AetherNetNodeService.Host.Devices.ContactsForPairing(sp.GetRequiredService<ContactService>()),
            // Each end takes its own yes: "Add a device" where a code is read, "Pair this device" where one is shown.
            nodeServices.GetService<OwnerConfirmations>() is { } confirmations
                ? purpose => confirmations.Take(purpose)
                : null,
            ThisDevice(),
            sp.GetService<ILogger<AetherNetNodeService.Host.Devices.DevicePairing>>(),
            // The node's radios, not this list's stand-ins: device to device over Wi-Fi Direct, and the network.
            meetings: nodeServices.GetService<AetherNet.Mesh.IOneOffMeetings>()));

        var built = services.BuildServiceProvider();
        Services = built;
        _ = Task.Run(() =>
        {
            // The menu first, so an app sees the warm-up as it happens rather than being told the service is still
            // starting until it is over.
            NodeAnswers.Use(built);

            Warm(built);
        });
        return built;
    }

    /// <summary>
    /// What this device is called on the person's other devices: the name the person sees for it in the phone's own
    /// settings, or the computer's name. Not the model number: a Redmi 12 calls itself 23053RN02Y.
    /// </summary>
    private static string ThisDevice()
    {
#if ANDROID
        try
        {
            var named = global::Android.Provider.Settings.Global.GetString(
                global::Android.App.Application.Context.ContentResolver, "device_name");
            if (!string.IsNullOrWhiteSpace(named)) return named.Trim();
        }
        catch (Exception)
        {
            // Some phones keep it elsewhere; the model is still a name.
        }

        return global::Android.OS.Build.Model ?? "Phone";
#else
        return Environment.MachineName;
#endif
    }

    private static void Add(IServiceCollection services, string dataDir, IServiceProvider node)
    {
        Directory.CreateDirectory(dataDir);

        services.AddSingleton(_ => new AetherStore(Path.Combine(dataDir, "aether.db")));
        services.AddSingleton<IPeerRoutingKeyStore>(sp => sp.GetRequiredService<AetherStore>());
        services.AddSingleton<IProxyDirectoryStore>(sp => sp.GetRequiredService<AetherStore>());
        services.AddSingleton<IContentStore>(_ => new SqliteContentStore(Path.Combine(dataDir, "content.db")));
#if ANDROID
        services.AddSingleton<ISecretVault>(_ =>
            new AetherNetNodeService.Android.AndroidKeystoreVault(Path.Combine(dataDir, "vault")));
#else
        services.AddSingleton<ISecretVault>(_ => new FileSecretVault(Path.Combine(dataDir, "vault")));
#endif
        services.AddSingleton<IRadioSetup>(sp =>
            sp.GetService<IAetherNodeClient>() is { } client
                ? new AetherNetNodeService.Client.NodeRadioSetup(
                    client, sp.GetService<AetherNetNodeService.Client.IAetherNetServiceSettings>())
                : new NullRadioSetup());
        services.AddSingleton<IIdentityService, IdentityService>();
        services.AddSingleton<PanicWipeService>();
        services.AddSingleton<AetherNet.Identity.IPetnameStore>(sp =>
            new AetherStorePetnameStore(sp.GetRequiredService<AetherStore>()));
        services.AddSingleton(sp =>
            new AetherNet.Identity.PetnameRegistry(sp.GetRequiredService<AetherNet.Identity.IPetnameStore>()));
        services.AddSingleton<ContactService>();
        services.AddSingleton<NodeContactSync>();
        // The node's own radio and its one messaging layer: its Signal sessions, pre-key exchange, sender, routing and
        // inbound pump. Not a second set on a radio that carries nothing, as moved here from the app: that left every
        // feature but chat text off the air, and two sets on the one radio would each build a session with every contact,
        // the second breaking the first.
        services.AddSingleton(node.GetRequiredService<IRadioMesh>());
        services.AddSingleton(node.GetRequiredService<AetherNet.Security.Services.ISignalProtocolService>());
        services.AddSingleton(node.GetRequiredService<AetherNet.PreKeys.IPreKeyExchangeService>());
        services.AddSingleton(node.GetRequiredService<AetherNet.Messaging.IMessageEnvelopeCipher>());
        services.AddSingleton(node.GetRequiredService<AetherNet.Routing.IMeshSender>());
        services.AddSingleton(node.GetRequiredService<AetherNet.Routing.IRoutingService>());
        services.AddSingleton(node.GetRequiredService<AetherNet.Routing.IWireAddressResolver>());
        services.AddSingleton(node.GetRequiredService<AetherNet.Messaging.MeshInboundDispatcher>());
        services.AddSingleton(node.GetService<IRadioInventory>() ?? new NullRadioInventory());
        services.AddSingleton(node.GetRequiredService<AetherNet.Dtn.IDtnService>());
        services.AddSingleton<AetherNet.Messaging.IMessagingService>(sp =>
            new AetherNetNodeService.Client.NodeBackedMessaging(sp.GetRequiredService<IAetherNodeClient>()));
        services.AddSingleton<AetherNet.Handshake.IHandshakeService>(sp =>
        {
            var caps = new HashSet<string>(
                AetherNet.Handshake.HandshakeService.DefaultCapabilities, StringComparer.Ordinal);
            foreach (var radio in sp.GetRequiredService<IRadioInventory>().Survey())
                if (radio.Carries &&
                    AetherNet.Transport.Services.TransportCapability.TagFor(radio.Name) is { } tag)
                    caps.Add(tag);
            return new AetherNet.Handshake.HandshakeService(
                sp.GetRequiredService<AetherNet.Routing.IMeshSender>(),
                sp.GetService<ILogger<AetherNet.Handshake.HandshakeService>>(),
                ourCapabilities: caps);
        });
        services.AddSingleton<ChatService>(sp => new ChatService(
            sp.GetRequiredService<AetherStore>(),
            sp.GetRequiredService<IIdentityService>(),
            sp.GetRequiredService<AetherNet.Security.Services.ISignalProtocolService>(),
            sp.GetRequiredService<AetherNet.PreKeys.IPreKeyExchangeService>(),
            sp.GetRequiredService<AetherNet.Messaging.IMessagingService>(),
            sp.GetRequiredService<AetherNet.Messaging.MeshInboundDispatcher>(),
            sp.GetService<IRadioMesh>() is { } radio ? new RadioWithoutLinkNudge(radio, node.GetService<RoutingKeyShare>()) : null,
            sp.GetService<AttachmentService>(),
            sp.GetService<CircleDirectory>(),
            sp.GetService<ProxyDirectory>(),
            sp.GetService<IAppShareService>(),
            sp.GetService<IRelayHost>(),
            sp.GetService<FastRadioService>(),
            sp.GetService<ILoggerFactory>()));
        services.AddSingleton(sp => new QuietHelpService(
            sp.GetService<IAetherNodeClient>(),
            sp.GetService<ILoggerFactory>()));
        services.AddSingleton(sp => new AwareService(
            sp.GetService<IAetherNodeClient>(),
            sp.GetService<ILoggerFactory>()));
        services.AddSingleton<SosService>(sp => new SosService(
            sp.GetRequiredService<IIdentityService>(),
            sp.GetService<IRadioMesh>(),
            sp.GetService<ILoggerFactory>()));
        services.AddSingleton<WatchService>(sp => new WatchService(
            sp.GetRequiredService<IIdentityService>(),
            sp.GetService<IRadioMesh>(),
            sp.GetService<ILoggerFactory>()));
#if ANDROID
        services.AddSingleton<AetherNetNodeService.Host.Cast.IMulticastHold,
            AetherNetNodeService.Android.AndroidMulticastHold>();
#else
        services.AddSingleton<AetherNetNodeService.Host.Cast.IMulticastHold,
            AetherNetNodeService.Host.Cast.NoMulticastHold>();
#endif
        services.AddSingleton<AetherNetNodeService.Host.Cast.DlnaCastService>(sp =>
            new AetherNetNodeService.Host.Cast.DlnaCastService(
                sp.GetService<AttachmentService>(),
                sp.GetService<AetherNetNodeService.Host.Cast.IMulticastHold>(),
                sp.GetService<ILogger<AetherNetNodeService.Host.Cast.DlnaCastService>>()));
        services.AddSingleton<AetherNetNodeService.Host.Cast.CastService>(sp =>
            new AetherNetNodeService.Host.Cast.CastService(
                sp.GetRequiredService<ContactService>(),
                sp.GetRequiredService<WatchService>(),
                sp.GetRequiredService<AetherNetNodeService.Host.Cast.DlnaCastService>(),
                sp.GetService<IRadioMesh>(),
                sp.GetService<ILogger<AetherNetNodeService.Host.Cast.CastService>>()));
        services.AddSingleton<AetherNetNodeService.Host.Cast.UpnpRendererService>(sp =>
            new AetherNetNodeService.Host.Cast.UpnpRendererService(
                sp.GetService<AetherNetNodeService.Host.Cast.IMulticastHold>(),
                sp.GetService<ILogger<AetherNetNodeService.Host.Cast.UpnpRendererService>>()));
        // The node's own carrier and store (NodeCore): this list's messaging only passes things to the node.
        services.AddSingleton(node.GetRequiredService<DtnCarrierService>());
        services.AddSingleton<ProxyDirectory>();
#if ANDROID
        services.AddSingleton<IAppShareService, AetherNetNodeService.Android.AndroidAppShareService>();
#else
        services.AddSingleton<IAppShareService, NoAppShare>();
#endif
        services.AddSingleton<AppHandout>();
#if ANDROID
        services.AddSingleton<AetherNetNodeService.Android.GatewayService>(sp =>
            new AetherNetNodeService.Android.GatewayService(
                sp.GetRequiredService<ProxyDirectory>(),
                (url, ct) => sp.GetRequiredService<ChatService>().OfferProxyToCircleAsync(url, ct),
                sp.GetService<ILogger<AetherNetNodeService.Android.GatewayService>>()));
        services.AddSingleton<IRelayHost>(sp =>
            sp.GetRequiredService<AetherNetNodeService.Android.GatewayService>());
#endif
        services.AddSingleton<AttachmentService>();
        services.AddSingleton<WarmUpService>();
#if ANDROID
        services.AddSingleton<IAudioIo, AetherNetNodeService.Android.AndroidAudioIo>();
#else
        services.AddSingleton<IAudioIo, NullAudioIo>();
#endif
        services.AddSingleton<IWifiDirectGroup, NullWifiDirectGroup>();

        // The camera and the screen are the app's, and so is the recorder. A call here reaches them through the menu.
        services.AddSingleton<AppVideoIo>();
        services.AddSingleton<IVideoIo>(sp => sp.GetRequiredService<AppVideoIo>());

        // The node's own hold on the Wi-Fi radio, the one Aether Aware asks before it scans: a call holds it while it runs
        // (WifiScanHold says why). A node without one gets one nobody else reads, and nothing there scans.
        services.AddSingleton(node.GetService<WifiScanHold>() ?? new WifiScanHold());
        services.AddSingleton<CallService>();
        services.AddSingleton<GroupCallService>();
        services.AddScoped<MeshLabService>();
        services.AddSingleton<ICardStore, AetherStoreCardStore>();
        services.AddSingleton<IMeshLink, RadioMeshLink>();
        services.AddAetherBrowser();
        services.AddSingleton<HandedCard.OpenPackaged>(
            _ => async named => await FileSystem.OpenAppPackageFileAsync(named));
        services.AddSingleton<ICircleContacts, StoreCircleContacts>();
        services.AddSingleton<FastRadioService>();
        // The node's one directory of rotating-address keys: the one its radio reads to address a contact by a rotating
        // address. Chat learns keys into it; a directory of its own was one the radio never saw.
        services.AddSingleton(node.GetRequiredService<CircleDirectory>());
        services.AddSingleton(node.GetRequiredService<RoutingKeyShare>());
    }

    // The app's warm-up, step for step. The steps left out are the app's own: handing over the deep link its window had
    // just been opened with, and setting where invite links and taps arrive, which the app's activity hands over.
    private static void Warm(IServiceProvider app)
    {
        Warm("store", () => app.GetService<AetherStore>());
        Warm("identity", () => app.GetService<IIdentityService>());
        Warm("cards", () => app.GetService<IContentStore>());
        Warm("contacts", () => app.GetService<ContactService>());
        // Listening from the start, so a pairing reaches this device whichever app shows or reads the code.
        Warm("devices", () => app.GetService<AetherNetNodeService.Host.Devices.DevicePairing>());
        Warm("node contacts", () => app.GetService<NodeContactSync>()?.SyncInBackground());
        Warm("attachments", () =>
        {
            var attachments = app.GetService<AttachmentService>();
            if (attachments is not null) attachments.Trace += m => Say("AetherAtt", m);
        });
        Warm("handout", () =>
        {
            var handout = app.GetService<AppHandout>();
            if (handout is not null) handout.Say += m => Say("AetherGive", m);
        });
        Warm("chat", () =>
        {
            var chat = app.GetService<ChatService>();
            if (chat is not null) chat.Trace += m => Say("AetherChat", m);

            // Chat took the key handovers that arrive for itself as it started; they are the node's (RoutingKeyShare),
            // which answers with this phone's own key before it learns theirs and never takes a handover it cannot open
            // for a broken session.
            if (app.GetService<RoutingKeyShare>() is { } keys
                && app.GetService<AetherNet.Messaging.MeshInboundDispatcher>() is { } dispatcher)
                dispatcher.Register(AetherNet.Protocol.PacketType.EridAnnounce, (packet, ct) => keys.ReceiveAsync(packet, ct));
        });
        // No inbound pump of this list's own: the dispatcher is the node's, and the node already feeds it the radio.
        Warm("negotiation", () =>
        {
            var handshake = app.GetService<AetherNet.Handshake.IHandshakeService>();
            var dispatcher = app.GetService<AetherNet.Messaging.MeshInboundDispatcher>();
            var radio = app.GetService<IRadioMesh>();
            if (handshake is null || dispatcher is null || radio is null) return;
            dispatcher.Register(AetherNet.Protocol.PacketType.Hello,
                (packet, ct) => handshake.HandleHelloAsync(packet, ct));
            dispatcher.Register(AetherNet.Protocol.PacketType.HelloAck,
                (packet, ct) => handshake.HandleHelloAckAsync(packet, ct));
            radio.PeerLinked += peer => _ = handshake.InitiateAsync(peer);
            handshake.PeerNegotiated += (_, caps) =>
            {
                var transports = caps.Capabilities
                    .Where(AetherNet.Transport.Services.TransportCapability.IsTransport)
                    .ToHashSet(StringComparer.Ordinal);
                radio.NotePeerTransports(caps.PeerUhid, transports);
            };
            handshake.PeerNegotiated += (_, caps) =>
                Say("AetherNeg", $"negotiated with {caps.PeerUhid}: [{string.Join(", ", caps.Capabilities)}]");
        });
        Warm("calls", () =>
        {
            var calls = app.GetService<CallService>();
            if (calls is not null) calls.Trace += m => Say("AetherVoice", m);
        });
        Warm("group calls", () =>
        {
            var group = app.GetService<GroupCallService>();
            if (group is not null) group.Trace += m => Say("AetherGroupVoice", m);
        });
#if ANDROID
        // Whether the node has a call, for the call's hold: Aether asks for the hold as the person answers, before this side
        // holds the call itself, and a hold asked for with no call on lets go (AetherCallService).
        Warm("call hold", () =>
        {
            var calls = app.GetService<CallService>();
            var group = app.GetService<GroupCallService>();
            AetherNetNodeService.Android.AetherCallService.CallWith = () =>
                calls?.PeerTag ?? (group is { Joined: true } ? group.GroupId ?? "" : null);
        });
#endif
        Warm("sos", () => app.GetService<SosService>()?.Prime());
        Warm("watch", () => app.GetService<WatchService>());
        Warm("carry", () => app.GetService<DtnCarrierService>()?.Prime());
        Warm("cast", () =>
        {
            var dlna = app.GetService<AetherNetNodeService.Host.Cast.DlnaCastService>();
            if (dlna is not null) dlna.Trace += m => Say("AetherCast", m);
        });
        Warm("renderer", () =>
        {
            var rend = app.GetService<AetherNetNodeService.Host.Cast.UpnpRendererService>();
            var me = app.GetService<IIdentityService>();
            if (rend is null || me is null) return;
            rend.Trace += m => Say("AetherCast", m);
            var model = Microsoft.Maui.Devices.DeviceInfo.Current.Model;
            // The phone's model, as any phone casts under: not the software's name, which would pick out who runs it.
            var name = string.IsNullOrWhiteSpace(model) ? "Phone" : model;
            rend.Start(me.AetherTag, name);
        });
        Warm("circle", () => app.GetService<CircleDirectory>());
        Warm("fast-radio", () =>
        {
            var fast = app.GetService<FastRadioService>();
            if (fast is null) return;
            var lastSaid = "";
            fast.Trace += m =>
            {
                if (string.Equals(m, lastSaid, StringComparison.Ordinal)) return;
                lastSaid = m;
                Say("AetherFast", m);
            };
        });
    }

    private static void Warm(string what, Action build)
    {
        try
        {
            build();
        }
        catch (Exception ex)
        {
            Say("AetherWarmup", $"{what} did not start: {ex}");
        }
    }

    private static void Say(string tag, string line)
    {
#if ANDROID
        global::Android.Util.Log.Info(tag, line);
#else
        System.Diagnostics.Debug.WriteLine($"{tag}: {line}");
#endif
    }
}
