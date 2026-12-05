// SPDX-License-Identifier: MIT
using Android.App;
using Android.Content;
using Android.OS;
using Android.Security.Keystore;
using AetherNetNodeService.Host;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace AetherNetService;

/// <summary>
/// The phone's side of AetherNetService's lock. AetherNetService's data key is sealed by a key in the phone's secure
/// hardware that the phone lets AetherNetService use only for two minutes after the screen lock was passed — the phone
/// unlocked with its PIN, pattern, password or a strong fingerprint or face, or the phone's own prompt confirmed. The key
/// never leaves the hardware, and nothing in AetherNetService can make it work without that unlock.
/// </summary>
/// <remarks>
/// <para>
/// So AetherNetService works only on a phone with a screen lock: without one the phone will not make such a key at all.
/// And if the screen lock is removed, the phone destroys the key — what it sealed cannot be opened again on this phone,
/// and the 24 recovery words are what bring the identity back.
/// </para>
/// <para>
/// The data key is opened once, as AetherNetService starts, and held in memory while it runs: the radios carry traffic
/// with the screen off, and the key cannot ask for the screen lock each time. A restart AetherNetService makes itself (a
/// radio switched) hands it to the next process through a key that lasts a minute, so the person is not asked again
/// for a switch they just made.
/// </para>
/// </remarks>
internal sealed class AndroidNodeSeal : INodeSeal
{
    private const string AndroidKeyStore = "AndroidKeyStore";
    private const string LockAlias = "aether.node.lock.v1";
    private const string HandoverAlias = "aether.node.handover.v1";
    private const string Transformation = "AES/GCM/NoPadding";
    private const int TagBits = 128;
    private const int NonceLength = 12;

    /// <summary>How long after the screen lock was passed the phone lets the key be used.</summary>
    internal const int UnlockWindowSeconds = 120;

    /// <summary>How long a key handed over to the next process lasts.</summary>
    private static readonly TimeSpan HandoverLasts = TimeSpan.FromMinutes(1);

    private readonly string _wrappedPath;
    private readonly string _handoverPath;
    private readonly Action<string>? _log;

    /// <param name="directory">AetherNetService's own directory.</param>
    /// <param name="log">Where it says what happened.</param>
    public AndroidNodeSeal(string directory, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        _wrappedPath = Path.Combine(directory, "aether-node.lock");
        _handoverPath = Path.Combine(directory, "aether-node.handover");
        _log = log;
    }

    /// <summary>Whether the phone has a screen lock: a PIN, pattern, password, fingerprint or face.</summary>
    public static bool Secured
        => global::Android.App.Application.Context.GetSystemService(Context.KeyguardService) is KeyguardManager { IsDeviceSecure: true };

    public LockState TryOpen(out byte[]? dataKey)
    {
        dataKey = null;
        if (!Secured) return LockState.NoScreenLock;

        // A key handed over by this service's own restart, a moment ago: no unlock needed for that one.
        if (TakeHandover() is { } handed)
        {
            dataKey = handed;
            return LockState.Open;
        }

        try
        {
            var key = LockKey();
            if (File.Exists(_wrappedPath))
            {
                dataKey = Unwrap(key, File.ReadAllBytes(_wrappedPath));
            }
            else
            {
                var fresh = SealedFiles.NewKey();
                var temp = _wrappedPath + ".tmp";
                File.WriteAllBytes(temp, Wrap(key, fresh));
                File.Move(temp, _wrappedPath, overwrite: true);
                dataKey = fresh;
                _log?.Invoke("a new data key was made and sealed by this phone's secure hardware");
            }

            return LockState.Open;
        }
        catch (UserNotAuthenticatedException)
        {
            return LockState.Locked;
        }
        catch (KeyPermanentlyInvalidatedException ex)
        {
            _log?.Invoke($"the phone destroyed AetherNet's key (its screen lock was removed): {ex.Message}");
            return LockState.KeyLost;
        }
        catch (AEADBadTagException ex)
        {
            // The sealed data key does not open with the phone's key: sealed by one since destroyed and made again.
            _log?.Invoke($"AetherNet's sealed key does not open with this phone's key: {ex.Message}");
            return LockState.KeyLost;
        }
        catch (IOException ex)
        {
            _log?.Invoke($"AetherNet's sealed key is damaged: {ex.Message}");
            return LockState.KeyLost;
        }
        catch (Java.Lang.Exception ex) when (!Secured)
        {
            // The phone would not make a key that needs the screen lock: it has none that counts.
            _log?.Invoke($"the phone would not make a key behind its screen lock: {ex.Message}");
            return LockState.NoScreenLock;
        }
        catch (Java.Lang.Exception ex)
        {
            // Not a refusal the phone names (some phones say only "invalid key" for a locked one): asked again at the
            // next unlock rather than given up on.
            _log?.Invoke($"the phone would not open AetherNet's key yet: {ex.GetType().Name}: {ex.Message}");
            return LockState.Locked;
        }
    }

    public void HandOver(byte[] dataKey)
    {
        try
        {
            var store = Store();
            if (store.ContainsAlias(HandoverAlias)) store.DeleteEntry(HandoverAlias);

            var ends = new Java.Util.Date(Java.Lang.JavaSystem.CurrentTimeMillis() + (long)HandoverLasts.TotalMilliseconds);
            var spec = new KeyGenParameterSpec.Builder(HandoverAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
                .SetBlockModes(KeyProperties.BlockModeGcm!)!
                .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone!)!
                .SetKeySize(256)!
                .SetKeyValidityEnd(ends)!
                .Build();
            var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes!, AndroidKeyStore)!;
            generator.Init(spec);
            var key = generator.GenerateKey()!;

            var stamp = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var temp = _handoverPath + ".tmp";
            File.WriteAllBytes(temp, Wrap(key, [.. stamp, .. dataKey]));
            File.Move(temp, _handoverPath, overwrite: true);
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or IOException)
        {
            // Not handed over: the next process asks for the screen lock, as after any other restart.
            _log?.Invoke($"the data key was not handed to the next process: {ex.Message}");
        }
    }

    public void Forget()
    {
        try
        {
            var store = Store();
            if (store.ContainsAlias(LockAlias)) store.DeleteEntry(LockAlias);
        }
        catch (Java.Lang.Exception ex)
        {
            _log?.Invoke($"the destroyed key could not be removed: {ex.Message}");
        }

        if (File.Exists(_wrappedPath)) SealedFiles.Scrub(_wrappedPath);
    }

    // The key behind the screen lock, made the first time: usable for two minutes after the lock is passed, by the
    // screen lock itself or a strong fingerprint or face — the ones the phone vouches for in its secure hardware.
    private static IKey LockKey()
    {
        var store = Store();
        if (store.GetKey(LockAlias, null) is { } existing) return existing;

        var builder = new KeyGenParameterSpec.Builder(LockAlias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt)
            .SetBlockModes(KeyProperties.BlockModeGcm!)!
            .SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone!)!
            .SetKeySize(256)!
            .SetUserAuthenticationRequired(true)!
            .SetInvalidatedByBiometricEnrollment(false)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            builder.SetUserAuthenticationParameters(UnlockWindowSeconds, (int)(KeyPropertiesAuthType.BiometricStrong | KeyPropertiesAuthType.DeviceCredential));
        else
#pragma warning disable CA1422 // Android 7 to 10 have only this: the screen lock or a fingerprint within the window
            builder.SetUserAuthenticationValidityDurationSeconds(UnlockWindowSeconds);
#pragma warning restore CA1422

        var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes!, AndroidKeyStore)!;
        generator.Init(builder.Build());
        return generator.GenerateKey()!;
    }

    // A key handed over by the last process, if there is one and it is fresh: taken once, then gone.
    private byte[]? TakeHandover()
    {
        if (!File.Exists(_handoverPath)) return null;
        try
        {
            var blob = File.ReadAllBytes(_handoverPath);
            var store = Store();
            if (store.GetKey(HandoverAlias, null) is not { } key) return null;
            var opened = Unwrap(key, blob);
            var stamp = DateTimeOffset.FromUnixTimeMilliseconds(BitConverter.ToInt64(opened, 0));
            var age = DateTimeOffset.UtcNow - stamp;
            if (age < TimeSpan.Zero || age > HandoverLasts || opened.Length != 8 + SealedFiles.KeyLength) return null;
            _log?.Invoke($"the data key was handed over by this service's own restart, {age.TotalSeconds:0} s ago");
            return opened[8..];
        }
        catch (Exception ex) when (ex is Java.Lang.Exception or IOException or ArgumentException)
        {
            _log?.Invoke($"a handed-over key did not open: {ex.Message}");
            return null;
        }
        finally
        {
            try { SealedFiles.Scrub(_handoverPath); } catch (IOException) { }
            try { var store = Store(); if (store.ContainsAlias(HandoverAlias)) store.DeleteEntry(HandoverAlias); }
            catch (Java.Lang.Exception) { }
        }
    }

    private static KeyStore Store()
    {
        var store = KeyStore.GetInstance(AndroidKeyStore)!;
        store.Load(null);
        return store;
    }

    private static byte[] Wrap(IKey key, byte[] plain)
    {
        using var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(Javax.Crypto.CipherMode.EncryptMode, key);
        var nonce = cipher.GetIV() ?? throw new InvalidOperationException("The phone gave no nonce.");
        var sealedBytes = cipher.DoFinal(plain) ?? throw new InvalidOperationException("The phone sealed nothing.");
        return [.. nonce, .. sealedBytes];
    }

    private static byte[] Unwrap(IKey key, byte[] blob)
    {
        if (blob.Length <= NonceLength) throw new IOException("The sealed key is cut short.");
        using var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(Javax.Crypto.CipherMode.DecryptMode, key, new GCMParameterSpec(TagBits, blob[..NonceLength]));
        return cipher.DoFinal(blob[NonceLength..]) ?? throw new IOException("The sealed key opened to nothing.");
    }
}
