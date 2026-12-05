// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AetherNet.Identity;
using AetherNet.Security.Backup;
using AetherNetNodeService.Ipc;
using AetherNetService;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// AetherNet's lock: AetherNetService works only on a device with a screen lock and opens nothing of itself until that
/// lock has been passed since it started. Access to the device is not the gate; access to AetherNet is — so a device
/// taken, or left unlocked, does not hand over the person's other nodes. These hold what opens it, what every call is
/// told while it is shut, and that what it guards is sealed under the key it opens.
/// </summary>
public sealed class NodeLockTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aether-lock-" + Guid.NewGuid().ToString("N"));

    public NodeLockTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    /// <summary>The device's side of the lock, told what to answer.</summary>
    private sealed class FakeSeal : INodeSeal
    {
        public LockState Next = LockState.Locked;
        public readonly byte[] Key = SealedFiles.NewKey();
        public byte[]? HandedOver;
        public int Forgotten;

        public LockState TryOpen(out byte[]? dataKey)
        {
            dataKey = Next == LockState.Open ? Key : null;
            return Next;
        }

        public void HandOver(byte[] dataKey) => HandedOver = dataKey;

        public void Forget()
        {
            Forgotten++;
            Next = LockState.Locked;
        }
    }

    // ── The lock ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Until_the_device_is_unlocked_every_call_is_told_AetherNet_is_locked()
    {
        var nodeLock = new NodeLock(new FakeSeal());

        Assert.False(nodeLock.TryOpen());
        var answer = nodeLock.Answer();

        Assert.Equal(AetherNodeErrorCode.NodeLocked, answer.Code);
        Assert.Equal(NodeLockWords.Locked, answer.Message);
        Assert.Equal(LockReason.Locked, NodeLockWords.ReasonOf(answer.Message));
    }

    [Fact]
    public void A_device_with_no_screen_lock_is_told_it_needs_one()
    {
        var nodeLock = new NodeLock(new FakeSeal { Next = LockState.NoScreenLock });

        nodeLock.TryOpen();

        Assert.Equal(NodeLockWords.NoScreenLock, nodeLock.Answer().Message);
        Assert.Equal(LockReason.NoScreenLock, NodeLockWords.ReasonOf(nodeLock.Answer().Message));
    }

    [Fact]
    public void A_key_the_device_destroyed_is_told_as_lost_so_the_words_can_bring_it_back()
    {
        var nodeLock = new NodeLock(new FakeSeal { Next = LockState.KeyLost });

        nodeLock.TryOpen();

        Assert.Equal(NodeLockWords.KeyLost, nodeLock.Answer().Message);
        Assert.Equal(LockReason.KeyLost, NodeLockWords.ReasonOf(nodeLock.Answer().Message));
    }

    [Fact]
    public void Nothing_sealed_can_be_reached_while_it_is_shut()
    {
        var nodeLock = new NodeLock(new FakeSeal());

        var refused = Assert.Throws<AetherNodeException>(() => nodeLock.Files);

        Assert.Equal(AetherNodeErrorCode.NodeLocked, refused.Code);
        Assert.False(nodeLock.Opened.IsCompleted);
    }

    [Fact]
    public async Task Unlocked_it_opens_once_and_stays_open()
    {
        var seal = new FakeSeal();
        var nodeLock = new NodeLock(seal);
        var seen = new List<LockState>();
        nodeLock.Changed += seen.Add;

        Assert.False(nodeLock.TryOpen());
        seal.Next = LockState.Open;
        Assert.True(nodeLock.TryOpen());
        seal.Next = LockState.Locked;   // asked again later, it does not shut
        Assert.True(nodeLock.TryOpen());

        Assert.Equal(LockState.Open, nodeLock.State);
        Assert.Equal([LockState.Open], seen);
        Assert.Same(nodeLock.Files, await nodeLock.Opened);
    }

    [Fact]
    public void A_restart_it_makes_itself_hands_the_open_key_over_and_a_shut_one_hands_nothing()
    {
        var seal = new FakeSeal();
        var nodeLock = new NodeLock(seal);

        nodeLock.HandOver();
        Assert.Null(seal.HandedOver);

        seal.Next = LockState.Open;
        nodeLock.TryOpen();
        nodeLock.HandOver();
        Assert.Equal(seal.Key, seal.HandedOver);
    }

    [Fact]
    public void Starting_again_is_only_for_a_lost_key()
    {
        var seal = new FakeSeal();
        var nodeLock = new NodeLock(seal);
        nodeLock.TryOpen();

        Assert.Throws<InvalidOperationException>(nodeLock.StartAgain);

        seal.Next = LockState.KeyLost;
        nodeLock.TryOpen();
        nodeLock.StartAgain();

        Assert.Equal(1, seal.Forgotten);
        Assert.Equal(LockState.Locked, nodeLock.State);
    }

    [Fact]
    public async Task While_shut_the_starting_node_says_locked_rather_than_still_starting()
    {
        var nodeLock = new NodeLock(new FakeSeal());
        nodeLock.TryOpen();
        var starting = new StartingNode();
        starting.WhileShut(nodeLock.Answer);

        var refused = await Assert.ThrowsAsync<AetherNodeException>(() => starting.GetTagAsync());

        Assert.Equal(AetherNodeErrorCode.NodeLocked, refused.Code);
        Assert.Equal(NodeLockWords.Locked, refused.Message);
    }

    // ── Sealed files ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_sealed_file_reads_back_and_on_disk_is_not_what_was_written()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var path = Path.Combine(_dir, "a.sealed");

        files.WriteText(path, "the routing key of somebody");

        Assert.Equal("the routing key of somebody", files.ReadText(path));
        Assert.DoesNotContain("somebody", Encoding.UTF8.GetString(File.ReadAllBytes(path)));
        Assert.True(SealedFiles.IsSealed(File.ReadAllBytes(path)));
    }

    [Fact]
    public void A_sealed_file_changed_on_disk_refuses_to_open()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var path = Path.Combine(_dir, "a.sealed");
        files.WriteText(path, "a session");
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);

        Assert.ThrowsAny<CryptographicException>(() => files.Read(path));
    }

    [Fact]
    public void A_sealed_file_put_in_the_place_of_another_refuses_to_open()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var one = Path.Combine(_dir, "one.sealed");
        var other = Path.Combine(_dir, "other.sealed");
        files.WriteText(one, "one contact's session");
        File.Copy(one, other);

        Assert.ThrowsAny<CryptographicException>(() => files.Read(other));
    }

    [Fact]
    public void A_sealed_file_does_not_open_with_another_key()
    {
        var path = Path.Combine(_dir, "a.sealed");
        new SealedFiles(SealedFiles.NewKey()).WriteText(path, "secret");

        Assert.ThrowsAny<CryptographicException>(() => new SealedFiles(SealedFiles.NewKey()).Read(path));
    }

    [Fact]
    public void A_plain_file_is_moved_in_sealed_and_the_plain_one_is_gone()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var plain = Path.Combine(_dir, "plain.json");
        var sealedPath = Path.Combine(_dir, "plain.sealed");
        File.WriteAllText(plain, "{\"k\":1}");

        var moved = files.Adopt(plain, sealedPath);

        Assert.Equal("{\"k\":1}", Encoding.UTF8.GetString(moved!));
        Assert.False(File.Exists(plain));
        Assert.Equal("{\"k\":1}", files.ReadText(sealedPath));
    }

    [Fact]
    public void A_name_made_for_a_contact_does_not_say_who_the_contact_is()
    {
        var key = SealedFiles.NewKey();
        var files = new SealedFiles(key);

        var name = files.NameFor("signal-session", "KXJB7-MN2P4");

        Assert.Equal(name, new SealedFiles(key).NameFor("signal-session", "KXJB7-MN2P4"));
        Assert.NotEqual(name, new SealedFiles(SealedFiles.NewKey()).NameFor("signal-session", "KXJB7-MN2P4"));
        Assert.DoesNotContain("KXJB7", name, StringComparison.OrdinalIgnoreCase);
    }

    // ── The identity ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_key_kept_in_the_clear_is_moved_in_sealed_and_keeps_the_same_identity()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var key = RandomNumberGenerator.GetBytes(32);
        var plain = Path.Combine(_dir, "aether-node.key");
        File.WriteAllBytes(plain, key);
        var store = new SealedNodeIdentityStore(_dir, () => files, "aether-node.key");

        Assert.True(store.Exists);
        Assert.Equal(key, store.Load());

        // In its place, one byte: no AetherNetService can read it as a key, so an older one cannot mint over it.
        Assert.Equal(1, new FileInfo(plain).Length);
        Assert.True(File.Exists(Path.Combine(_dir, "aether-node.sealed")));
        Assert.Equal(key, new SealedNodeIdentityStore(_dir, () => files, "aether-node.key").Load());
    }

    [Fact]
    public void A_device_with_no_identity_says_so_and_a_new_one_is_kept_sealed()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var store = new SealedNodeIdentityStore(_dir, () => files, "aether-node.key");

        Assert.False(store.Exists);
        Assert.Null(store.Load());

        var key = RandomNumberGenerator.GetBytes(32);
        store.Save(key);

        Assert.True(store.Exists);
        Assert.Equal(key, store.Load());
        Assert.Equal(1, new FileInfo(Path.Combine(_dir, "aether-node.key")).Length);
    }

    [Fact]
    public void A_sealed_identity_that_will_not_open_is_not_now_never_not_there()
    {
        // "Not there" would mint a replacement and change the device's address for good.
        var key = RandomNumberGenerator.GetBytes(32);
        new SealedNodeIdentityStore(_dir, () => new SealedFiles(SealedFiles.NewKey()), "aether-node.key").Save(key);
        var other = new SealedNodeIdentityStore(_dir, () => new SealedFiles(SealedFiles.NewKey()), "aether-node.key");

        Assert.True(other.Exists);
        Assert.Throws<NodeIdentityUnavailableException>(() => other.Load());
    }

    // ── Sessions and routing keys ─────────────────────────────────────────────────

    [Fact]
    public async Task Sessions_are_sealed_under_names_that_do_not_say_who_the_contact_is()
    {
        var files = new SealedFiles(SealedFiles.NewKey());
        var sessions = new FileSignalSessionStore(_dir, files);

        await sessions.SaveAsync("KXJB7-MN2P4", [1, 2, 3]);

        Assert.Equal([1, 2, 3], await sessions.LoadAsync("KXJB7-MN2P4"));
        Assert.Equal(["KXJB7-MN2P4"], await sessions.ListPeersAsync());
        var onDisk = Directory.GetFiles(Path.Combine(_dir, "sessions"));
        Assert.Single(onDisk);
        var hexOfPeer = Convert.ToHexString(Encoding.UTF8.GetBytes("KXJB7-MN2P4"));
        Assert.DoesNotContain(hexOfPeer, Path.GetFileName(onDisk[0]), StringComparison.OrdinalIgnoreCase);

        await sessions.DeleteAsync("KXJB7-MN2P4");
        Assert.Null(await sessions.LoadAsync("KXJB7-MN2P4"));
    }

    [Fact]
    public async Task Sessions_kept_in_the_clear_are_moved_in_sealed()
    {
        var plainStore = new FileSignalSessionStore(_dir);
        await plainStore.SaveAsync("9BWNJ-QPXG8", [9, 8, 7]);
        var files = new SealedFiles(SealedFiles.NewKey());

        var sessions = new FileSignalSessionStore(_dir, files);

        Assert.Equal([9, 8, 7], await sessions.LoadAsync("9BWNJ-QPXG8"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "sessions"), "*.sess"));
    }

    [Fact]
    public void Routing_keys_are_kept_sealed_and_those_kept_in_the_clear_are_moved_in()
    {
        var plain = new NodeMeshStore(_dir);
        plain.UpsertPeerRoutingKey("KXJB7-MN2P4", [4, 5, 6]);
        var files = new SealedFiles(SealedFiles.NewKey());

        var store = new NodeMeshStore(_dir, files);
        store.UpsertPeerRoutingKey("9BWNJ-QPXG8", [7]);

        Assert.False(File.Exists(Path.Combine(_dir, "aether-node-routing-keys.json")));
        var again = new NodeMeshStore(_dir, files).GetPeerRoutingKeys();
        Assert.Equal([4, 5, 6], again["KXJB7-MN2P4"]);
        Assert.Equal([7], again["9BWNJ-QPXG8"]);
        Assert.DoesNotContain("KXJB7", File.ReadAllText(Path.Combine(_dir, "aether-node-routing-keys.sealed")));
    }

    // ── The owner's confirmation ──────────────────────────────────────────────────

    [Fact]
    public void A_confirmation_is_for_one_thing_used_once_and_lasts_a_minute()
    {
        var now = DateTimeOffset.UtcNow;
        var confirmations = new OwnerConfirmations(() => now);

        confirmations.Confirmed(NodeLockWords.ShowRecoveryWords);
        Assert.False(confirmations.Take("something else"));
        Assert.True(confirmations.Take(NodeLockWords.ShowRecoveryWords));
        Assert.False(confirmations.Take(NodeLockWords.ShowRecoveryWords));

        confirmations.Confirmed(NodeLockWords.ShowRecoveryWords);
        now += OwnerConfirmations.Lasts + TimeSpan.FromSeconds(1);
        Assert.False(confirmations.Take(NodeLockWords.ShowRecoveryWords));
    }

    // ── A lost key ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task With_the_key_not_lost_there_is_nothing_to_restore()
    {
        var nodeLock = new NodeLock(new FakeSeal());
        nodeLock.TryOpen();

        await Assert.ThrowsAsync<AetherNodeException>(() =>
            LockedRequests.AnswerAsync(nodeLock, _dir, NodeOp.LockStartAgain, []));
    }

    [Fact]
    public async Task Mistyped_words_are_refused_and_nothing_is_thrown_away()
    {
        var seal = new FakeSeal { Next = LockState.KeyLost };
        var nodeLock = new NodeLock(seal);
        nodeLock.TryOpen();
        var sealedIdentity = Path.Combine(_dir, "aether-node.sealed");
        File.WriteAllBytes(sealedIdentity, [1, 2, 3]);

        await Assert.ThrowsAsync<AetherNodeException>(() =>
            LockedRequests.AnswerAsync(nodeLock, _dir, NodeOp.LockRestore, Words("not twenty four words at all")));

        Assert.Equal(LockState.KeyLost, nodeLock.State);
        Assert.Equal(0, seal.Forgotten);
        Assert.True(File.Exists(sealedIdentity));
    }

    [Fact]
    public async Task The_24_words_put_back_the_same_identity_once_the_device_is_unlocked()
    {
        var seed = RandomNumberGenerator.GetBytes(32);
        var expected = AetherNetTag.FromPublicKey(AetherNet.Security.Services.Ed25519SigningService.DerivePublicKey(seed));
        var seal = new FakeSeal { Next = LockState.KeyLost };
        var nodeLock = new NodeLock(seal);
        nodeLock.TryOpen();
        File.WriteAllBytes(Path.Combine(_dir, "aether-node.sealed"), [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(_dir, "sessions"));
        File.WriteAllBytes(Path.Combine(_dir, "sessions", "x.sealed"), [4]);

        var answer = await LockedRequests.AnswerAsync(nodeLock, _dir, NodeOp.LockRestore,
            Words("  " + Bip39Mnemonic.EntropyToMnemonic(seed).ToUpperInvariant() + " "));

        Assert.Equal(expected.Value, JsonDocument.Parse(answer).RootElement.GetProperty("tag").GetString());
        Assert.Equal(1, seal.Forgotten);
        Assert.False(File.Exists(Path.Combine(_dir, "aether-node.sealed")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir, "sessions")));
        Assert.Equal(Bip39Mnemonic.EntropyToMnemonic(seed), LockedRequests.TakeRestore());
        Assert.Null(LockedRequests.TakeRestore());
    }

    [Fact]
    public async Task Starting_again_throws_away_what_the_lost_key_sealed()
    {
        var seal = new FakeSeal { Next = LockState.KeyLost };
        var nodeLock = new NodeLock(seal);
        nodeLock.TryOpen();
        File.WriteAllBytes(Path.Combine(_dir, "quiet-help.sealed"), [1]);

        var answer = await LockedRequests.AnswerAsync(nodeLock, _dir, NodeOp.LockStartAgain, []);

        Assert.Empty(answer);
        Assert.Equal(1, seal.Forgotten);
        Assert.False(File.Exists(Path.Combine(_dir, "quiet-help.sealed")));
        Assert.Null(LockedRequests.TakeRestore());
    }

    [Fact]
    public async Task The_menu_answers_restore_and_start_again_while_locked()
    {
        var seal = new FakeSeal { Next = LockState.KeyLost };
        var nodeLock = new NodeLock(seal);
        nodeLock.TryOpen();
        Assert.True(NodeAnswers.Knows(NodeOp.LockRestore));
        Assert.True(NodeAnswers.Knows(NodeOp.LockStartAgain));

        var before = NodeAnswers.WhileLocked;
        NodeAnswers.WhileLocked = (op, argument) => LockedRequests.AnswerAsync(nodeLock, _dir, op, argument);
        try
        {
            await NodeAnswers.AnswerAsync(NodeOp.LockStartAgain, []);
        }
        finally
        {
            NodeAnswers.WhileLocked = before;
        }

        Assert.Equal(1, seal.Forgotten);
    }

    private static byte[] Words(string words) => JsonSerializer.SerializeToUtf8Bytes(new { words });
}
