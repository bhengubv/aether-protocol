// SPDX-License-Identifier: MIT
namespace AetherNetService;

/// <summary>
/// How AetherNetService applies a change to its radios: the way a cable is re-plugged. A radio once stopped cannot be
/// started again (its <c>Stop</c> disposes it), so the setting is written, this process ends, and the next one comes up
/// with the radios as asked — started at once for the app still connected to it: a bind on a phone, the app's client
/// starting it again when the pipe closes on a computer. Connected apps reconnect by themselves, as after an update.
/// </summary>
internal static class ServiceRestart
{
    /// <summary>Long enough for the reply to reach the app that asked before the process goes.</summary>
    private static readonly TimeSpan ReplyFirst = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Done just before the process ends: on a phone, the open lock's key handed to the next process, so a switch the
    /// person just made does not ask them to unlock again (<see cref="NodeLock.HandOver"/>).
    /// </summary>
    public static Action? BeforeExit { get; set; }

    public static void AfterTheReply() => _ = Task.Run(async () =>
    {
        await Task.Delay(ReplyFirst).ConfigureAwait(false);
        try
        {
            BeforeExit?.Invoke();
        }
        catch (Exception)
        {
            // Not handed over: the next process asks for the unlock, as after any other restart.
        }

#if ANDROID
        global::Android.OS.Process.KillProcess(global::Android.OS.Process.MyPid());
#else
        Environment.Exit(0);
#endif
    });
}
