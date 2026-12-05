// SPDX-License-Identifier: MIT

using System.Text;
using AetherNet.Identity;
using AetherNet.Security.Models;
using AetherNet.Security.Services;

namespace AetherNet.PreKeys;

/// <summary>
/// A pre-key bundle's word that it belongs to the AetherTag it names: the Signal identity keys it carries, signed by the
/// node key that tag is worked out from.
/// </summary>
/// <remarks>
/// <para>
/// A bundle's Signal identity key is the protocol's own, made apart from the node's key, and nothing tied the two
/// together: a session was stored under whatever tag the bundle itself claimed (found 2026-12-04). Pre-key packets
/// carry stable tags in clear and a radio can hand a packet to the wrong peer, so a device that saw a request could
/// answer for somebody else's tag and get a session as them — and read what was sent to them.
/// </para>
/// <para>
/// An AetherTag is a hash of a node's public key (<see cref="AetherNetTag.Verify"/>), so only the holder of that key can
/// say "this identity is mine" for that tag. A bundle without that word, or with a word the tag's key did not give, is
/// not adopted.
/// </para>
/// </remarks>
public static class PreKeyOwnership
{
    /// <summary>
    /// What every ownership statement begins with: it binds the signature to this one use, and it is how the node knows
    /// to refuse to sign one for an app (only the node publishes its own bundle).
    /// </summary>
    public static ReadOnlySpan<byte> Domain => "aether-prekey-owner-v1\n"u8;

    /// <summary>Whether <paramref name="data"/> is an ownership statement — the node signs these only for itself.</summary>
    public static bool IsOwnershipBody(ReadOnlySpan<byte> data) => data.StartsWith(Domain);

    /// <summary>What the tag's key signs: the domain, the tag, and both of the bundle's identity keys.</summary>
    public static byte[] SignedBody(string uhid, byte[] identityKey, byte[] identityKeyX25519)
    {
        ArgumentException.ThrowIfNullOrEmpty(uhid);
        return [.. Domain, .. Encoding.UTF8.GetBytes(uhid), (byte)'\n', .. identityKey, .. identityKeyX25519];
    }

    /// <summary>The bundle, with its owner's word that it is theirs.</summary>
    /// <param name="bundle">This node's bundle, naming this node's tag.</param>
    /// <param name="ownerKey">This node's public key, the one its tag is worked out from.</param>
    /// <param name="sign">Signs with that key's private half, which never leaves the node.</param>
    public static PreKeyBundle Attest(PreKeyBundle bundle, byte[] ownerKey, Func<byte[], byte[]> sign)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(ownerKey);
        ArgumentNullException.ThrowIfNull(sign);
        var body = SignedBody(bundle.Uhid, bundle.IdentityKey, bundle.IdentityKeyX25519);
        return bundle with { OwnerKey = ownerKey.ToArray(), OwnerSignature = sign(body) };
    }

    /// <summary>
    /// Whether the bundle carries its owner's word, given by the key the tag it names is worked out from.
    /// </summary>
    public static bool IsOwnedByClaimedTag(PreKeyBundle? bundle)
    {
        if (bundle is null || string.IsNullOrEmpty(bundle.Uhid)) return false;
        if (bundle.OwnerKey is not { Length: 32 } key || bundle.OwnerSignature is not { Length: 64 } signature) return false;
        if (!AetherNetTag.Verify(bundle.Uhid, key)) return false;

        try
        {
            return Ed25519SigningService.Verify(key, SignedBody(bundle.Uhid, bundle.IdentityKey, bundle.IdentityKeyX25519), signature);
        }
        catch (Exception)
        {
            return false;   // a malformed key or signature is a refusal, never a crash on the receive path
        }
    }
}
