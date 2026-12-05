// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using System.Text;

namespace AetherNetNodeService.Host;

/// <summary>
/// Files sealed with AetherNetService's data key: AES-256-GCM, so a file copied off the device reads as noise, and a
/// file changed on it refuses to open rather than being believed. Each file is bound to its own name, so one sealed
/// file put in the place of another does not open either.
/// </summary>
/// <remarks>
/// <para>
/// The data key is never on disk in the clear. The device's own lock opens it — on a phone, a key in its secure
/// hardware that works only once the screen lock has been passed; on a computer, Windows for the person signed in — and
/// AetherNetService holds it in memory only while it runs. So what is sealed here is what would hand over the person's
/// other nodes if it were read: the identity, the sessions with each contact, the keys that recognise them behind a
/// rotating address, and the key only their guardians hold.
/// </para>
/// <para>
/// A file is written whole, to a temporary name and then moved over the old one, so a write cut short leaves the old
/// file rather than half of a new one.
/// </para>
/// </remarks>
public sealed class SealedFiles
{
    /// <summary>The length of the data key, in bytes.</summary>
    public const int KeyLength = 32;

    private const int NonceLength = 12;
    private const int TagLength = 16;
    private static ReadOnlySpan<byte> Magic => "AES1"u8;

    private readonly byte[] _key;

    /// <param name="key">The 32-byte data key.</param>
    public SealedFiles(byte[] key)
    {
        if (key is not { Length: KeyLength })
            throw new ArgumentException($"The data key is {KeyLength} bytes.", nameof(key));
        _key = key.ToArray();
    }

    /// <summary>A new random data key.</summary>
    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(KeyLength);

    /// <summary>Whether these bytes are a sealed file rather than a plain one.</summary>
    public static bool IsSealed(ReadOnlySpan<byte> bytes) => bytes.Length >= Magic.Length + NonceLength + TagLength && bytes.StartsWith(Magic);

    /// <summary>The file's contents, opened; null when there is no such file.</summary>
    /// <exception cref="CryptographicException">It is there and does not open with this key: changed, or sealed by another.</exception>
    public byte[]? Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!File.Exists(path)) return null;
        return Open(File.ReadAllBytes(path), Path.GetFileName(path));
    }

    /// <summary>The file's contents as text, opened; null when there is no such file.</summary>
    /// <exception cref="CryptographicException">It is there and does not open with this key.</exception>
    public string? ReadText(string path) => Read(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    /// <summary>Seal <paramref name="plain"/> into the file, replacing what was there.</summary>
    public void Write(string path, ReadOnlySpan<byte> plain)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var sealedBytes = Seal(plain, Path.GetFileName(path));
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, sealedBytes);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Seal <paramref name="text"/> into the file, replacing what was there.</summary>
    public void WriteText(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// A file name for something that must not be readable from the name itself — a contact's address, say. The same
    /// value gives the same name for as long as the data key is the same; without the key the name says nothing.
    /// </summary>
    public string NameFor(string purpose, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(purpose);
        ArgumentNullException.ThrowIfNull(value);
        var mac = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(purpose + "\n" + value));
        return Convert.ToHexString(mac, 0, 16).ToLowerInvariant();
    }

    /// <summary>
    /// Move a plain file into a sealed one: its contents sealed at <paramref name="sealedPath"/>, read back to be sure,
    /// and then the plain file overwritten and removed. Returns the contents, or null when there was no plain file.
    /// </summary>
    public byte[]? Adopt(string plainPath, string sealedPath)
    {
        if (!File.Exists(plainPath)) return null;
        var plain = File.ReadAllBytes(plainPath);
        Write(sealedPath, plain);
        if (Read(sealedPath) is not { } back || !back.AsSpan().SequenceEqual(plain))
            throw new IOException($"{Path.GetFileName(sealedPath)} did not read back as it was written; the plain file is kept.");
        Scrub(plainPath);
        return plain;
    }

    /// <summary>Overwrite a file with random bytes, then remove it. Best effort: flash storage may keep old blocks.</summary>
    public static void Scrub(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            var length = (int)Math.Min(new FileInfo(path).Length, 1 << 20);
            if (length > 0) File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Removed below either way.
        }

        File.Delete(path);
    }

    private byte[] Seal(ReadOnlySpan<byte> plain, string name)
    {
        var output = new byte[Magic.Length + NonceLength + plain.Length + TagLength];
        Magic.CopyTo(output);
        var nonce = output.AsSpan(Magic.Length, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        var cipher = output.AsSpan(Magic.Length + NonceLength, plain.Length);
        var tag = output.AsSpan(Magic.Length + NonceLength + plain.Length, TagLength);
        using var aes = new AesGcm(_key, TagLength);
        aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(name));
        return output;
    }

    private byte[] Open(byte[] sealedBytes, string name)
    {
        if (!IsSealed(sealedBytes))
            throw new CryptographicException($"{name} is not a sealed file.");
        var nonce = sealedBytes.AsSpan(Magic.Length, NonceLength);
        var cipherLength = sealedBytes.Length - Magic.Length - NonceLength - TagLength;
        var cipher = sealedBytes.AsSpan(Magic.Length + NonceLength, cipherLength);
        var tag = sealedBytes.AsSpan(Magic.Length + NonceLength + cipherLength, TagLength);
        var plain = new byte[cipherLength];
        using var aes = new AesGcm(_key, TagLength);
        aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(name));
        return plain;
    }
}
