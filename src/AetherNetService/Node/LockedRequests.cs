// SPDX-License-Identifier: MIT
using System.Text.Json;
using AetherNet.Identity;
using AetherNet.Security.Backup;
using AetherNet.Security.Services;
using AetherNetNodeService;
using AetherNetNodeService.Host;
using AetherNetNodeService.Ipc;

namespace AetherNetService;

/// <summary>
/// The two requests answered while AetherNet is locked, for a key the device destroyed when its screen lock was
/// removed: put this device's identity back from its 24 recovery words, or start again as a new AetherNet. Either way
/// what was sealed under the old key — the identity, the sessions, the routing keys, Quiet help's key — is unreadable now
/// and is removed, a new key is made behind the screen lock, and the node starts once the device is unlocked.
/// </summary>
internal static class LockedRequests
{
    private static readonly object Gate = new();
    private static string? _restore;

    /// <summary>The files sealed under the data key, by name, in AetherNetService's directory.</summary>
    internal static readonly string[] SealedFileNames =
    [
        "aether-node.sealed",
        "aether-node-routing-keys.sealed",
        "aether-node-flags.sealed",
        "quiet-help.sealed",
        AetherNetNodeService.Host.Devices.OwnDevices.FileName,
    ];

    /// <summary>The 24 words to put the identity back from, once the lock is open — taken once.</summary>
    public static string? TakeRestore()
    {
        lock (Gate)
        {
            var words = _restore;
            _restore = null;
            return words;
        }
    }

    /// <summary>Answer <see cref="NodeOp.LockRestore"/> or <see cref="NodeOp.LockStartAgain"/>.</summary>
    /// <exception cref="AetherNodeException">The key is not lost, or the words are not 24 good ones.</exception>
    /// <param name="alsoSealed">
    /// Files beside the data key that the device's lock sealed in its own way and that went with the key — on a computer,
    /// the identity Windows sealed for the person signed in.
    /// </param>
    public static Task<byte[]> AnswerAsync(NodeLock nodeLock, string directory, NodeOp op, byte[] argument, params string[] alsoSealed)
    {
        if (nodeLock.State != LockState.KeyLost)
            throw new AetherNodeException(AetherNodeErrorCode.Internal, "AetherNet's key is not lost, so there is nothing to restore or start again.");

        string? words = null;
        AetherNetTag? tag = null;
        if (op == NodeOp.LockRestore)
        {
            words = WordsIn(argument);
            byte[] seed;
            try
            {
                seed = Bip39Mnemonic.MnemonicToEntropy(words);
            }
            catch (FormatException)
            {
                throw new AetherNodeException(AetherNodeErrorCode.Internal, "Those are not 24 recovery words: check each word, and their order.");
            }

            if (seed.Length != 32)
                throw new AetherNodeException(AetherNodeErrorCode.Internal, "AetherNet's recovery words are 24 words.");
            tag = AetherNetTag.FromPublicKey(Ed25519SigningService.DerivePublicKey(seed));
        }

        Clear(directory, alsoSealed);
        nodeLock.StartAgain();
        lock (Gate) _restore = words;

        // Opens now if the device was unlocked a moment ago; else at its next unlock.
        nodeLock.TryOpen();
        return Task.FromResult(tag is { } restored
            ? JsonSerializer.SerializeToUtf8Bytes(new { tag = restored.Value })
            : Array.Empty<byte>());
    }

    /// <summary>Remove what was sealed under the destroyed key: nothing can open it now.</summary>
    internal static void Clear(string directory, params string[] alsoSealed)
    {
        foreach (var name in SealedFileNames.Concat(alsoSealed))
        {
            var path = Path.Combine(directory, name);
            try { if (File.Exists(path)) SealedFiles.Scrub(path); }
            catch (IOException) { }
        }

        var sessions = Path.Combine(directory, "sessions");
        if (System.IO.Directory.Exists(sessions))
        {
            foreach (var session in System.IO.Directory.EnumerateFiles(sessions, "*.sealed").ToList())
            {
                try { SealedFiles.Scrub(session); }
                catch (IOException) { }
            }
        }
    }

    private static string WordsIn(byte[] argument)
    {
        if (argument is { Length: > 0 })
        {
            using var json = JsonDocument.Parse(argument);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("words", out var words)
                && words.GetString() is { Length: > 0 } text)
            {
                return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            }
        }

        throw new AetherNodeException(AetherNodeErrorCode.Internal, "the request needs words");
    }
}
