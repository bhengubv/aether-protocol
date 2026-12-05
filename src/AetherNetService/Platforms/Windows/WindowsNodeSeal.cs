// SPDX-License-Identifier: MIT
using System.Security.Cryptography;
using AetherNetNodeService.Host;
using Windows.Security.Credentials.UI;

namespace AetherNetService;

/// <summary>
/// The computer's side of AetherNetService's lock. Windows seals the data key for the person signed in (DPAPI), so the
/// sign-in is the check: copied off the disk, the key opens for nobody. And AetherNetService works only where that
/// sign-in asks for something — Windows Hello: a PIN, a face or a fingerprint — the computer's screen lock.
/// </summary>
/// <remarks>
/// Windows Hello is what is asked for rather than "a password" because Windows cannot say whether a password is empty
/// without trying one, and a wrong try counts toward locking the account. A computer without Hello is told to set it
/// up, and is asked again every twenty seconds.
/// </remarks>
internal sealed class WindowsNodeSeal : INodeSeal
{
    /// <summary>Ties the sealed key to this use, so nothing else sealed for the same person opens as it.</summary>
    private static readonly byte[] Purpose = "AetherNetService data key"u8.ToArray();

    private readonly string _wrappedPath;
    private readonly Action<string>? _log;

    public WindowsNodeSeal(string directory, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory.CreateDirectory(directory);
        _wrappedPath = Path.Combine(directory, "aether-node.lock");
        _log = log;
    }

    /// <summary>Whether the person signed in has Windows Hello: a PIN, a face or a fingerprint.</summary>
    public static bool Secured
    {
        get
        {
            try
            {
                var availability = UserConsentVerifier.CheckAvailabilityAsync().AsTask().GetAwaiter().GetResult();
                return availability == UserConsentVerifierAvailability.Available;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public LockState TryOpen(out byte[]? dataKey)
    {
        dataKey = null;
        if (!Secured) return LockState.NoScreenLock;

        try
        {
            if (File.Exists(_wrappedPath))
            {
                dataKey = ProtectedData.Unprotect(File.ReadAllBytes(_wrappedPath), Purpose, DataProtectionScope.CurrentUser);
                return dataKey.Length == SealedFiles.KeyLength ? LockState.Open : LockState.KeyLost;
            }

            var fresh = SealedFiles.NewKey();
            var temp = _wrappedPath + ".tmp";
            File.WriteAllBytes(temp, ProtectedData.Protect(fresh, Purpose, DataProtectionScope.CurrentUser));
            File.Move(temp, _wrappedPath, overwrite: true);
            dataKey = fresh;
            _log?.Invoke("a new data key was made and sealed by Windows for the person signed in");
            return LockState.Open;
        }
        catch (CryptographicException ex)
        {
            // Windows will not open it for this person any more (their password was reset by somebody else, say).
            _log?.Invoke($"Windows will not open AetherNet's data key: {ex.Message}");
            return LockState.KeyLost;
        }
    }

    // Windows opens the key for the person signed in without asking, so a restart needs nothing handed over.
    public void HandOver(byte[] dataKey)
    {
    }

    public void Forget()
    {
        if (File.Exists(_wrappedPath)) SealedFiles.Scrub(_wrappedPath);
    }
}
