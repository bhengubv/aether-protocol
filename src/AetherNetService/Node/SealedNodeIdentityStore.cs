// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using AetherNet.Identity;
using AetherNetNodeService.Host;

namespace AetherNetService;

/// <summary>
/// The device's one private key, sealed with AetherNetService's data key (<see cref="SealedFiles"/>), which only the
/// device's own lock opens. Minted once and read back on every start, so the device keeps the same AetherTag.
/// </summary>
/// <remarks>
/// <para>
/// A key kept in the clear by an AetherNetService from before the lock is moved in on the first start: sealed, read back
/// to be sure, and the plain file overwritten. In its place is left one byte — a key no AetherNetService can read — so
/// an older AetherNetService installed over this one fails to start rather than minting a new identity over the sealed
/// one, which would change the device's address for good.
/// </para>
/// <para>
/// A sealed key that is there and does not open is "not now", never "not there": that would mint a replacement.
/// </para>
/// </remarks>
internal sealed class SealedNodeIdentityStore : INodeIdentityStore
{
    /// <summary>The length of an Ed25519 private key as AetherNetService has always kept it.</summary>
    private const int KeyLength = 32;

    private readonly Func<SealedFiles> _files;
    private readonly string _sealedPath;
    private readonly string? _plainPath;

    /// <param name="directory">Where AetherNetService keeps the identity.</param>
    /// <param name="files">The sealed files, once the lock is open.</param>
    /// <param name="plainFileName">The file a key was kept in, in the clear, before the lock; null where there was none.</param>
    public SealedNodeIdentityStore(string directory, Func<SealedFiles> files, string? plainFileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _sealedPath = Path.Combine(directory, "aether-node.sealed");
        _plainPath = plainFileName is null ? null : Path.Combine(directory, plainFileName);
    }

    public bool Exists => File.Exists(_sealedPath) || PlainKeyIsThere();

    public byte[]? Load()
    {
        var files = _files();
        if (File.Exists(_sealedPath))
        {
            try
            {
                return files.Read(_sealedPath);
            }
            catch (CryptographicException ex)
            {
                throw new NodeIdentityUnavailableException("AetherNetService's identity is here but does not open with this device's key.", ex);
            }
        }

        if (!PlainKeyIsThere()) return null;

        // Moved in from the clear: sealed, read back, the plain file overwritten — and one byte left in its place.
        var key = files.Adopt(_plainPath!, _sealedPath);
        File.WriteAllBytes(_plainPath!, [0]);
        return key;
    }

    public void Save(byte[] privateKey)
    {
        ArgumentNullException.ThrowIfNull(privateKey);
        _files().Write(_sealedPath, privateKey);
        if (_plainPath is not null && !File.Exists(_plainPath)) File.WriteAllBytes(_plainPath, [0]);
    }

    // A key in the clear from before the lock: exactly the length one is. The one byte left in its place is not one.
    private bool PlainKeyIsThere() => _plainPath is not null && File.Exists(_plainPath) && new FileInfo(_plainPath).Length == KeyLength;
}
