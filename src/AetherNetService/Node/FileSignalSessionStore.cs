// SPDX-License-Identifier: MIT
using System.Text;
using AetherNet.Security.Services;
using AetherNetNodeService.Host;

namespace AetherNetService;

/// <summary>
/// The node's Signal session persistence: one file per peer under a private <c>sessions</c> directory, so a
/// ratchet survives the node process restarting. Without it two nodes rebuild their session from scratch on
/// every launch — each as X3DH initiator — and diverge into different root keys for one pair, after which
/// every message between them fails its authentication tag and reads exactly like broken crypto (see
/// <see cref="ISignalSessionBlobStore"/>). The directory is app-private: a session is as protected as the
/// messages it can decrypt, and nothing leaves the device.
/// </summary>
internal sealed class FileSignalSessionStore : ISignalSessionBlobStore
{
    private const string Purpose = "signal-session";
    private readonly string _dir;
    private readonly SealedFiles? _sealed;

    /// <param name="directory">AetherNetService's own directory; the sessions go in its <c>sessions</c> folder.</param>
    /// <param name="files">
    /// The files sealed with AetherNetService's data key. A session can open every message to and from its contact, so
    /// it is kept sealed, and under a name that does not say who the contact is. Sessions kept in the clear before the
    /// lock are moved in on the first start. Null keeps them in the clear (tests).
    /// </param>
    public FileSignalSessionStore(string directory, SealedFiles? files = null)
    {
        _dir = Path.Combine(directory, "sessions");
        _sealed = files;
        Directory.CreateDirectory(_dir);
        if (files is not null) AdoptPlain(files);
    }

    // A peer's UHID is hex-encoded into the filename so any address is a legal file name on any filesystem. Sealed, the
    // name is keyed instead, so it says nothing of the peer without the key; the peer is kept inside, beside the session.
    private string PlainPathFor(string peerUhid)
        => Path.Combine(_dir, Convert.ToHexString(Encoding.UTF8.GetBytes(peerUhid)) + ".sess");

    private string SealedPathFor(string peerUhid)
        => Path.Combine(_dir, _sealed!.NameFor(Purpose, peerUhid) + ".sealed");

    public Task<byte[]?> LoadAsync(string peerUhid, CancellationToken cancellationToken = default)
    {
        if (_sealed is null)
        {
            var path = PlainPathFor(peerUhid);
            return Task.FromResult(File.Exists(path) ? File.ReadAllBytes(path) : null);
        }

        try
        {
            return Task.FromResult(Unpack(_sealed.Read(SealedPathFor(peerUhid)), out _));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Changed on disk, or sealed by another key: no session — one is built again, as for a new contact.
            return Task.FromResult<byte[]?>(null);
        }
    }

    public Task SaveAsync(string peerUhid, byte[] blob, CancellationToken cancellationToken = default)
    {
        if (_sealed is null) File.WriteAllBytes(PlainPathFor(peerUhid), blob);
        else _sealed.Write(SealedPathFor(peerUhid), Pack(peerUhid, blob));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string peerUhid, CancellationToken cancellationToken = default)
    {
        var path = _sealed is null ? PlainPathFor(peerUhid) : SealedPathFor(peerUhid);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> ListPeersAsync(CancellationToken cancellationToken = default)
    {
        var peers = new List<string>();
        if (_sealed is null)
        {
            foreach (var f in Directory.EnumerateFiles(_dir, "*.sess"))
            {
                try { peers.Add(Encoding.UTF8.GetString(Convert.FromHexString(Path.GetFileNameWithoutExtension(f)))); }
                catch { /* skip a file whose name is not our hex encoding */ }
            }

            return Task.FromResult<IReadOnlyList<string>>(peers);
        }

        foreach (var f in Directory.EnumerateFiles(_dir, "*.sealed"))
        {
            try
            {
                if (Unpack(_sealed.Read(f), out var peer) is not null && peer is not null) peers.Add(peer);
            }
            catch { /* skip a file that does not open with this key */ }
        }

        return Task.FromResult<IReadOnlyList<string>>(peers);
    }

    // Sessions kept in the clear before the lock: each sealed under its keyed name, and the plain file overwritten.
    private void AdoptPlain(SealedFiles files)
    {
        foreach (var plain in Directory.EnumerateFiles(_dir, "*.sess").ToList())
        {
            try
            {
                var peer = Encoding.UTF8.GetString(Convert.FromHexString(Path.GetFileNameWithoutExtension(plain)));
                var blob = File.ReadAllBytes(plain);
                files.Write(SealedPathFor(peer), Pack(peer, blob));
                SealedFiles.Scrub(plain);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                // Left as it is; a session that cannot be moved is built again like a new contact's.
            }
        }
    }

    // The peer's address, then the session: [length of the address, 2 bytes][address][session].
    private static byte[] Pack(string peerUhid, byte[] blob)
    {
        var peer = Encoding.UTF8.GetBytes(peerUhid);
        var packed = new byte[2 + peer.Length + blob.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(packed, checked((ushort)peer.Length));
        peer.CopyTo(packed, 2);
        blob.CopyTo(packed, 2 + peer.Length);
        return packed;
    }

    private static byte[]? Unpack(byte[]? packed, out string? peerUhid)
    {
        peerUhid = null;
        if (packed is not { Length: >= 2 }) return null;
        var length = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(packed);
        if (packed.Length < 2 + length) return null;
        peerUhid = Encoding.UTF8.GetString(packed, 2, length);
        return packed[(2 + length)..];
    }
}
