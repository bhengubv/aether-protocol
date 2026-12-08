// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using AetherNet.Security.Models;
using AetherNet.Security.Services;

namespace AetherNetService;

/// <summary>
/// The node's Signal sessions, used by the node and by Aether's features alike, one contact at a time.
/// <list type="bullet">
/// <item>A contact's pre-key bundle reaches both through the one exchange, and both adopt it. Each would build a session
/// of its own, the second replacing the first, and whatever the contact sealed on the first would no longer open. Here
/// a bundle builds one session, and whoever comes second finds it built.</item>
/// <item>Two messages from one contact arrive together (chat's ping and the message itself) and are opened on two
/// threads. Each reads the session, moves it on and writes it back, and one undoes the other. Here sealing, opening,
/// building and dropping a contact's session take turns.</item>
/// </list>
/// </summary>
internal sealed class OneSessionPerContact(ISignalProtocolService inner) : ISignalProtocolService
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _turns = new(StringComparer.Ordinal);

    public async Task ProcessPreKeyBundleAsync(PreKeyBundle bundle, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);

        // Both are handed the bundle by one event, one after the other. Letting the first wait a moment before it
        // builds gives the second the chance to ask too, so both go on to what follows a new session.
        await Task.Yield();
        await InTurnAsync(bundle.Uhid, async () =>
        {
            if (!inner.HasSession(bundle.Uhid)) await inner.ProcessPreKeyBundleAsync(bundle, ct).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
    }

    public Task<EncryptedPayload> EncryptAsync(string peerUhid, byte[] plaintext, CancellationToken ct = default)
        => InTurnAsync(peerUhid, () => inner.EncryptAsync(peerUhid, plaintext, ct), ct);

    public Task<byte[]> DecryptAsync(string peerUhid, EncryptedPayload payload, CancellationToken ct = default)
        => InTurnAsync(peerUhid, () => inner.DecryptAsync(peerUhid, payload, ct), ct);

    public bool DropSession(string peerUhid)
    {
        if (string.IsNullOrEmpty(peerUhid)) return inner.DropSession(peerUhid);
        var turn = TurnOf(peerUhid);
        turn.Wait();
        try
        {
            return inner.DropSession(peerUhid);
        }
        finally
        {
            turn.Release();
        }
    }

    public bool HasSession(string peerUhid) => inner.HasSession(peerUhid);

    public Task<PreKeyBundle> GeneratePreKeyBundleAsync(string localUhid, CancellationToken ct = default)
        => inner.GeneratePreKeyBundleAsync(localUhid, ct);

    public Task<byte[]> SignDataAsync(byte[] data, CancellationToken ct = default) => inner.SignDataAsync(data, ct);

    public bool VerifySignature(byte[] publicKey, byte[] data, byte[] signature)
        => inner.VerifySignature(publicKey, data, signature);

    public byte[] DeriveEridRoutingKey() => inner.DeriveEridRoutingKey();

    private SemaphoreSlim TurnOf(string peer) => _turns.GetOrAdd(peer, _ => new SemaphoreSlim(1, 1));

    private async Task<T> InTurnAsync<T>(string peer, Func<Task<T>> work, CancellationToken ct)
    {
        // No contact, nothing to take turns over: the session code says what is wrong with the call.
        if (string.IsNullOrEmpty(peer)) return await work().ConfigureAwait(false);

        var turn = TurnOf(peer);
        await turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            turn.Release();
        }
    }
}
