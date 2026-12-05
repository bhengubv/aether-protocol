// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text;
using AetherNet.Identity;
using AetherNet.Rendezvous;

namespace AetherNetNodeService.Host.Devices;

/// <summary>
/// What a new device shows so that one of its person's other devices can find it: its tag, its public key, and a
/// secret made for this one pairing.
/// </summary>
/// <remarks>
/// <para>
/// The new device shows it — a QR on its screen — and the device the person already has reads it. Only a device that
/// read it can work out where the new one is waiting (<see cref="MeetAt"/>) and prove that it read it (<see
/// cref="Proof"/>). The secret itself never goes over the air.
/// </para>
/// <para>
/// It reads as a link, like an invite: <c>aether://TAG/pair?k=KEY&amp;s=SECRET</c>. The key is checked against the
/// tag, so a card that names one device and carries another's key is refused.
/// </para>
/// </remarks>
/// <param name="Tag">The new device.</param>
/// <param name="PublicKey">The new device's public key, which its tag derives from.</param>
/// <param name="Secret">Made for this pairing alone, and forgotten when it ends.</param>
public sealed record PairingCard(AetherNetTag Tag, byte[] PublicKey, byte[] Secret)
{
    /// <summary>The secret's length, in bytes.</summary>
    public const int SecretLength = 16;

    /// <summary>What the link's path says, after the tag.</summary>
    public const string Verb = "pair";

    /// <summary>What a meeting at a pairing calls the far side, on the device that does not know it yet.</summary>
    public const string Unknown = "pairing";

    /// <summary>Ties every derivation here to pairing, so the same secret used elsewhere yields nothing here.</summary>
    private const string Info = "aether-pairing-v1";

    /// <summary>A card for this device, with a new secret.</summary>
    public static PairingCard New(AetherNetTag tag, byte[] publicKey)
        => new(tag, publicKey.ToArray(), RandomNumberGenerator.GetBytes(SecretLength));

    /// <summary>The card as the link a QR carries.</summary>
    public string Format() => $"aether://{Tag.Value}/{Verb}?k={Url(PublicKey)}&s={Url(Secret)}";

    /// <summary>Read a card from a scanned link. False for anything else, including an invite to add a person.</summary>
    public static bool TryParse(string? text, out PairingCard card)
    {
        card = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim();
        if (!value.StartsWith("aether://", StringComparison.OrdinalIgnoreCase)) return false;
        value = value["aether://".Length..];

        var question = value.IndexOf('?');
        if (question < 0) return false;
        var query = value[(question + 1)..];
        var path = value[..question].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path is not [var tagText, Verb]) return false;
        if (!AetherNetTag.TryParse(tagText, out var tag)) return false;

        byte[]? key = null, secret = null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.StartsWith("k=", StringComparison.Ordinal)) key = FromUrl(pair[2..]);
            else if (pair.StartsWith("s=", StringComparison.Ordinal)) secret = FromUrl(pair[2..]);
        }

        if (key is null || secret is not { Length: SecretLength }) return false;
        if (!AetherNetTag.Verify(tag.Value, key)) return false;   // the key must be the tag's own

        card = new PairingCard(tag, key, secret);
        return true;
    }

    /// <summary>
    /// Where the two devices meet: derived from the new device's tag and the secret, so only a device holding this
    /// card can work it out. The new device opens and waits there; the one that read the card goes to it.
    /// </summary>
    /// <param name="newDevice">True on the device that showed the card, which does not know the other's tag yet.</param>
    public Meeting MeetAt(bool newDevice)
    {
        Span<byte> derived = stackalloc byte[16];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Secret, derived, Encoding.UTF8.GetBytes(Tag.Value), Encoding.UTF8.GetBytes(Info + "/meet"));
        var rendezvous = Convert.ToHexString(derived)[..Meeting.Length];
        return new Meeting(newDevice ? Unknown : Tag.Value, rendezvous, IStart: newDevice);
    }

    /// <summary>Proof of holding this card, for one step of the pairing and the exact things it vouches for.</summary>
    public byte[] Proof(string step, params string[] parts)
        => HMACSHA256.HashData(Secret, Encoding.UTF8.GetBytes(Info + "/" + step + "\n" + string.Join("\n", parts)));

    /// <summary>Whether <paramref name="proof"/> was made by a holder of this card, for this step and these things.</summary>
    public bool Proves(byte[]? proof, string step, params string[] parts)
        => proof is { Length: 32 } && CryptographicOperations.FixedTimeEquals(proof, Proof(step, parts));

    /// <summary>
    /// Seal what one step of the pairing carries — keys, links, the person's contacts and devices — so that only a holder
    /// of this card can read it.
    /// </summary>
    /// <remarks>
    /// A message can land on a device it was not meant for: the radios hand a packet to whichever peer they hold, and a
    /// session can be set up by a device answering for a tag that is not its own. The proofs already stop such a device
    /// finishing the pairing; sealed, it reads nothing either. AES-GCM, under a key derived from the secret, the step
    /// bound in as associated data so a sealed request cannot be passed off as an answer.
    /// </remarks>
    /// <returns>Nonce, ciphertext and tag, in that order.</returns>
    public byte[] Seal(string step, ReadOnlySpan<byte> plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceLength);
        var sealedBytes = new byte[NonceLength + plain.Length + TagLength];
        nonce.CopyTo(sealedBytes, 0);
        using var aes = new AesGcm(SealKey(), TagLength);
        aes.Encrypt(nonce, plain, sealedBytes.AsSpan(NonceLength, plain.Length), sealedBytes.AsSpan(NonceLength + plain.Length), SealedFor(step));
        return sealedBytes;
    }

    /// <summary>Open what <see cref="Seal"/> sealed for this step; null when it was sealed under another card, or altered.</summary>
    public byte[]? Open(string step, ReadOnlySpan<byte> sealedBytes)
    {
        if (sealedBytes.Length < NonceLength + TagLength) return null;
        var cipher = sealedBytes[NonceLength..^TagLength];
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(SealKey(), TagLength);
            aes.Decrypt(sealedBytes[..NonceLength], cipher, sealedBytes[^TagLength..], plain, SealedFor(step));
            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }

    private const int NonceLength = 12;
    private const int TagLength = 16;

    private byte[] SealKey()
    {
        var key = new byte[32];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Secret, key, Encoding.UTF8.GetBytes(Tag.Value), Encoding.UTF8.GetBytes(Info + "/seal"));
        return key;
    }

    private static byte[] SealedFor(string step) => Encoding.UTF8.GetBytes(Info + "/seal/" + step);

    private static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? FromUrl(string text)
    {
        try
        {
            var b64 = Uri.UnescapeDataString(text).Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
