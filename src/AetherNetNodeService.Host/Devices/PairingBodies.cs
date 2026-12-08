// SPDX-License-Identifier: MIT
using AetherNet.Security.Sync;

namespace AetherNetNodeService.Host.Devices;

/// <summary>
/// What a device link and a device revocation look like, so the node can refuse to sign either for an app. Kept apart
/// from <see cref="DevicePairing"/>: pairing is .NET 10 only, like the services it stands on, and the node itself is
/// built for .NET 9 as well.
/// </summary>
public static class PairingBodies
{
    /// <summary>Exactly what a device link signs: its version, a device id, a 32-byte key and a time.</summary>
    public static bool IsLinkBody(ReadOnlySpan<byte> data)
    {
        const int fixedPart = 1 + 2 + 32 + 8;
        if (data.Length < fixedPart || data[0] != DeviceLinkCodec.FormatVersion) return false;
        var idLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[1..3]);
        return data.Length == fixedPart + idLength;
    }

    /// <summary>What a device revocation signs.</summary>
    public static bool IsRevocationBody(ReadOnlySpan<byte> data) => data.StartsWith("aether-device-revocation-v1"u8);
}
