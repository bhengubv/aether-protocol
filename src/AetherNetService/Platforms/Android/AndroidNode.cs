// SPDX-License-Identifier: MIT
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AetherNet.Identity;
using AetherNet.Mesh;
using AetherNet.Transport.Android;
using AetherNetNodeService.Android;
using AetherNetNodeService.Help;
using AetherNetNodeService.Host;

namespace AetherNetService;

/// <summary>
/// AetherNetService on Android. As the process starts it mints (or loads) the device's one identity, brings up the real
/// radio mesh and the reliable messaging core over it, and wires the exported <see cref="AetherNodeAndroidService"/>
/// so a consumer app that binds gets identity <b>and</b> send/inbox/presence backed by the node's own radios.
///
/// <para>
/// The mesh lives here, in the node — not in any consumer app. This is the whole point of the node service:
/// one device, one node, one radio stack, and every app on the phone shares it by binding rather than each
/// standing up its own.
/// </para>
///
/// <para>
/// It has no UI — a screen is attack surface — but it has a lock of its own (<see cref="NodeLock"/>). It works only on a
/// phone with a screen lock, and opens nothing of itself until that lock has been passed since it started: its data is
/// sealed by a key in the phone's secure hardware that only the unlock makes usable (<see cref="AndroidNodeSeal"/>).
/// Access to the phone is not the gate; access to AetherNet is, so a phone that is taken, or left unlocked, does not
/// hand over the person's other nodes. Once it is open, every app on the phone is admitted (<see cref="OpenGrantStore"/>),
/// and the 24 recovery words still need the person to confirm it is them, on AetherNetService's own prompt.
/// </para>
///
/// <para>
/// What is here is what Android brings to the node — where the key is kept, its radios, its bound service, its
/// foreground service. The node itself is the same on every system (<see cref="NodeCore"/>).
/// </para>
/// </summary>
internal static class AndroidNode
{
    /// <summary>What Aether Aware is called where the radios are switched, so a person can switch it off like one.</summary>
    public const string AwareRadioName = "Aether Aware";

    /// <summary>Everything the node needs, over this phone's radios. <paramref name="dir"/> is where the identity lives.</summary>
    public static void AddServices(IServiceCollection services, string dir)
    {
        // The lock: nothing of the node opens until the phone's screen lock has been passed since it started.
        DataDirectory = dir;
        Seal = new AndroidNodeSeal(dir, message => global::Android.Util.Log.Info("AetherNetService", message));
        Lock = new NodeLock(Seal);
        services.AddSingleton(Lock);
        services.AddSingleton(Confirmations);

        // The key, sealed with the data key the lock opens. A key kept in the clear before the lock (files/aether-node.key)
        // is moved in on the first start, so the phone keeps its AetherTag.
        services.AddSingleton<INodeIdentityStore>(sp =>
            new SealedNodeIdentityStore(dir, () => sp.GetRequiredService<NodeLock>().Files, "aether-node.key"));

        // The real radios.
        services.AddSingleton<IRadioSetup, AndroidRadioSetup>();
        services.AddSingleton<IRadioInventory, AndroidRadioInventory>();
        services.AddSingleton<IRadioMesh, AndroidRadioMesh>();

        // Aether Aware: one Bluetooth scan that takes every advert in the air, the Wi-Fi results, and this phone's
        // own position — and the same radio puts Quiet help's message back on the air. Registered before the node so
        // Quiet help finds it; switched like a radio, and on until the person switches it off. Its Wi-Fi scans wait
        // while a call holds the radio (WifiScanHold says why); the calls are handed the same hold (ServicesCore).
        services.AddSingleton<AetherNetNodeService.Host.WifiScanHold>();
        services.AddSingleton(sp => new AndroidAwareRadio(
            sp.GetService<ILoggerFactory>()?.CreateLogger("AetherAware"),
            sp.GetRequiredService<AetherNetNodeService.Host.WifiScanHold>()));
        services.AddSingleton<IHelpRadio>(sp => sp.GetRequiredService<AndroidAwareRadio>());
        services.AddSingleton<AetherNetNodeService.Host.INodeAwareSource>(sp => sp.GetRequiredService<AndroidAwareRadio>());

        // The ways a person asks for help without opening anything: the power button, and shaking the phone.
        services.AddSingleton(sp => new AndroidHelpTriggers(
            sp.GetRequiredService<QuietHelp>(),
            sp.GetService<ILoggerFactory>()?.CreateLogger("QuietHelpTriggers")));

        NodeCore.Add(services, dir, ServicePermissions.Now, AndroidRadioSetup.Internet);

        // The fast radio: the Circle's Wi-Fi Direct group, worked out from the same contacts. It ran only in the app
        // once, so when the radios moved in here nothing formed the group at all. RadioMeeting already meets every
        // contact and points the other radios, so this is given no mesh to drive — only the question of who is here.
        services.AddSingleton(sp =>
        {
            var radio = sp.GetRequiredService<IRadioMesh>();
            return new FastRadioService(
                sp.GetRequiredService<RadioMeeting>(),
                sp.GetRequiredService<IIdentityService>(),
                ((AndroidRadioMesh)radio).WifiDirect,
                sp.GetService<ILogger<FastRadioService>>(),
                mesh: null,
                isReachable: radio.IsReachable);
        });
    }

    /// <summary>
    /// Publish the node to the apps that bind, and bring the radios up — once MAUI has built the app. Returns at once: a
    /// bind is answered from here on (<see cref="StartingNode"/>), and the node, its services and the radios come up on
    /// their own thread, in that order.
    /// </summary>
    /// <remarks>
    /// Not on the main thread, because Android kills a starting app that has not finished <c>Application.onCreate</c>
    /// within fifteen seconds ("failed to complete startup"). Built there, the node took up to 26 s on a Pixel Watch 3,
    /// and StarDust was killed so on 2026-12-02, just after it restarted.
    /// </remarks>
    public static void Start(IServiceProvider provider)
    {
        var starting = new StartingNode(provider.GetService<ILoggerFactory>()?.CreateLogger("AetherNetService"));
        var nodeLock = provider.GetRequiredService<NodeLock>();

        // While locked, every call — the node's and the menu's — says it is locked, and why. Putting the identity back
        // from the 24 words, or starting again, are answered then too: they are what a lost key needs.
        starting.WhileShut(nodeLock.Answer);
        NodeAnswers.NotYet = nodeLock.Answer;
        NodeAnswers.WhileLocked = (op, argument) => LockedRequests.AnswerAsync(nodeLock, DataDirectory!, op, argument);

        // A restart this service makes itself hands the open key to the next process, so it does not ask again.
        ServiceRestart.BeforeExit = nodeLock.HandOver;

        // The duress PIN, or a panic button, destroys the key behind the lock and everything sealed under it.
        PanicWipeService.AlsoDestroy = () =>
        {
            Seal?.Forget();
            LockedRequests.Clear(DataDirectory!);
        };

        AetherNodeAndroidService.Configure(() => starting, new OpenGrantStore());
        new Thread(() => Build(provider, starting)) { IsBackground = true, Name = "AetherNetService start" }.Start();
    }

    /// <summary>AetherNetService's lock, for the screen that puts up the phone's own lock prompt.</summary>
    internal static NodeLock? Lock { get; private set; }

    /// <summary>What the person confirmed on AetherNetService's own prompt, a moment ago.</summary>
    internal static OwnerConfirmations Confirmations { get; } = new();

    /// <summary>AetherNetService's own directory.</summary>
    internal static string? DataDirectory { get; private set; }

    /// <summary>Where the phone keeps the key behind AetherNet's lock.</summary>
    private static AndroidNodeSeal? Seal { get; set; }

    /// <summary>How long ago this process started, in milliseconds: the clock Android's startup limit runs on.</summary>
    internal static long SinceStart()
        => global::Android.OS.SystemClock.UptimeMillis() - global::Android.OS.Process.StartUptimeMillis;

    private static void Build(IServiceProvider provider, StartingNode starting)
    {
        // The lock first: on a phone just unlocked (after a restart the phone itself made, say) it opens at once; else
        // this thread waits here for the unlock, and every call is told AetherNet is locked until then. The watch says
        // why it is locked, and what opens it.
        // When the process started, and when AetherNet was unlocked: the moments every link after them is counted from.
        var startedAt = DateTimeOffset.Now - TimeSpan.FromMilliseconds(SinceStart());
        var nodeLock = provider.GetRequiredService<NodeLock>();
        if (!nodeLock.TryOpen())
        {
            var watch = new AndroidLockWatch(nodeLock);
            watch.Start();
            nodeLock.Opened.GetAwaiter().GetResult();
            watch.Stop();
        }

        var unlockedAt = DateTimeOffset.Now;
        global::Android.Util.Log.Info("AetherNetService", $"AetherNet is unlocked, {SinceStart()} ms after the process started");

        // The identity put back from the 24 words, after the screen lock was removed: adopted before the node would mint.
        if (LockedRequests.TakeRestore() is { } words)
        {
            try
            {
                var restored = new AetherNet.Identity.NodeIdentityRecovery(provider.GetRequiredService<INodeIdentityStore>())
                    .RestoreFromPhraseAsync(words).AsTask().GetAwaiter().GetResult();
                global::Android.Util.Log.Info("AetherNetService", $"the identity was put back from the 24 words as {restored}");
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("AetherNetService", $"the identity could not be put back from the 24 words: {ex.Message}");
            }
        }

        AetherNodeService node;
        try
        {
            node = NodeCore.Start(provider);
        }
        catch (Exception ex)
        {
            // Every call an app makes says so too, with why — rather than the process dying and coming back to die again.
            global::Android.Util.Log.Error("AetherNetService", $"the node did not start: {ex}");
            starting.Failed(ex);
            return;
        }

        starting.Ready(node);

        // Kept with the links, so how long the first link took after the unlock is read, not reckoned.
        if (provider.GetService<AetherNet.Mesh.IRadioMesh>() is AetherNet.Mesh.RadioMesh mesh)
        {
            mesh.Note(AetherNet.Mesh.LinkMomentKind.Started, startedAt);
            mesh.Note(AetherNet.Mesh.LinkMomentKind.Unlocked, unlockedAt);
        }
        global::Android.Util.Log.Info("AetherNetService", $"the node is ready, {SinceStart()} ms after the process started");

        // The services that moved here from the app, on their own list, on this node. Refused, the node still serves.
        try
        {
            ServicesCore.Start(provider, node, global::Android.App.Application.Context.FilesDir!.AbsolutePath);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Error("AetherNetService", $"the services did not start: {ex}");
        }

        // Bring the radios up off this thread, as before — from here the node is hosting the mesh.
        var radio = provider.GetRequiredService<IRadioMesh>();
        var nearby = provider.GetRequiredService<INodeNearby>();
        _ = Task.Run(() =>
        {
            // AetherNet switched off: only the internet leg, as the person asked, and no Wi-Fi Direct group. The
            // foreground service still holds the process — this is still the phone's way to everyone over data.
            if (!nearby.On)
            {
                try
                {
                    AetherLinkService.Start();
                    radio.SelectRadio(AndroidRadioSetup.Internet);
                    global::Android.Util.Log.Info("AetherNetService", "AetherNet is switched off — internet only, no nearby radio");
                }
                catch (Exception ex)
                {
                    global::Android.Util.Log.Error("AetherNetService", $"internet bring-up failed: {ex}");
                }
                return;
            }

            try
            {
                radio.Link();
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("AetherNetService", $"radio bring-up failed: {ex}");
            }

            // Aether Aware listens beside the mesh: the same Bluetooth, a scan that takes everything rather than
            // only AetherNet, so a finder tag moving with the person can be named. It also carries Quiet help, and
            // feeds it this phone's position and battery.
            try
            {
                if (provider.GetRequiredService<IRadioSwitches>().IsOn(AwareRadioName))
                {
                    var aware = provider.GetRequiredService<AndroidAwareRadio>();
                    var help = provider.GetRequiredService<QuietHelp>();
                    aware.Changed += () =>
                    {
                        if (aware.Here is { } here) help.UpdatePosition(here.Lat, here.Lon, here.At);
                        if (aware.Battery is { } battery) help.UpdateBattery(battery);
                    };
                    aware.Start();

                    // Bluetooth switched on or off changes what Quiet help can put on the air, and nothing in Quiet
                    // help hears it: asked again then, so a screen showing it redraws by itself. After the phone's "turn
                    // on Bluetooth?" from Quiet help's "Put it right", the open screen went on saying it was off (P30,
                    // 2026-10-24).
                    aware.Switched += () => _ = ServicesCore.Services?
                        .GetService<AetherNetNodeService.Host.QuietHelpService>()?.RefreshAsync();

                    // Allowed later — on the phone's prompt from Aware's "Put it right", or on its page — Aware starts
                    // then, as the mesh's radios do, rather than at the service's next start. Start is a no-op once
                    // it is listening, and checks the permission itself.
                    if (provider.GetRequiredService<INodeLinkSource>() is MeshNodeLinkSource link)
                        link.PermissionAllowed += aware.Start;
                }
                else
                {
                    global::Android.Util.Log.Info("AetherNetService", "Aether Aware is switched off — nothing is listened to");
                }

                // The ways a person asks for help without opening anything. These need no radio of their own —
                // only the phone's own button and sensor — so they run whether Aware is switched on or not.
                provider.GetRequiredService<AndroidHelpTriggers>().Start();
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("AetherNetService", $"Aether Aware did not start: {ex}");
            }

            // And keep the Wi-Fi Direct group where it should be for as long as the service runs. Idle until the
            // radio is allowed and there is somebody to form it with; it checks again every few seconds. Not at all
            // when the person has switched Wi-Fi Direct off.
            try
            {
                if (provider.GetRequiredService<IRadioSwitches>().IsOn("Wi-Fi Direct"))
                    provider.GetRequiredService<FastRadioService>().KeepUp();
                else
                    global::Android.Util.Log.Info("AetherNetService", "Wi-Fi Direct is switched off — no group");
            }
            catch (Exception ex)
            {
                global::Android.Util.Log.Error("AetherNetService", $"fast radio did not start: {ex}");
            }
        });
    }
}
