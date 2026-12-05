// SPDX-License-Identifier: MIT
#if ANDROID
namespace AetherNet.Transport.Android;

/// <summary>
/// Lets go of the Java objects that radio code reads, as soon as it is finished with them.
/// </summary>
/// <remarks>
/// <para>
/// Every Java object that surfaces in .NET — a scan result, a device, a list, a buffer — carries a small native block
/// beside it, and .NET for Android frees that block only for an object that is disposed. An object left to the garbage
/// collector keeps its block for good: <c>AndroidValueManager.FinalizePeer</c> clears the object's reference before
/// marking it finalized, and <c>JavaObject</c> frees the block only when an object already marked has its reference
/// cleared. The same in .NET for Android 36.1.12, 36.1.53 and 37.2.31.
/// </para>
/// <para>
/// Measured on AngelDust, 2026-12-03, with Android's own heap profiler: 32 bytes for each of about 250 objects a
/// second, nearly all of them Bluetooth adverts that Aether Aware read and dropped. AetherNetService's native heap grew
/// by about 40 MB an hour while its radios ran, and the service was aborted every few hours.
/// </para>
/// <para>
/// So code that runs often disposes every Java object it was handed or read, once it is finished with it. Disposing
/// lets go of .NET's hold only: the Java object lives on for as long as Java uses it. Never dispose one that is kept —
/// in a field, or registered with Android as a callback — because that one is still in use.
/// </para>
/// </remarks>
public static class JavaPeers
{
    /// <summary>Let go of a Java object, or a Java list or array read from one. Nothing happens to anything else.</summary>
    public static void Release(object? peer)
    {
        if (peer is Java.Lang.Object java)
        {
            java.Dispose();
        }
    }
}
#endif
