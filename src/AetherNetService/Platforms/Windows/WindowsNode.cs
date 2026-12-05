// SPDX-License-Identifier: MIT
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AetherNet.Identity;
using AetherNet.Mesh;
using AetherNet.Transport.Windows;
using AetherNetNodeService.Host;
using AetherNetNodeService.Pipe;
using AetherNetNodeService.Windows;

namespace AetherNetService;

/// <summary>
/// AetherNetService on Windows: the same node as on a phone (<see cref="NodeCore"/>), reached by apps over a named
/// pipe instead of a bind. It has no window — a screen is attack surface — but it has the lock every AetherNetService
/// has (<see cref="NodeLock"/>): it works only where the sign-in has Windows Hello, and its data key is sealed by Windows
/// for the person signed in (<see cref="WindowsNodeSeal"/>), so the sign-in is the check. Only processes of the person
/// signed in can open the pipe, and past that every caller is admitted (<see cref="OpenGrantStore"/>).
///
/// <para>
/// The computer's radios are the phone's radio mesh with Windows' radios in it (<see cref="WindowsRadioMesh"/>):
/// Wi-Fi Direct, Bluetooth, the internet relay, and the network the computer is on — every one on unless the person
/// switched it off in an app.
/// </para>
/// </summary>
internal static class WindowsNode
{
    /// <summary>Held for as long as this process runs: one AetherNetService for the person signed in.</summary>
    private static Mutex? _one;

    private static PipeNodeServer? _pipe;

    /// <summary>Where AetherNetService keeps the identity and everything beside it.</summary>
    public static string Directory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AetherNetService");

    /// <summary>Be the one AetherNetService for the person signed in. False when another is already running.</summary>
    public static bool BeTheOne()
    {
        var one = new Mutex(initiallyOwned: true, @"Local\AetherNetService", out var first);
        if (!first)
        {
            one.Dispose();
            return false;
        }

        _one = one;
        return true;
    }

    /// <summary>Everything the node needs on this computer. <paramref name="dir"/> is where the identity lives.</summary>
    public static void AddServices(IServiceCollection services, string dir)
    {
        // The lock: AetherNet works only where the sign-in has Windows Hello, and opens with the person signed in.
        _seal = new WindowsNodeSeal(dir, message => FileLog(message));
        services.AddSingleton(new NodeLock(_seal));

        // The key, sealed by Windows for the person signed in.
        services.AddSingleton<INodeIdentityStore>(new ProtectedNodeIdentityStore(dir));

        // The computer's radios.
        services.AddSingleton<IRadioMesh, WindowsRadioMesh>();

        // Windows asks nothing of an app run by the person signed in, so there are no permissions to show.
        NodeCore.Add(services, dir, static () => [], internetRadio: "Internet");
    }

    private static WindowsNodeSeal? _seal;
    private static ILogger? _log;

    private static void FileLog(string message) => _log?.LogInformation("{Message}", message);

    /// <summary>
    /// Publish the node on the pipe — once MAUI has built the app. The pipe answers at once: until the lock opens, every
    /// call is told AetherNet is locked and why, and once it opens the node is built on its own thread.
    /// </summary>
    public static void Start(IServiceProvider provider)
    {
        var logs = provider.GetService<ILoggerFactory>();
        var log = _log = logs?.CreateLogger("AetherNetService");

        var starting = new StartingNode(log);
        var nodeLock = provider.GetRequiredService<NodeLock>();
        starting.WhileShut(nodeLock.Answer);
        NodeAnswers.NotYet = nodeLock.Answer;
        // A key Windows will not open any more takes the identity it sealed with it.
        NodeAnswers.WhileLocked = (op, argument) => LockedRequests.AnswerAsync(nodeLock, Directory, op, argument, "aether-node.key");
        PanicWipeService.AlsoDestroy = () =>
        {
            _seal?.Forget();
            LockedRequests.Clear(Directory, "aether-node.key");
        };

        _pipe = new PipeNodeServer(() => starting, new OpenGrantStore(), logger: logs?.CreateLogger<PipeNodeServer>());
        _pipe.Start();

        // Where Windows finds AetherNetService by name, so an app can start it. Written each start, as an installer would.
        try
        {
            if (Environment.ProcessPath is { } path)
            {
                WindowsNodeLauncher.Register(path);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            log?.LogWarning(ex, "could not tell Windows where AetherNetService is; apps can reach it only while it runs");
        }

        new Thread(() => Build(provider, starting, nodeLock)) { IsBackground = true, Name = "AetherNetService start" }.Start();
    }

    private static void Build(IServiceProvider provider, StartingNode starting, NodeLock nodeLock)
    {
        var log = _log;

        // The lock first. With Windows Hello set up it opens at once, for the person signed in; without, it is asked
        // again every twenty seconds, and every call is told to set Hello up until then.
        var said = false;
        while (!nodeLock.TryOpen())
        {
            if (!said) log?.LogWarning("AetherNet is locked ({State}): it starts once Windows Hello is set up", nodeLock.State);
            said = true;
            if (nodeLock.State == LockState.KeyLost)
            {
                nodeLock.Opened.Wait();   // the 24 words, or a new start, through the menu
                break;
            }

            Thread.Sleep(TimeSpan.FromSeconds(20));
        }

        // The identity put back from the 24 words, after Windows would not open the old key: adopted before a mint.
        if (LockedRequests.TakeRestore() is { } words)
        {
            try
            {
                var restored = new AetherNet.Identity.NodeIdentityRecovery(provider.GetRequiredService<INodeIdentityStore>())
                    .RestoreFromPhraseAsync(words).AsTask().GetAwaiter().GetResult();
                log?.LogInformation("the identity was put back from the 24 words as {Tag}", restored);
            }
            catch (Exception ex)
            {
                log?.LogError(ex, "the identity could not be put back from the 24 words");
            }
        }

        AetherNodeService node;
        try
        {
            node = NodeCore.Start(provider);
        }
        catch (Exception ex)
        {
            log?.LogError(ex, "the node did not start");
            starting.Failed(ex);
            return;
        }

        starting.Ready(node);

        // The services that moved here from the app, on their own list, on this node.
        try
        {
            ServicesCore.Start(provider, node, Directory);
        }
        catch (Exception ex)
        {
            log?.LogError(ex, "the services did not start");
        }

        // Bring the radios up off the launch thread — from here the computer is hosting the mesh. AetherNet switched off:
        // only the internet leg, as the person asked.
        var radio = provider.GetRequiredService<IRadioMesh>();
        var nearby = provider.GetRequiredService<INodeNearby>();
        _ = Task.Run(() =>
        {
            try
            {
                if (nearby.On)
                {
                    radio.Link();
                }
                else
                {
                    radio.SelectRadio("Internet");
                    log?.LogInformation("AetherNet is switched off — internet only, no nearby radio");
                }
            }
            catch (Exception ex)
            {
                log?.LogError(ex, "radio bring-up failed");
            }
        });
    }
}
