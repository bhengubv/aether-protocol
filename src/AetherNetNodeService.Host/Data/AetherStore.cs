// SPDX-License-Identifier: MIT

using AetherNet.Browser;
using Microsoft.Data.Sqlite;
using AetherNet.Mesh;

namespace AetherNetNodeService.Host.Data;

/// <summary>Someone this device knows, and how the relationship stands.</summary>
/// <param name="Tag">Their AetherTag — the primary key; this is who they are.</param>
/// <param name="DisplayName">A local nickname. Yours to set; never sent anywhere.</param>
/// <param name="PublicKey">Their Ed25519 public key, verified to match <paramref name="Tag"/>.</param>
/// <param name="AddedByMe">You have added them.</param>
/// <param name="AddedByThem">They have added you.</param>
/// <param name="AddedVia">How the tag arrived: qr · typed · radio · invite.</param>
/// <summary>
/// A call that happened — placed or received, answered or not.
///
/// <para>
/// <see cref="ConnectedMs"/> is 0 when the call never connected, and that is exactly what makes it
/// missed. There is no separate flag, because a flag is one more thing that can disagree with
/// reality.
/// </para>
/// </summary>
public sealed record CallRecord(
    string Id,
    string PeerTag,
    bool Outgoing,
    long StartedMs,
    long ConnectedMs,
    long EndedMs,
    string Reason,
    string? EndedBy = null,
    string? Why = null)
{
    /// <summary>The person on this phone ended it.</summary>
    public const string ByMe = "me";

    /// <summary>The other person ended it: hung up, declined, or left without a word.</summary>
    public const string ByThem = "them";

    /// <summary>Nobody did: it rang out.</summary>
    public const string ByNobody = "nobody";

    /// <summary>
    /// They rang, and nobody picked up. A call this phone declined is not missed: it was seen and turned down, and
    /// counting it beside the ones nobody saw put "Missed · you declined" in the list (2026-12-10).
    /// </summary>
    public bool Missed => !Outgoing && ConnectedMs == 0 && !Declined;

    /// <summary>Turned down before it connected, on either phone: the one that declined, and the one that was.</summary>
    public bool Declined => ConnectedMs == 0 && Reason == "Declined";

    /// <summary>It was answered, so there is a duration worth showing.</summary>
    public bool Connected => ConnectedMs > 0;

    /// <summary>How long the two of them actually talked, or null if they never did.</summary>
    public TimeSpan? Duration => ConnectedMs > 0 && EndedMs >= ConnectedMs
        ? TimeSpan.FromMilliseconds(EndedMs - ConnectedMs)
        : null;

    /// <summary>When it started, as a local time for showing.</summary>
    public DateTimeOffset StartedAt => DateTimeOffset.FromUnixTimeMilliseconds(StartedMs).ToLocalTime();
}

public sealed record ContactRecord(
    string Tag,
    string DisplayName,
    byte[]? PublicKey,
    bool AddedByMe,
    bool AddedByThem,
    string AddedVia,
    long FirstSeenMs,
    long LastSeenMs)
{
    /// <summary>Both sides have added each other — the BBM handshake is complete.</summary>
    public bool IsMutual => AddedByMe && AddedByThem;

    /// <summary>They added you and are waiting on you.</summary>
    public bool IsIncoming => AddedByThem && !AddedByMe;

    /// <summary>You added them and are waiting on them.</summary>
    public bool IsPending => AddedByMe && !AddedByThem;
}

/// <summary>
/// This device's own account — the local profile the person presents as.
///
/// <para>
/// Local-first: the display name and avatar are yours to set and are never broadcast; the AetherTag
/// stays the identity. Persisted on the single identity row so a name set once survives a relaunch —
/// the profile used to be a hard-coded "You" held only in the page.
/// </para>
/// </summary>
/// <param name="DisplayName">What you call yourself here. Empty means you have not set one.</param>
/// <param name="Avatar">A one-glyph avatar (an initial or emoji); empty derives from the name/tag.</param>
/// <param name="RecoveryBackedUpMs">When you last confirmed your recovery phrase is written down; 0 = never.</param>
public sealed record Account(string DisplayName, string Avatar, long RecoveryBackedUpMs)
{
    /// <summary>You have confirmed your recovery phrase is safe somewhere off this device.</summary>
    public bool RecoveryBackedUp => RecoveryBackedUpMs > 0;
}

/// <summary>
/// A group conversation: a chat with more than one person in it.
/// </summary>
/// <param name="Id">
/// The group's own id, which takes the place of a person's tag everywhere a conversation is named.
/// It is generated once by whoever creates the group and never changes, so every member agrees on
/// which conversation a message belongs to without anyone coordinating.
/// </param>
/// <param name="AdminTag">Whoever created it — the one who may rename it and add or remove people.</param>
public sealed record GroupRecord(string Id, string Name, string AdminTag, long CreatedMs);

/// <summary>One message in a conversation, as this device stored it.</summary>
/// <param name="PeerTag">The other person's AetherTag — the conversation this belongs to.</param>
/// <param name="Body">The plaintext. It is only ever plaintext here, on your own device.</param>
/// <param name="Mine">You wrote it.</param>
/// <param name="State">pending · sent · delivered · failed · received.</param>
/// <param name="SenderTag">
/// Who wrote it. In a one-to-one chat this is the same as <paramref name="PeerTag"/> and carries no
/// extra information, but in a group the thread is the group and the author is someone in it — so
/// the author has to be stored separately or a group conversation cannot say who is speaking.
/// </param>
/// <param name="EphemeralKind">
/// 0 = an ordinary, permanent message. 1 = view once, 2 = view twice, 3 = view within a timeout. This
/// rides the wire so the RECEIVER can enforce it; the three counting/timing fields below are local to
/// each phone and never travel.
/// </param>
/// <param name="EphemeralWindowMs">For a timeout message (kind 3), how long the window is once opened — ≤5 min. Rides the wire.</param>
/// <param name="EphemeralViews">How many times THIS phone has opened it. Local; never sent.</param>
/// <param name="EphemeralStartedMs">When the timeout clock started (first open); 0 = not yet opened. Local.</param>
/// <param name="EphemeralSpent">It has been used up — the content is gone and only a tombstone remains. Local.</param>
public sealed record ChatMessage(
    string Id, string PeerTag, string Body, bool Mine, string State, long SentMs, string? SenderTag = null,
    string? AttachmentHash = null, string? AttachmentType = null, long AttachmentBytes = 0,
    int EphemeralKind = 0, long EphemeralWindowMs = 0,
    int EphemeralViews = 0, long EphemeralStartedMs = 0, bool EphemeralSpent = false)
{
    /// <summary>The ephemeral modes, as they ride the wire.</summary>
    public const int EphNone = 0, EphOnce = 1, EphTwice = 2, EphTimeout = 3;

    /// <summary>The longest a timeout window may be — five minutes, as the feature promises.</summary>
    public const long EphemeralMaxWindowMs = 5 * 60 * 1000;
    /// <summary>
    /// This message carries something other than words — a voice note, a video note, a picture.
    ///
    /// <para>
    /// The bytes are NOT in the message. <see cref="AttachmentHash"/> names them in the content store,
    /// exactly as a card names its assets: content-addressed, never by URL. That is what lets the
    /// bubble draw a player before a single byte has arrived, and what lets a half-finished transfer
    /// pick up where it left off instead of starting again — which matters far more here than it does
    /// for a live call, because a note has all the time in the world.
    /// </para>
    /// </summary>
    public bool HasAttachment => !string.IsNullOrEmpty(AttachmentHash);

    /// <summary>Somebody talking — in whichever container this phone could write.</summary>
    public bool IsVoiceNote => AttachmentType is VoiceNote or VoiceNoteAac;

    /// <summary>Somebody talking, with a picture.</summary>
    public bool IsVideoNote => AttachmentType == VideoNote;

    /// <summary>A picture someone shared — shown right there in the thread, not as a thing to open.</summary>
    public bool IsPhoto => AttachmentType is { Length: > 0 } t
        && t.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Anything else someone shared — a document, a zip, a song. Shown as something to open or save,
    /// because the phone has no way to know how to draw it.
    /// </summary>
    public bool IsFile => HasAttachment && !IsVoiceNote && !IsVideoNote && !IsPhoto;

    // ── Ephemeral ────────────────────────────────────────────────────────────────

    /// <summary>This message is meant to be seen and then gone — view-once, view-twice, or timed.</summary>
    public bool IsEphemeral => EphemeralKind != EphNone;

    /// <summary>How many opens are allowed before it burns — for the counted modes. 0 means "no count, a clock governs it" (timeout).</summary>
    public int EphemeralViewLimit => EphemeralKind switch { EphOnce => 1, EphTwice => 2, _ => 0 };

    /// <summary>Opens still left on a counted message (once/twice); never negative.</summary>
    public int EphemeralViewsLeft => EphemeralViewLimit == 0 ? 0 : Math.Max(0, EphemeralViewLimit - EphemeralViews);

    /// <summary>A timeout message whose clock has started — the window is counting down.</summary>
    public bool EphemeralTimerRunning => EphemeralKind == EphTimeout && EphemeralStartedMs > 0 && !EphemeralSpent;

    /// <summary>When a running timeout window ends, in unix ms; 0 if not applicable.</summary>
    public long EphemeralExpiresAtMs => EphemeralTimerRunning ? EphemeralStartedMs + EphemeralWindowMs : 0;

    /// <summary>What to call this mode, in words a person uses.</summary>
    public string EphemeralLabel => EphemeralKind switch
    {
        EphOnce => "View once",
        EphTwice => "View twice",
        EphTimeout => (EphemeralWindowMs / 60000) is var m && m >= 1
            ? m + (m == 1 ? " min" : " mins")
            : Math.Max(1, EphemeralWindowMs / 1000) + "s",
        _ => "",
    };

    /// <summary>
    /// A recorded clip of someone talking.
    ///
    /// <para>
    /// <c>audio/ogg</c>, not <c>audio/opus</c>. Opus is the codec; Ogg is the container the recorder
    /// actually writes, and the container is what a player is handed. Chrome rejects
    /// <c>audio/opus</c> outright — the note transferred, verified and acknowledged, and then sat in
    /// the conversation as a player reading "0:00 / 0:00" with nothing to play. Watched on merlin
    /// 2026-08-20 with 91 KB of perfectly good audio behind it.
    /// </para>
    /// </summary>
    public const string VoiceNote = "audio/ogg";

    /// <summary>
    /// The same thing on a phone too old to write Opus into a container.
    ///
    /// <para>
    /// Android only gained an Ogg/Opus recorder at API 29. This app runs from 24, so older handsets
    /// record AAC in an MP4 container instead. Both are notes and both play; they are kept apart here
    /// because the extension has to match the bytes or the platform's own player refuses to open them.
    /// </para>
    /// </summary>
    public const string VoiceNoteAac = "audio/mp4";

    /// <summary>A short recorded clip with a picture.</summary>
    public const string VideoNote = "video/mp4";

    /// <summary>Still on this phone — no secure session yet, so it has not gone out.</summary>
    public const string Pending = "pending";

    /// <summary>Handed to the radio. Says nothing about whether the other phone got it.</summary>
    public const string Sent = "sent";

    /// <summary>The other phone confirmed it. This is the only state that means "they have it".</summary>
    public const string Delivered = "delivered";

    /// <summary>Went out but was never confirmed — treat it as lost, and retry when we can.</summary>
    public const string Failed = "failed";

    public const string Received = "received";
}

/// <summary>
/// This device's own database — identity, the people it knows, and app settings. Everything here is
/// local and stays local: there is no server copy and no central directory, so the address book is
/// yours in the same sense the keys are (see IDENTITY_AND_DATA_SOVEREIGNTY — "no central list"
/// governs the network, not your own phone).
///
/// Same shape as <c>AetherNet.Map.Sqlite</c> / <c>AetherNet.Content.Sqlite</c>: one long-lived
/// connection behind a lock, WAL, busy-timeout — reliable single-writer on-device use.
/// </summary>
public sealed class AetherStore : IDisposable, IPeerRoutingKeyStore, IProxyDirectoryStore
{
    private readonly SqliteConnection _conn;
    private readonly object _gate = new();

    public AetherStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(databasePath);
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA busy_timeout=5000;");
        Exec("PRAGMA synchronous=NORMAL;");
        EnsureSchema();
    }

    /// <summary>A private in-memory database — for tests.</summary>
    public static AetherStore InMemory() => new(":memory:");

    private void EnsureSchema()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS identity (
                id          INTEGER PRIMARY KEY CHECK (id = 1),
                tag         TEXT NOT NULL,
                public_key  BLOB NOT NULL,
                created_ms  INTEGER NOT NULL
            );
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS contacts (
                tag            TEXT PRIMARY KEY NOT NULL,
                display_name   TEXT NOT NULL DEFAULT '',
                public_key     BLOB,
                added_by_me    INTEGER NOT NULL DEFAULT 0,
                added_by_them  INTEGER NOT NULL DEFAULT 0,
                added_via      TEXT NOT NULL DEFAULT 'typed',
                first_seen_ms  INTEGER NOT NULL,
                last_seen_ms   INTEGER NOT NULL
            );
            """);
        Exec("""
            -- A contact's SECRET routing key, learned inside an established session and never on the
            -- wire. Holding it is what lets this phone recognise that contact behind a rotating
            -- address — and not holding one is what makes everybody else a stranger.
            --
            -- Deliberately not a column on `contacts`: a contact you have added is not the same thing
            -- as a contact who has let you recognise them, and collapsing the two would make an
            -- un-exchanged contact look recognisable.
            CREATE TABLE IF NOT EXISTS peer_routing_keys (
                tag         TEXT PRIMARY KEY NOT NULL,
                routing_key BLOB NOT NULL,
                learned_ms  INTEGER NOT NULL
            );

            -- Cards this phone HOLDS: written by other people, kept here, and re-served.
            --
            -- Not a cache. A card is a portable object — the whole point is that it survives its
            -- author being gone, unreachable or asleep, so it has to survive this app restarting
            -- first. It lived in memory before, which meant "held offline forever" lasted until the
            -- next launch.
            --
            -- Everything needed to answer for it on somebody else's behalf is here: the author's key,
            -- their version, their signature over the binding, and the descriptor the bytes verify
            -- against. A third phone that never met the author checks the signature against the key
            -- and the chunks against the descriptor — so passing a card on proves nothing about the
            -- holder and everything about the author, which is what makes it safe to pass on.
            CREATE TABLE IF NOT EXISTS held_cards (
                address      TEXT PRIMARY KEY NOT NULL,
                author_tag   TEXT NOT NULL,
                author_key   BLOB NOT NULL,
                name         TEXT NOT NULL,
                title        TEXT NOT NULL DEFAULT '',
                version      INTEGER NOT NULL,
                root_hash    TEXT NOT NULL,
                signature    BLOB NOT NULL,
                descriptor   TEXT NOT NULL,
                got_ms       INTEGER NOT NULL,
                got_from     TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS settings (
                key   TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            );
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS messages (
                id        TEXT PRIMARY KEY NOT NULL,
                peer_tag  TEXT NOT NULL,
                body      TEXT NOT NULL,
                mine      INTEGER NOT NULL,
                state     TEXT NOT NULL,
                sent_ms   INTEGER NOT NULL
            );
            """);
        // A group is a chat. It gets its own identity and membership, but its messages live in the
        // same table as everything else, keyed by the group's id where a one-to-one chat uses the
        // other person's tag — so the chat list, the conversation screen and delivery receipts all
        // work on a group without knowing it is one.
        Exec("""
            CREATE TABLE IF NOT EXISTS groups (
                id         TEXT PRIMARY KEY NOT NULL,
                name       TEXT NOT NULL,
                admin_tag  TEXT NOT NULL,
                created_ms INTEGER NOT NULL
            );
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS group_members (
                group_id TEXT NOT NULL,
                tag      TEXT NOT NULL,
                added_ms INTEGER NOT NULL,
                PRIMARY KEY (group_id, tag)
            );
            """);
        // Receipts this phone owes and could not send. A receipt only travels inside a secure session,
        // so a message can arrive during a session rebuild, be read and saved, and have no way to be
        // confirmed at that moment. Forgetting it strands the sender on a failure for a message that is
        // sitting on this phone — and the message will not arrive again to prompt a second attempt.
        Exec("""
            CREATE TABLE IF NOT EXISTS owed_receipts (
                message_id TEXT PRIMARY KEY NOT NULL,
                peer_tag   TEXT NOT NULL,
                owed_ms    INTEGER NOT NULL
            );
            """);
        AddColumnIfMissing("messages", "sender_tag", "TEXT");

        // A message can carry content as well as words. Added as columns rather than a new table
        // because a message has at most one attachment and a join would buy nothing.
        AddColumnIfMissing("messages", "att_hash", "TEXT");
        AddColumnIfMissing("messages", "att_type", "TEXT");
        AddColumnIfMissing("messages", "att_bytes", "INTEGER");

        // Ephemeral messages — view-once / view-twice / view-before-timeout. The KIND and WINDOW ride the
        // wire so the receiver enforces the same rule the sender chose; VIEWS, STARTED and SPENT are this
        // phone's own tally of how far the message has been used and never leave the device.
        AddColumnIfMissing("messages", "eph_kind", "INTEGER");
        AddColumnIfMissing("messages", "eph_window_ms", "INTEGER");
        AddColumnIfMissing("messages", "eph_views", "INTEGER");
        AddColumnIfMissing("messages", "eph_started_ms", "INTEGER");
        AddColumnIfMissing("messages", "eph_spent", "INTEGER");

        // The account object beyond the raw keypair — a chosen display name + avatar, and whether the
        // recovery phrase has been backed up. Columns on the single identity row (migration-safe, so a
        // phone already in the field keeps its identity) — the profile used to be hard-coded and
        // in-memory only, so a name lasted exactly as long as the page.
        AddColumnIfMissing("identity", "display_name", "TEXT");
        AddColumnIfMissing("identity", "avatar", "TEXT");
        AddColumnIfMissing("identity", "recovery_backed_up_ms", "INTEGER");
        Exec("CREATE INDEX IF NOT EXISTS ix_contacts_last_seen ON contacts(last_seen_ms);");
        Exec("CREATE INDEX IF NOT EXISTS ix_messages_peer ON messages(peer_tag, sent_ms);");
        Exec("CREATE INDEX IF NOT EXISTS ix_messages_state ON messages(state);");

        // Every arriving chunk asks which message it belongs to, so this is looked up per chunk of
        // every attachment rather than once per attachment.
        Exec("CREATE INDEX IF NOT EXISTS ix_messages_att ON messages(att_hash);");

        // Signal sessions. Held only in memory until now, which meant every launch began with
        // amnesia: two phones would each rebuild as X3DH initiator, end up with different root keys
        // for the same pair, and then fail every message on its authentication tag. It reads exactly
        // like broken crypto and it is not — there were simply two ratchets.
        //
        // The blob holds root and chain keys and the ratchet private key: everything needed to read
        // the conversation. It lives here because this database is app-private, which is the same
        // protection the messages themselves already have.
        Exec("""
            CREATE TABLE IF NOT EXISTS signal_sessions (
                peer_tag  TEXT PRIMARY KEY NOT NULL,
                blob      BLOB NOT NULL,
                saved_ms  INTEGER NOT NULL
            );
            """);

        // Calls that happened. A phone that cannot tell you who rang while you were away is missing
        // something people check more often than they place calls.
        //
        // connected_ms is 0 when it never connected, which is exactly what makes a call "missed" —
        // there is no separate flag to keep in step with reality.
        Exec("""
            CREATE TABLE IF NOT EXISTS calls (
                id           TEXT PRIMARY KEY NOT NULL,
                peer_tag     TEXT NOT NULL,
                outgoing     INTEGER NOT NULL,
                started_ms   INTEGER NOT NULL,
                connected_ms INTEGER NOT NULL,
                ended_ms     INTEGER NOT NULL,
                reason       TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_calls_started ON calls (started_ms DESC);
            """);

        // Who ended each call, and why, in the person's words: each phone keeps its own view of the whole call.
        AddColumnIfMissing("calls", "ended_by", "TEXT");
        AddColumnIfMissing("calls", "why", "TEXT");
    }

    /// <summary>
    /// Add a column to an existing table if it is not already there — phones in the field already
    /// have a messages table, and a schema change must not cost anyone their conversations.
    /// </summary>
    private void AddColumnIfMissing(string table, string column, string type)
    {
        lock (_gate)
        {
            using var check = _conn.CreateCommand();
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @c;";
            check.Parameters.AddWithValue("@c", column);
            if (Convert.ToInt64(check.ExecuteScalar()) > 0) return;
            Exec($"ALTER TABLE {table} ADD COLUMN {column} {type};");
        }
    }

    // ── Identity ────────────────────────────────────────────────────────────────

    /// <summary>The identity this device has already established, or null on a first run.</summary>
    public (string Tag, byte[] PublicKey)? GetIdentity()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT tag, public_key FROM identity WHERE id = 1;";
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            return (reader.GetString(0), (byte[])reader[1]);
        }
    }

    /// <summary>Record the identity this device generated. Written once, on first run.</summary>
    public void SaveIdentity(string tag, byte[] publicKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(publicKey);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO identity (id, tag, public_key, created_ms) VALUES (1, @tag, @key, @ms)
                ON CONFLICT(id) DO UPDATE SET tag=@tag, public_key=@key;
                """;
            cmd.Parameters.AddWithValue("@tag", tag);
            cmd.Parameters.AddWithValue("@key", publicKey);
            cmd.Parameters.AddWithValue("@ms", Now());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// This device's own account — display name, avatar, recovery-backed-up state. Returns a default
    /// (empty) account before anything is set, or on a first run before the identity row is written.
    /// </summary>
    public Account GetAccount()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT display_name, avatar, recovery_backed_up_ms FROM identity WHERE id = 1;";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return new Account(string.Empty, string.Empty, 0);
            return new Account(
                r.IsDBNull(0) ? string.Empty : r.GetString(0),
                r.IsDBNull(1) ? string.Empty : r.GetString(1),
                r.IsDBNull(2) ? 0 : r.GetInt64(2));
        }
    }

    /// <summary>Set the local display name + avatar. A no-op until the identity row exists (first run).</summary>
    public void SaveAccount(string displayName, string avatar)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE identity SET display_name = @name, avatar = @avatar WHERE id = 1;";
            cmd.Parameters.AddWithValue("@name", displayName ?? string.Empty);
            cmd.Parameters.AddWithValue("@avatar", avatar ?? string.Empty);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Record that the recovery phrase has (or has not) been backed up.</summary>
    public void SetRecoveryBackedUp(bool backedUp)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE identity SET recovery_backed_up_ms = @ms WHERE id = 1;";
            cmd.Parameters.AddWithValue("@ms", backedUp ? Now() : 0L);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Erase everything this device has stored — the identity mirror, contacts, messages (plaintext,
    /// on your own phone), sessions, groups, held cards, routing keys and settings. The local half of
    /// a panic wipe: after this the database is as empty as a fresh install, so the app falls back to
    /// the setup wizard. <c>VACUUM</c> rebuilds the file so deleted rows are not left in freed pages
    /// for a recovery tool to lift. Irreversible.
    /// </summary>
    public void WipeAll()
    {
        lock (_gate)
        {
            using (var del = _conn.CreateCommand())
            {
                del.CommandText = """
                    DELETE FROM identity;
                    DELETE FROM contacts;
                    DELETE FROM peer_routing_keys;
                    DELETE FROM held_cards;
                    DELETE FROM settings;
                    DELETE FROM messages;
                    DELETE FROM groups;
                    DELETE FROM group_members;
                    DELETE FROM owed_receipts;
                    DELETE FROM signal_sessions;
                    DELETE FROM calls;
                    """;
                del.ExecuteNonQuery();
            }

            // Reclaim the freed pages so the plaintext that was in them does not linger on disk.
            using var vac = _conn.CreateCommand();
            vac.CommandText = "VACUUM;";
            vac.ExecuteNonQuery();
        }
    }

    // ── Signal sessions ─────────────────────────────────────────────────────────

    /// <summary>The stored ratchet state for this peer, or null if there is none.</summary>
    public byte[]? GetSessionBlob(string peerTag)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT blob FROM signal_sessions WHERE peer_tag = @tag;";
            cmd.Parameters.AddWithValue("@tag", peerTag);
            return cmd.ExecuteScalar() as byte[];
        }
    }

    /// <summary>
    /// Store this peer's ratchet state, replacing what was there. Written on every message in
    /// either direction, so it stays a single indexed upsert against a local file.
    /// </summary>
    // ── Calls ─────────────────────────────────────────────────────────────

    /// <summary>Record a call that has ended. Called once, when the call is over.</summary>
    public void SaveCall(CallRecord call)
    {
        ArgumentNullException.ThrowIfNull(call);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO calls (id, peer_tag, outgoing, started_ms, connected_ms, ended_ms, reason, ended_by, why)
                VALUES (@id, @tag, @out, @started, @connected, @ended, @reason, @by, @why)
                ON CONFLICT(id) DO UPDATE SET
                    connected_ms=@connected, ended_ms=@ended, reason=@reason, ended_by=@by, why=@why;
                """;
            cmd.Parameters.AddWithValue("@id", call.Id);
            cmd.Parameters.AddWithValue("@tag", call.PeerTag);
            cmd.Parameters.AddWithValue("@out", call.Outgoing ? 1 : 0);
            cmd.Parameters.AddWithValue("@started", call.StartedMs);
            cmd.Parameters.AddWithValue("@connected", call.ConnectedMs);
            cmd.Parameters.AddWithValue("@ended", call.EndedMs);
            cmd.Parameters.AddWithValue("@reason", call.Reason);
            cmd.Parameters.AddWithValue("@by", (object?)call.EndedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@why", (object?)call.Why ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>The most recent calls, newest first.</summary>
    public IReadOnlyList<CallRecord> GetCalls(int limit = 200)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_tag, outgoing, started_ms, connected_ms, ended_ms, reason, ended_by, why
                FROM calls ORDER BY started_ms DESC LIMIT @limit;
                """;
            cmd.Parameters.AddWithValue("@limit", limit);

            var list = new List<CallRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new CallRecord(
                    r.GetString(0), r.GetString(1), r.GetInt64(2) != 0,
                    r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8)));
            return list;
        }
    }

    /// <summary>Calls with one person, newest first — for the top of their conversation.</summary>
    public IReadOnlyList<CallRecord> GetCallsWith(string peerTag, int limit = 50)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_tag, outgoing, started_ms, connected_ms, ended_ms, reason, ended_by, why
                FROM calls WHERE peer_tag = @tag ORDER BY started_ms DESC LIMIT @limit;
                """;
            cmd.Parameters.AddWithValue("@tag", peerTag);
            cmd.Parameters.AddWithValue("@limit", limit);

            var list = new List<CallRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new CallRecord(
                    r.GetString(0), r.GetString(1), r.GetInt64(2) != 0,
                    r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetString(6),
                    r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8)));
            return list;
        }
    }

    /// <summary>How many calls came in and were never answered — for a badge.</summary>
    public int CountMissed()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM calls WHERE outgoing = 0 AND connected_ms = 0 AND reason <> 'Declined';";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    public void SaveSessionBlob(string peerTag, byte[] blob)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);
        ArgumentNullException.ThrowIfNull(blob);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO signal_sessions (peer_tag, blob, saved_ms) VALUES (@tag, @blob, @ms)
                ON CONFLICT(peer_tag) DO UPDATE SET blob=@blob, saved_ms=@ms;
                """;
            cmd.Parameters.AddWithValue("@tag", peerTag);
            cmd.Parameters.AddWithValue("@blob", blob);
            cmd.Parameters.AddWithValue("@ms", Now());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Forget a session that has been judged unusable, so a fresh one can replace it.</summary>
    public void DeleteSessionBlob(string peerTag)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM signal_sessions WHERE peer_tag = @tag;";
            cmd.Parameters.AddWithValue("@tag", peerTag);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Everyone with a stored session, so they can be rehydrated at startup.</summary>
    public IReadOnlyList<string> GetSessionPeers()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT peer_tag FROM signal_sessions;";
            using var r = cmd.ExecuteReader();
            var peers = new List<string>();
            while (r.Read()) peers.Add(r.GetString(0));
            return peers;
        }
    }

    // ── Contacts ────────────────────────────────────────────────────────────────

    public IReadOnlyList<ContactRecord> GetContacts()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT tag, display_name, public_key, added_by_me, added_by_them, added_via, first_seen_ms, last_seen_ms
                FROM contacts ORDER BY last_seen_ms DESC;
                """;
            var list = new List<ContactRecord>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(Read(reader));
            return list;
        }
    }

    public ContactRecord? GetContact(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT tag, display_name, public_key, added_by_me, added_by_them, added_via, first_seen_ms, last_seen_ms
                FROM contacts WHERE tag = @tag;
                """;
            cmd.Parameters.AddWithValue("@tag", tag);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        }
    }

    /// <summary>
    /// Record one side of the BBM handshake. <paramref name="byMe"/> / <paramref name="byThem"/> are
    /// sticky — passing false never un-adds, so an inbound request can land before or after your own
    /// add and the pair still converges on mutual.
    /// </summary>
    /// <summary>
    /// Every peer routing key this phone holds, by AetherTag. Loaded once at start-up — recognising a
    /// broadcaster happens on the radio's discovery path, which must not touch the database.
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> GetPeerRoutingKeys()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT tag, routing_key FROM peer_routing_keys;";
            using var reader = cmd.ExecuteReader();

            var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            while (reader.Read())
            {
                var key = (byte[])reader["routing_key"];
                if (key.Length > 0) keys[reader.GetString(0)] = key;
            }
            return keys;
        }
    }

    /// <summary>
    /// Remember a contact's routing key. Replaces an earlier one for the same contact, because a
    /// re-key means the old one stops matching and keeping it would just slow every lookup down.
    /// </summary>
    public void UpsertPeerRoutingKey(string tag, byte[] routingKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentNullException.ThrowIfNull(routingKey);
        if (routingKey.Length == 0) return;

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO peer_routing_keys (tag, routing_key, learned_ms)
                VALUES (@tag, @key, @ms)
                ON CONFLICT(tag) DO UPDATE SET routing_key = @key, learned_ms = @ms;
                """;
            cmd.Parameters.AddWithValue("@tag", tag);
            cmd.Parameters.AddWithValue("@key", routingKey);
            cmd.Parameters.AddWithValue("@ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Forget a contact's routing key — they can no longer be recognised behind an address.</summary>
    public void RemovePeerRoutingKey(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return;
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM peer_routing_keys WHERE tag = @tag;";
            cmd.Parameters.AddWithValue("@tag", tag);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpsertContact(string tag, byte[]? publicKey, bool byMe, bool byThem, string via, string? displayName = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO contacts (tag, display_name, public_key, added_by_me, added_by_them, added_via, first_seen_ms, last_seen_ms)
                VALUES (@tag, @name, @key, @me, @them, @via, @ms, @ms)
                ON CONFLICT(tag) DO UPDATE SET
                    display_name  = CASE WHEN @name <> '' THEN @name ELSE contacts.display_name END,
                    public_key    = COALESCE(@key, contacts.public_key),
                    added_by_me   = MAX(contacts.added_by_me, @me),
                    added_by_them = MAX(contacts.added_by_them, @them),
                    last_seen_ms  = @ms;
                """;
            cmd.Parameters.AddWithValue("@tag", tag);
            cmd.Parameters.AddWithValue("@name", displayName ?? string.Empty);
            cmd.Parameters.AddWithValue("@key", (object?)publicKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@me", byMe ? 1 : 0);
            cmd.Parameters.AddWithValue("@them", byThem ? 1 : 0);
            cmd.Parameters.AddWithValue("@via", via);
            cmd.Parameters.AddWithValue("@ms", Now());
            cmd.ExecuteNonQuery();
        }
    }

    public void TouchContact(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return;
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE contacts SET last_seen_ms = @ms WHERE tag = @tag;";
            cmd.Parameters.AddWithValue("@tag", tag);
            cmd.Parameters.AddWithValue("@ms", Now());
            cmd.ExecuteNonQuery();
        }
    }

    public bool RemoveContact(string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM contacts WHERE tag = @tag;";
            cmd.Parameters.AddWithValue("@tag", tag);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    // ── Messages ────────────────────────────────────────────────────────────────

    /// <summary>The conversation with one peer, oldest first.</summary>
    /// <summary>
    /// Every message naming this content, across all conversations.
    ///
    /// <para>
    /// Content is addressed by hash, not by conversation, so the same bytes arriving once can satisfy
    /// a message in more than one chat. Asking "what was this" therefore has to ask the whole table
    /// rather than one peer's messages.
    /// </para>
    /// </summary>
    public IReadOnlyList<ChatMessage> GetMessagesWithAttachment(string hash)
    {
        if (string.IsNullOrEmpty(hash)) return [];

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            // att_hash — the column this table actually has. It was written as attachment_hash, which
            // SQLite rejects at execute time rather than at build time, so every single incoming
            // attachment failed with "no such column" and the only sign was a warning in the log.
            cmd.CommandText = """
                SELECT id, peer_tag, body, mine, state, sent_ms, sender_tag, att_hash, att_type, att_bytes,
                       eph_kind, eph_window_ms, eph_views, eph_started_ms, eph_spent FROM messages WHERE att_hash = @hash;
                """;
            cmd.Parameters.AddWithValue("@hash", hash);
            using var reader = cmd.ExecuteReader();

            var found = new List<ChatMessage>();
            while (reader.Read()) found.Add(ReadMessage(reader));
            return found;
        }
    }

    public IReadOnlyList<ChatMessage> GetMessages(string peerTag, int limit = 500)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_tag, body, mine, state, sent_ms, sender_tag, att_hash, att_type, att_bytes,
                       eph_kind, eph_window_ms, eph_views, eph_started_ms, eph_spent FROM messages
                WHERE peer_tag = @tag ORDER BY sent_ms DESC LIMIT @limit;
                """;
            cmd.Parameters.AddWithValue("@tag", peerTag);
            cmd.Parameters.AddWithValue("@limit", limit);
            var list = new List<ChatMessage>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadMessage(reader));
            list.Reverse();          // read newest-first for the LIMIT, show oldest-first
            return list;
        }
    }

    /// <summary>The most recent message with each peer — what the chat list shows.</summary>
    public IReadOnlyList<ChatMessage> GetLatestPerPeer()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_tag, body, mine, state, sent_ms, sender_tag, att_hash, att_type, att_bytes,
                       eph_kind, eph_window_ms, eph_views, eph_started_ms, eph_spent FROM messages
                WHERE sent_ms = (SELECT MAX(sent_ms) FROM messages m2 WHERE m2.peer_tag = messages.peer_tag)
                GROUP BY peer_tag ORDER BY sent_ms DESC;
                """;
            var list = new List<ChatMessage>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadMessage(reader));
            return list;
        }
    }

    /// <summary>
    /// Messages that are not in the other person's hands yet — they never went out, they went out and
    /// were never confirmed, or we gave up on them. All get another try the moment the peer is
    /// reachable, because only a receipt proves anything and everything short of one is still owed.
    /// </summary>
    public IReadOnlyList<ChatMessage> GetUnsentMessages(string peerTag)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_tag, body, mine, state, sent_ms, sender_tag, att_hash, att_type, att_bytes,
                       eph_kind, eph_window_ms, eph_views, eph_started_ms, eph_spent FROM messages
                WHERE peer_tag = @tag AND mine = 1 AND state <> 'delivered' ORDER BY sent_ms;
                """;
            cmd.Parameters.AddWithValue("@tag", peerTag);
            var list = new List<ChatMessage>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(ReadMessage(reader));
            return list;
        }
    }

    /// <summary>
    /// Note that a message was read and saved but could not be confirmed yet. Kept on disk rather than
    /// in memory: the sender is already waiting, and losing the debt to a restart means their message
    /// shows as failed forever.
    /// </summary>
    public void RememberOwedReceipt(string peerTag, string messageId)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);
        ArgumentException.ThrowIfNullOrEmpty(messageId);

        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO owed_receipts (message_id, peer_tag, owed_ms) VALUES (@id, @tag, @ms)
                ON CONFLICT(message_id) DO NOTHING;
                """;
            cmd.Parameters.AddWithValue("@id", messageId);
            cmd.Parameters.AddWithValue("@tag", peerTag);
            cmd.Parameters.AddWithValue("@ms", Now());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Receipts still owed to one person, oldest first.</summary>
    public IReadOnlyList<string> GetOwedReceipts(string peerTag)
    {
        ArgumentException.ThrowIfNullOrEmpty(peerTag);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT message_id FROM owed_receipts WHERE peer_tag = @tag ORDER BY owed_ms;";
            cmd.Parameters.AddWithValue("@tag", peerTag);
            var list = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(reader.GetString(0));
            return list;
        }
    }

    /// <summary>The receipt went out; the debt is settled.</summary>
    public void ForgetOwedReceipt(string messageId)
    {
        ArgumentException.ThrowIfNullOrEmpty(messageId);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM owed_receipts WHERE message_id = @id;";
            cmd.Parameters.AddWithValue("@id", messageId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Everyone this phone still owes a message to. A radio link coming up is the moment to try them
    /// all: the radio can only say it is linked to <i>something</i> — the wire address it saw is not a
    /// person and nothing is filed under it — so who to talk to has to come from what is waiting.
    /// </summary>
    public IReadOnlyList<string> GetPeersWithUnsentMessages()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            // Same rule as GetUnsentMessages, deliberately: this decides whose conversation a new link
            // is worth reviving, and a narrower rule here means a phone with messages waiting is told
            // it owes nobody, never starts a session, and sits behind "setting up encryption…" forever.
            cmd.CommandText = """
                SELECT DISTINCT peer_tag FROM messages
                WHERE mine = 1 AND state <> 'delivered';
                """;
            var list = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(reader.GetString(0));
            return list;
        }
    }

    public void SaveMessage(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            // ON CONFLICT touches only state on purpose: a message re-arriving (a retry, a relay) must
            // never reset this phone's own ephemeral tally — the views it has spent, the clock it has
            // started — or a view-once could be reopened simply by the same packet landing twice.
            cmd.CommandText = """
                INSERT INTO messages (id, peer_tag, body, mine, state, sent_ms, sender_tag,
                                      att_hash, att_type, att_bytes,
                                      eph_kind, eph_window_ms, eph_views, eph_started_ms, eph_spent)
                VALUES (@id, @tag, @body, @mine, @state, @ms, @sender, @ahash, @atype, @abytes,
                        @ekind, @ewin, @eviews, @estarted, @espent)
                ON CONFLICT(id) DO UPDATE SET state=@state;
                """;
            cmd.Parameters.AddWithValue("@id", message.Id);
            cmd.Parameters.AddWithValue("@tag", message.PeerTag);
            cmd.Parameters.AddWithValue("@body", message.Body);
            cmd.Parameters.AddWithValue("@mine", message.Mine ? 1 : 0);
            cmd.Parameters.AddWithValue("@state", message.State);
            cmd.Parameters.AddWithValue("@ms", message.SentMs);
            cmd.Parameters.AddWithValue("@sender", (object?)message.SenderTag ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ahash", (object?)message.AttachmentHash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@atype", (object?)message.AttachmentType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@abytes", message.AttachmentBytes);
            cmd.Parameters.AddWithValue("@ekind", message.EphemeralKind);
            cmd.Parameters.AddWithValue("@ewin", message.EphemeralWindowMs);
            cmd.Parameters.AddWithValue("@eviews", message.EphemeralViews);
            cmd.Parameters.AddWithValue("@estarted", message.EphemeralStartedMs);
            cmd.Parameters.AddWithValue("@espent", message.EphemeralSpent ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Move a message to a new state only if it is still in the one we expect.
    /// <para>
    /// A receipt can arrive before the send call that triggered it has even returned — on a fast
    /// link the peer answers while we are still inside our own send. An unconditional write then
    /// puts "sent" back over a "delivered" that already landed, and the message never recovers,
    /// because nothing will confirm it a second time.
    /// </para>
    /// </summary>
    public void SetMessageStateIf(string id, string expected, string next)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET state = @next WHERE id = @id AND state = @expected;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@expected", expected);
            cmd.Parameters.AddWithValue("@next", next);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Move a message on unless the other phone has already confirmed it.
    /// <para>
    /// Confirmation is the end of the road, and the only state a message must never come back from —
    /// but everything before it may move forward again. A message that was given up on and then re-sent
    /// over a new link has genuinely gone out a second time, and has to stop showing as a failure or
    /// the person is looking at a red mark on a message that is on its way.
    /// </para>
    /// </summary>
    public void SetMessageStateUnlessDelivered(string id, string next)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET state = @next WHERE id = @id AND state <> @delivered;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@next", next);
            cmd.Parameters.AddWithValue("@delivered", ChatMessage.Delivered);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>One message by id, or null. Used by the ephemeral enforcer, which works a single message at a time.</summary>
    public ChatMessage? GetMessage(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, peer_tag, body, mine, state, sent_ms, sender_tag, att_hash, att_type, att_bytes,
                       eph_kind, eph_window_ms, eph_views, eph_started_ms, eph_spent FROM messages WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadMessage(r) : null;
        }
    }

    /// <summary>Write this phone's own tally for an ephemeral message — how many times opened, when the clock started, whether it is spent.</summary>
    public void UpdateEphemeral(string id, int views, long startedMs, bool spent)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET eph_views = @v, eph_started_ms = @s, eph_spent = @sp WHERE id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@v", views);
            cmd.Parameters.AddWithValue("@s", startedMs);
            cmd.Parameters.AddWithValue("@sp", spent ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Burn an ephemeral message: the content is gone but a tombstone row stays so the thread can say
    /// "viewed" rather than silently losing the bubble. The words and the attachment reference are
    /// cleared here; the attachment BYTES are deleted separately (only when no live message still names
    /// them), and the ephemeral kind is kept so the tombstone reads correctly.
    /// </summary>
    public void TombstoneMessage(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE messages
                SET body = '', att_hash = NULL, att_type = NULL, att_bytes = 0, eph_spent = 1
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetMessageState(string id, string state)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE messages SET state = @state WHERE id = @id;";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@state", state);
            cmd.ExecuteNonQuery();
        }
    }

    private static ChatMessage ReadMessage(SqliteDataReader r) => new(
        Id: r.GetString(0),
        PeerTag: r.GetString(1),
        Body: r.GetString(2),
        Mine: r.GetInt32(3) != 0,
        State: r.GetString(4),
        SentMs: r.GetInt64(5),
        SenderTag: r.IsDBNull(6) ? null : r.GetString(6),
        AttachmentHash: r.IsDBNull(7) ? null : r.GetString(7),
        AttachmentType: r.IsDBNull(8) ? null : r.GetString(8),
        AttachmentBytes: r.IsDBNull(9) ? 0 : r.GetInt64(9),
        EphemeralKind: r.IsDBNull(10) ? 0 : r.GetInt32(10),
        EphemeralWindowMs: r.IsDBNull(11) ? 0 : r.GetInt64(11),
        EphemeralViews: r.IsDBNull(12) ? 0 : r.GetInt32(12),
        EphemeralStartedMs: r.IsDBNull(13) ? 0 : r.GetInt64(13),
        EphemeralSpent: !r.IsDBNull(14) && r.GetInt32(14) != 0);

    // ── Groups ──────────────────────────────────────────────────────────────────

    public void SaveGroup(GroupRecord group)
    {
        ArgumentNullException.ThrowIfNull(group);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO groups (id, name, admin_tag, created_ms)
                VALUES (@id, @name, @admin, @ms)
                ON CONFLICT(id) DO UPDATE SET name = @name;
                """;
            cmd.Parameters.AddWithValue("@id", group.Id);
            cmd.Parameters.AddWithValue("@name", group.Name);
            cmd.Parameters.AddWithValue("@admin", group.AdminTag);
            cmd.Parameters.AddWithValue("@ms", group.CreatedMs);
            cmd.ExecuteNonQuery();
        }
    }

    public void AddGroupMember(string groupId, string tag)
    {
        ArgumentException.ThrowIfNullOrEmpty(groupId);
        ArgumentException.ThrowIfNullOrEmpty(tag);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO group_members (group_id, tag, added_ms) VALUES (@g, @t, @ms)
                ON CONFLICT(group_id, tag) DO NOTHING;
                """;
            cmd.Parameters.AddWithValue("@g", groupId);
            cmd.Parameters.AddWithValue("@t", tag);
            cmd.Parameters.AddWithValue("@ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            cmd.ExecuteNonQuery();
        }
    }

    public void RemoveGroupMember(string groupId, string tag)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM group_members WHERE group_id = @g AND tag = @t;";
            cmd.Parameters.AddWithValue("@g", groupId);
            cmd.Parameters.AddWithValue("@t", tag);
            cmd.ExecuteNonQuery();
        }
    }

    public GroupRecord? GetGroup(string groupId)
    {
        if (string.IsNullOrEmpty(groupId)) return null;
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, admin_tag, created_ms FROM groups WHERE id = @id;";
            cmd.Parameters.AddWithValue("@id", groupId);
            using var r = cmd.ExecuteReader();
            return r.Read()
                ? new GroupRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3))
                : null;
        }
    }

    public IReadOnlyList<GroupRecord> GetGroups()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, admin_tag, created_ms FROM groups ORDER BY created_ms;";
            var list = new List<GroupRecord>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new GroupRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3)));
            return list;
        }
    }

    public IReadOnlyList<string> GetGroupMembers(string groupId)
    {
        ArgumentException.ThrowIfNullOrEmpty(groupId);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT tag FROM group_members WHERE group_id = @g ORDER BY added_ms;";
            cmd.Parameters.AddWithValue("@g", groupId);
            var list = new List<string>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        }
    }

    // ── Settings ────────────────────────────────────────────────────────────────

    // ─── Cards this phone holds ─────────────────────────────────────────────────

    /// <summary>
    /// Keep a card somebody else wrote, with everything needed to serve it on their behalf.
    /// </summary>
    /// <remarks>
    /// Newer wins, and only newer. A held card is replaced when its author has published a later
    /// version and that version reaches this phone — which is how a card corrects itself without
    /// anybody going looking, and why an older copy arriving later cannot undo a newer one.
    /// </remarks>
    public void HoldCard(HeldCard card)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO held_cards
                    (address, author_tag, author_key, name, title, version, root_hash, signature, descriptor, got_ms, got_from)
                VALUES ($address, $tag, $key, $name, $title, $version, $root, $sig, $desc, $got, $from)
                ON CONFLICT(address) DO UPDATE SET
                    title      = excluded.title,
                    version    = excluded.version,
                    root_hash  = excluded.root_hash,
                    signature  = excluded.signature,
                    descriptor = excluded.descriptor,
                    got_ms     = excluded.got_ms,
                    got_from   = excluded.got_from
                WHERE excluded.version > held_cards.version;";
            cmd.Parameters.AddWithValue("$address", card.Address);
            cmd.Parameters.AddWithValue("$tag", card.AuthorTag);
            cmd.Parameters.AddWithValue("$key", card.AuthorKey);
            cmd.Parameters.AddWithValue("$name", card.Name);
            cmd.Parameters.AddWithValue("$title", card.Title);
            cmd.Parameters.AddWithValue("$version", card.Version);
            cmd.Parameters.AddWithValue("$root", card.RootHash);
            cmd.Parameters.AddWithValue("$sig", card.Signature);
            cmd.Parameters.AddWithValue("$desc", card.Descriptor);
            cmd.Parameters.AddWithValue("$got", card.GotMs);
            cmd.Parameters.AddWithValue("$from", card.GotFrom);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Every card this phone holds, newest first.</summary>
    /// <remarks>
    /// Under the same lock as everything else here. These four held-card methods were the only ones
    /// touching the shared connection without it, and a card arriving over the radio while the
    /// library was on screen put two threads inside one <c>SqliteConnection</c> at once. Its internal
    /// list of open commands is not thread-safe, so disposing one threw
    /// <c>IndexOutOfRangeException</c> from <c>RemoveCommand</c>, the exception reached the top, and
    /// the whole page died with "Something went wrong". It reads as a random crash; it is two threads
    /// and one connection. Only a phone with its radios actually running shows it.
    /// </remarks>
    public IReadOnlyList<HeldCard> GetHeldCards()
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = @"
                SELECT address, author_tag, author_key, name, title, version, root_hash, signature, descriptor, got_ms, got_from
                FROM held_cards ORDER BY got_ms DESC;";

            var held = new List<HeldCard>();
            using var reader = cmd.ExecuteReader();

            while (reader.Read())
                held.Add(new HeldCard(
                    Address: reader.GetString(0),
                    AuthorTag: reader.GetString(1),
                    AuthorKey: (byte[])reader[2],
                    Name: reader.GetString(3),
                    Title: reader.GetString(4),
                    Version: reader.GetInt64(5),
                    RootHash: reader.GetString(6),
                    Signature: (byte[])reader[7],
                    Descriptor: reader.GetString(8),
                    GotMs: reader.GetInt64(9),
                    GotFrom: reader.GetString(10)));

            return held;
        }
    }

    /// <summary>Whether this phone holds a card at this address.</summary>
    public bool HoldsCard(string address)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM held_cards WHERE address = $address LIMIT 1;";
            cmd.Parameters.AddWithValue("$address", address);
            return cmd.ExecuteScalar() is not null;
        }
    }

    /// <summary>Let a card go. It stays on every other phone that holds it.</summary>
    public bool DropCard(string address)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM held_cards WHERE address = $address;";
            cmd.Parameters.AddWithValue("$address", address);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public string? GetSetting(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = @key;";
            cmd.Parameters.AddWithValue("@key", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO settings (key, value) VALUES (@key, @value)
                ON CONFLICT(key) DO UPDATE SET value=@value;
                """;
            cmd.Parameters.AddWithValue("@key", key);
            cmd.Parameters.AddWithValue("@value", value);
            cmd.ExecuteNonQuery();
        }
    }

    public bool GetFlag(string key) => GetSetting(key) == "1";

    public void SetFlag(string key, bool value) => SetSetting(key, value ? "1" : "0");

    /// <summary>
    /// The mesh proxy directory's view of the contacts — tag + mutual flag only. Projects the existing
    /// <see cref="GetContacts"/> rows onto <see cref="ProxyContact"/>; introduces no new storage.
    /// </summary>
    IReadOnlyList<ProxyContact> IProxyDirectoryStore.GetContacts() =>
        GetContacts().Select(c => new ProxyContact(c.Tag, c.IsMutual)).ToList();

    // ── Internals ───────────────────────────────────────────────────────────────

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static ContactRecord Read(SqliteDataReader r) => new(
        Tag: r.GetString(0),
        DisplayName: r.GetString(1),
        PublicKey: r.IsDBNull(2) ? null : (byte[])r[2],
        AddedByMe: r.GetInt32(3) != 0,
        AddedByThem: r.GetInt32(4) != 0,
        AddedVia: r.GetString(5),
        FirstSeenMs: r.GetInt64(6),
        LastSeenMs: r.GetInt64(7));

    private void Exec(string sql)
    {
        lock (_gate)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() => _conn.Dispose();
}
