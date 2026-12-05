// SPDX-License-Identifier: MIT

using AetherNetNodeService.Host.Data;
using AetherNet.Rendezvous;
using AetherNetNodeService.Host;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// Which phone creates the Wi-Fi Direct group, and whether it ever gets asked.
///
/// <para>
/// <b>The deadlock this exists to stop.</b> Somebody has to host and somebody has to join, and the two
/// phones work out which without asking each other — the lower AetherTag hosts. Asking that question
/// used to require the contact's <i>public key</i>, and a contact added by typing a tag has no key
/// until one arrives over the radio. So the lower-tagged phone never reached the question, never
/// hosted, and the group that was the only way to learn the key never formed.
/// </para>
///
/// <para>
/// Measured on two handsets, both added by typed tag: both said "waiting for them", and neither radio
/// started a single P2P operation — the framework logs were empty, because nothing had asked them for
/// anything. It looks exactly like a flaky radio and it is a missing question.
/// </para>
///
/// <para>
/// The host builds the group out of <b>its own</b> key, which it always has. Only the joiner needs the
/// other phone's, and a joiner that cannot say so is the one honest failure here.
/// </para>
/// </summary>
public class FastRadioHostTests : IDisposable
{
    private readonly string _path =
        Path.Combine(Path.GetTempPath(), $"aether-radio-{Guid.NewGuid():N}.db");

    private readonly AetherStore _store;

    public FastRadioHostTests() => _store = new AetherStore(_path);

    public void Dispose()
    {
        _store.Dispose();
        foreach (var leftover in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*"))
            try { File.Delete(leftover); } catch (IOException) { }

        GC.SuppressFinalize(this);
    }

    // ── Two phones, one of each ───────────────────────────────────────────────

    /// <summary>A phone whose tag sorts below its contact's hosts, and hosts with no key from them.</summary>
    [Fact]
    public async Task The_lower_tag_hosts_even_when_it_has_no_key_for_the_other_phone()
    {
        var radio = new WatchedGroup();
        var me = new Someone("7RB9G-97RTG");

        // Added by typing a tag: no key, which is every first contact anybody ever makes.
        _store.UpsertContact("Y6TK9-EW9KK", publicKey: null, byMe: true, byThem: false, via: "typed");

        await new FastRadioService(new StoreCircleContacts(_store), me, radio).BringUpAsync();

        Assert.True(radio.Hosted, "the lower-tagged phone did not host");
        Assert.False(radio.Joined);
    }

    /// <summary>
    /// The group is formed with the contact who is here, not with an absent one who happens to sort lower.
    /// </summary>
    /// <remarks>
    /// The P30's contacts included an absent Redmi that sorted below the Pixel beside it. The group used to be
    /// worked out with the Redmi — a group for somebody not there — while the Pixel waited on a group nobody was
    /// forming (2026-09-30).
    /// </remarks>
    [Fact]
    public async Task The_group_is_formed_with_somebody_here_not_an_absent_contact_who_sorts_lower()
    {
        var radio = new WatchedGroup();
        var me = new Someone("9DMPE-YEWAE");

        _store.UpsertContact("71P7B-TPERH", publicKey: null, byMe: true, byThem: false, via: "typed");   // lowest, not here
        _store.UpsertContact("GK5GC-AZWAQ", publicKey: null, byMe: true, byThem: false, via: "typed");   // beside it

        await new FastRadioService(new StoreCircleContacts(_store), me, radio,
            isReachable: tag => tag == "GK5GC-AZWAQ").BringUpAsync();

        // Of those two the P30 sorts lower, so it hosts — at the door both phones work out from their two tags.
        Assert.True(radio.Hosted, "it did not form the group with the phone beside it");
        Assert.Equal(GroupCredentials.ForMeeting(Meeting.With("9DMPE-YEWAE", "GK5GC-AZWAQ"))!.NetworkName, radio.Group);
    }

    /// <summary>
    /// And the higher-tagged phone joins, with no key either.
    /// </summary>
    /// <remarks>
    /// This used to be the half that could not be worked around: the group came from the host's key, a
    /// tag is a hash of a key, and so a phone holding only a tag had nowhere to go. It waited for a
    /// key that could only arrive over the link it was trying to build. Both sides now derive the
    /// first meeting from the two tags they certainly have — see <see cref="Meeting"/>.
    /// </remarks>
    [Fact]
    public async Task The_higher_tag_joins_with_no_key_either()
    {
        var radio = new WatchedGroup();
        var me = new Someone("Y6TK9-EW9KK");

        _store.UpsertContact("7RB9G-97RTG", publicKey: null, byMe: true, byThem: false, via: "typed");

        await new FastRadioService(new StoreCircleContacts(_store), me, radio).BringUpAsync();

        Assert.True(radio.Joined, "a phone holding only a tag still had nowhere to go");
        Assert.False(radio.Hosted);
    }

    /// <summary>
    /// And the two of them meet in the same place.
    /// </summary>
    /// <remarks>
    /// Measured on the bench before this existed: merlin hosted a group derived from its own key and
    /// the P30 had no way to know the name, so both radios sat ready and neither moved.
    /// </remarks>
    [Fact]
    public async Task Two_phones_holding_only_tags_meet()
    {
        var hosting = new WatchedGroup();
        _store.UpsertContact("Y6TK9-EW9KK", publicKey: null, byMe: true, byThem: false, via: "typed");
        await new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), hosting).BringUpAsync();

        using var theirs = new AetherStore(_path + "-meet");
        theirs.UpsertContact("7RB9G-97RTG", publicKey: null, byMe: true, byThem: false, via: "typed");

        var joining = new WatchedGroup();
        await new FastRadioService(new StoreCircleContacts(theirs), new Someone("Y6TK9-EW9KK"), joining).BringUpAsync();

        Assert.True(hosting.Hosted && joining.Joined);
        Assert.Equal(hosting.Group, joining.Group);
    }

    /// <summary>
    /// Once the two have exchanged keys, they move to the stronger group.
    /// </summary>
    /// <remarks>
    /// Not merely once a key has arrived. Both phones have to choose the same door, and "do I have
    /// their key" is answered differently on each — the host always has its own. What flips together
    /// is having exchanged: their key is here, and they added us back, which they could only do by
    /// reaching us.
    /// </remarks>
    [Fact]
    public async Task They_move_to_the_stronger_group_once_keys_have_crossed()
    {
        var radio = new WatchedGroup();
        var me = new Someone("Y6TK9-EW9KK");
        var theirKey = Someone.KeyFor("7RB9G-97RTG");

        _store.UpsertContact("7RB9G-97RTG", theirKey, byMe: true, byThem: true, via: "typed");

        await new FastRadioService(new StoreCircleContacts(_store), me, radio).BringUpAsync();

        Assert.True(radio.Joined, "it had their key and still did not join");
        Assert.Equal(GroupCredentials.ForHost(theirKey)!.NetworkName, radio.Group);
    }

    /// <summary>
    /// A key on its own does not move it, because the other phone would not have moved.
    /// </summary>
    /// <remarks>
    /// This is the divergence that was measured: one phone hosting DIRECT-612K452N1 from a key while
    /// the other knocked at DIRECT-S2YY2QM37 derived from the tags. Both radios up, neither wrong on
    /// its own terms, and nothing connecting.
    /// </remarks>
    [Fact]
    public async Task A_key_alone_does_not_move_the_meeting()
    {
        var radio = new WatchedGroup();
        var theirKey = Someone.KeyFor("7RB9G-97RTG");

        _store.UpsertContact("7RB9G-97RTG", theirKey, byMe: true, byThem: false, via: "typed");

        await new FastRadioService(new StoreCircleContacts(_store), new Someone("Y6TK9-EW9KK"), radio).BringUpAsync();

        Assert.Equal(
            GroupCredentials.ForMeeting(Meeting.With("Y6TK9-EW9KK", "7RB9G-97RTG"))!.NetworkName,
            radio.Group);
    }

    /// <summary>
    /// And the two phones land on the same group.
    /// </summary>
    /// <remarks>
    /// The whole point of deriving rather than negotiating: what the host creates is character for
    /// character what the joiner asks for, worked out separately on two phones that have not spoken.
    /// </remarks>
    [Fact]
    public async Task Both_phones_work_out_the_same_group()
    {
        var hostKey = Someone.KeyFor("7RB9G-97RTG");

        var hosting = new WatchedGroup();
        _store.UpsertContact("Y6TK9-EW9KK", publicKey: null, byMe: true, byThem: false, via: "typed");
        await new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG", hostKey), hosting).BringUpAsync();

        using var theirs = new AetherStore(_path + "-b");
        theirs.UpsertContact("7RB9G-97RTG", hostKey, byMe: true, byThem: false, via: "typed");

        var joining = new WatchedGroup();
        await new FastRadioService(new StoreCircleContacts(theirs), new Someone("Y6TK9-EW9KK"), joining).BringUpAsync();

        Assert.True(hosting.Hosted && joining.Joined);
        Assert.Equal(hosting.Group, joining.Group);
    }

    /// <summary>With nobody added there is nothing to form a group with, and nothing happens.</summary>
    [Fact]
    public async Task A_phone_that_has_added_nobody_does_nothing()
    {
        var radio = new WatchedGroup();

        await new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio).BringUpAsync();

        Assert.False(radio.Hosted);
        Assert.False(radio.Joined);
    }

    // ── Stand-ins ─────────────────────────────────────────────────────────────

    /// <summary>A phone with a tag and a key that goes with it.</summary>
    /// <summary>
    /// A radio that refuses to host is left alone for a while, longer each time, rather than asked on every pass. It was
    /// asked every eight seconds: AngelDust's answered "Busy" 2,622 times in three hours, and AetherNetService ran out of
    /// memory and died, again and again (2026-12-03).
    /// </summary>
    [Fact]
    public async Task A_radio_that_refuses_to_host_is_asked_less_and_less_often_until_it_hosts()
    {
        // AngelDust's case: told to join, its peer never hosted, so it stood in to host — and its radio refused.
        var radio = new RefusingGroup();
        _store.UpsertContact("7RB9G-97RTG", publicKey: null, byMe: true, byThem: false, via: "typed");
        var now = DateTimeOffset.UtcNow;
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("Y6TK9-EW9KK"), radio) { Now = () => now };

        for (var pass = 0; pass < 3; pass++) await fast.BringUpAsync();
        Assert.Equal(3, radio.Joins);
        Assert.Equal(0, radio.Asked);

        await fast.BringUpAsync();   // standing in
        Assert.Equal(1, radio.Asked);

        // Every pass within the pause leaves the radio alone.
        now += TimeSpan.FromSeconds(4);
        await fast.BringUpAsync();
        Assert.Equal(1, radio.Asked);

        // Once it is over, asked again — and refused again, the next pause is twice as long.
        now += FastRadioService.HostPauseAfter(1);
        await fast.BringUpAsync();
        Assert.Equal(2, radio.Asked);
        now += FastRadioService.HostPauseAfter(1);
        await fast.BringUpAsync();
        Assert.Equal(2, radio.Asked);
        now += FastRadioService.HostPauseAfter(2);
        await fast.BringUpAsync();
        Assert.Equal(3, radio.Asked);

        // It hosts at last: the pause is gone.
        radio.Refuse = false;
        now += FastRadioService.HostPauseAfter(3);
        await fast.BringUpAsync();
        Assert.Equal(4, radio.Asked);
        Assert.True(radio.Hosting);
    }

    /// <summary>
    /// A phone whose own radio will not host joins its peer's group; if the peer cannot host either, there is nothing to
    /// join. PixieDust, 5 December: "joinGroup failed (Busy)" every eight seconds for an hour and a half, 444 an hour — the
    /// pattern that ran AngelDust out of memory while hosting was asked every pass.
    /// </summary>
    [Fact]
    public async Task A_group_nobody_hosts_is_knocked_at_less_and_less_often()
    {
        var radio = new RefusingGroup();                       // will not host; and nobody hosts, so every join fails
        var me = new Someone("7RB9G-97RTG");                   // the lower tag: told to host
        _store.UpsertContact("Y6TK9-EW9KK", publicKey: null, byMe: true, byThem: false, via: "typed");
        var now = DateTimeOffset.UtcNow;
        var fast = new FastRadioService(new StoreCircleContacts(_store), me, radio) { Now = () => now };

        await fast.BringUpAsync();                             // told to host, refused: it stands down
        Assert.Equal(1, radio.Asked);

        // The first knocks come at once, as before ...
        for (var pass = 0; pass < 3; pass++) await fast.BringUpAsync();
        Assert.Equal(3, radio.Joins);

        // ... then each waits longer than the last.
        await fast.BringUpAsync();
        Assert.Equal(3, radio.Joins);
        now += FastRadioService.JoinPauseAfter(3);
        await fast.BringUpAsync();
        Assert.Equal(4, radio.Joins);
        now += FastRadioService.JoinPauseAfter(3);
        await fast.BringUpAsync();
        Assert.Equal(4, radio.Joins);
        now += FastRadioService.JoinPauseAfter(4);
        await fast.BringUpAsync();
        Assert.Equal(5, radio.Joins);
    }

    [Fact]
    public void The_knocks_wait_only_after_the_ones_that_decide_a_stand_in()
    {
        Assert.Equal(TimeSpan.Zero, FastRadioService.JoinPauseAfter(1));
        Assert.Equal(TimeSpan.Zero, FastRadioService.JoinPauseAfter(2));
        Assert.Equal(TimeSpan.FromSeconds(8), FastRadioService.JoinPauseAfter(3));
        Assert.Equal(TimeSpan.FromSeconds(16), FastRadioService.JoinPauseAfter(4));
        Assert.Equal(TimeSpan.FromMinutes(10), FastRadioService.JoinPauseAfter(100));
    }

    [Fact]
    public void The_pause_doubles_from_one_pass_and_stops_at_ten_minutes()
    {
        Assert.Equal(TimeSpan.Zero, FastRadioService.HostPauseAfter(0));
        Assert.Equal(TimeSpan.FromSeconds(8), FastRadioService.HostPauseAfter(1));
        Assert.Equal(TimeSpan.FromSeconds(16), FastRadioService.HostPauseAfter(2));
        Assert.Equal(TimeSpan.FromSeconds(32), FastRadioService.HostPauseAfter(3));
        Assert.Equal(TimeSpan.FromMinutes(10), FastRadioService.HostPauseAfter(10));
        Assert.Equal(TimeSpan.FromMinutes(10), FastRadioService.HostPauseAfter(1000));
    }

    // ── A pairing: two devices that are not each other's contacts, device to device ────────────────────

    /// <summary>A pairing's meeting as <c>PairingCard.MeetAt</c> makes one: a hex rendezvous only the two can work out.</summary>
    private static Meeting PairingMeeting(bool opens, string rendezvous = "3F9A01C27B5D4E8F60A1B2C3D")
        => new(opens ? "pairing" : "Y6TK9-EW9KK", rendezvous, opens);

    private static string GroupFor(Meeting meeting) => GroupCredentials.ForMeeting(meeting)!.NetworkName;

    /// <summary>
    /// The device being added has nobody added yet, and the Circle's group forms only with somebody to form it with — so
    /// on the Circle's group alone a pairing never met over Wi-Fi Direct. The owner's word (2026-12-04): device to
    /// device, over Wi-Fi Direct and Wi-Fi Aware, and the network as the third way.
    /// </summary>
    [Fact]
    public async Task A_device_being_paired_hosts_a_group_of_its_own_with_nobody_added()
    {
        var radio = new CountingGroup();
        var meeting = PairingMeeting(opens: true);
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio);

        fast.MeetFor(meeting, TimeSpan.FromMinutes(5));
        await fast.BringUpAsync();

        Assert.Equal([$"host {GroupFor(meeting)}"], radio.Asked);
    }

    [Fact]
    public async Task The_device_that_read_the_code_joins_it_ahead_of_its_circles_group()
    {
        // A contact this phone would host the Circle's group for, as the lower tag.
        _store.UpsertContact("Y6TK9-EW9KK", publicKey: null, byMe: true, byThem: false, via: "typed");
        var radio = new CountingGroup();
        var meeting = PairingMeeting(opens: false);
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio);

        fast.MeetFor(meeting, TimeSpan.FromMinutes(3));
        await fast.BringUpAsync();
        await fast.BringUpAsync();   // up: left as it is

        Assert.Equal([$"join {GroupFor(meeting)}"], radio.Asked);
    }

    [Fact]
    public async Task Once_the_pairing_is_over_its_group_is_let_go_and_the_circles_comes_back()
    {
        _store.UpsertContact("Y6TK9-EW9KK", publicKey: null, byMe: true, byThem: false, via: "typed");
        var radio = new CountingGroup();
        var meeting = PairingMeeting(opens: false);
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio);
        fast.MeetFor(meeting, TimeSpan.FromMinutes(3));
        await fast.BringUpAsync();

        fast.EndMeeting(meeting);
        await fast.BringUpAsync();

        var circle = GroupCredentials.ForMeeting(Meeting.With("7RB9G-97RTG", "Y6TK9-EW9KK"))!.NetworkName;
        Assert.Equal([$"join {GroupFor(meeting)}", "leave", $"host {circle}"], radio.Asked);
    }

    [Fact]
    public async Task A_pairing_that_runs_out_lets_its_group_go_by_itself()
    {
        var radio = new CountingGroup();
        var meeting = PairingMeeting(opens: true);
        var now = DateTimeOffset.UtcNow;
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio) { Now = () => now };
        fast.MeetFor(meeting, TimeSpan.FromMinutes(5));
        await fast.BringUpAsync();

        now += TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1);
        await fast.BringUpAsync();

        // Nobody added: once the pairing's group goes, nothing takes its place.
        Assert.Equal([$"host {GroupFor(meeting)}", "leave"], radio.Asked);
    }

    /// <summary>AngelDust's radio will not host at all (2026-12-03): after a few refusals the two swap who hosts.</summary>
    [Fact]
    public async Task A_device_whose_radio_will_not_host_joins_instead_for_the_other_to_host()
    {
        var radio = new CountingGroup { RefuseHost = true, RefuseJoin = true };
        var meeting = PairingMeeting(opens: true);
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio);
        fast.MeetFor(meeting, TimeSpan.FromMinutes(5));

        for (var pass = 0; pass < 7; pass++) await fast.BringUpAsync();

        var name = GroupFor(meeting);
        Assert.Equal(
            [$"host {name}", $"host {name}", $"host {name}", $"join {name}", $"join {name}", $"join {name}", $"host {name}"],
            radio.Asked);
    }

    [Fact]
    public async Task A_meeting_that_is_not_this_one_does_not_end_it()
    {
        var radio = new CountingGroup();
        var meeting = PairingMeeting(opens: true);
        var fast = new FastRadioService(new StoreCircleContacts(_store), new Someone("7RB9G-97RTG"), radio);
        fast.MeetFor(meeting, TimeSpan.FromMinutes(5));
        await fast.BringUpAsync();

        fast.EndMeeting(PairingMeeting(opens: true, rendezvous: "0000000000000000000000000"));
        await fast.BringUpAsync();

        Assert.Equal([$"host {GroupFor(meeting)}"], radio.Asked);
    }

    /// <summary>A radio that remembers every host, join and leave it was asked for, and can refuse either.</summary>
    private sealed class CountingGroup : IWifiDirectGroup
    {
        public bool RefuseHost { get; set; }

        public bool RefuseJoin { get; set; }

        public List<string> Asked { get; } = [];

        public string? Group { get; private set; }

        public bool IsSupported => true;

        public bool IsInGroup => Group is not null;

        public event Action<string>? Status { add { } remove { } }

        public event Action? GroupLost { add { } remove { } }

        public Task<WifiDirectCredentials?> HostAsync(CancellationToken cancellationToken = default) =>
            HostAsync(null, cancellationToken);

        public Task<WifiDirectCredentials?> HostAsync(
            WifiDirectCredentials? wanted, CancellationToken cancellationToken = default)
        {
            Asked.Add($"host {wanted?.NetworkName}");
            if (RefuseHost) return Task.FromResult<WifiDirectCredentials?>(null);
            Group = wanted?.NetworkName;
            return Task.FromResult(wanted);
        }

        public Task<bool> JoinAsync(
            WifiDirectCredentials credentials, CancellationToken cancellationToken = default)
        {
            Asked.Add($"join {credentials.NetworkName}");
            if (RefuseJoin) return Task.FromResult(false);
            Group = credentials.NetworkName;
            return Task.FromResult(true);
        }

        public Task LeaveAsync()
        {
            Asked.Add("leave");
            Group = null;
            return Task.CompletedTask;
        }
    }

    /// <summary>A radio that refuses to host until told otherwise, counting each time it is asked.</summary>
    private sealed class RefusingGroup : IWifiDirectGroup
    {
        public bool Refuse { get; set; } = true;

        public int Asked { get; private set; }

        public bool Hosting { get; private set; }

        public bool IsSupported => true;

        public bool IsInGroup => Hosting;

        public event Action<string>? Status { add { } remove { } }

        public event Action? GroupLost { add { } remove { } }

        public Task<WifiDirectCredentials?> HostAsync(CancellationToken cancellationToken = default) =>
            HostAsync(null, cancellationToken);

        public Task<WifiDirectCredentials?> HostAsync(
            WifiDirectCredentials? wanted, CancellationToken cancellationToken = default)
        {
            Asked++;
            Hosting = !Refuse;
            return Task.FromResult(Refuse ? null : wanted);
        }

        public int Joins { get; private set; }

        public Task<bool> JoinAsync(
            WifiDirectCredentials credentials, CancellationToken cancellationToken = default)
        {
            Joins++;
            return Task.FromResult(false);
        }

        public Task LeaveAsync() => Task.CompletedTask;
    }

    private sealed class Someone(string tag, byte[]? key = null) : IIdentityService
    {
        public string AetherTag { get; } = tag;

        public byte[] PublicKey { get; } = key ?? KeyFor(tag);

        public byte[] RoutingKey { get; } = KeyFor(tag + "-routing");

        public bool IsNewIdentity => false;

        public string ProtectionDescription => "a test";

        /// <summary>Never asked for in these tests — the radio signs nothing.</summary>
        public byte[] Sign(byte[] data) => throw new NotSupportedException();

        /// <summary>A key that is always the same for a given tag, so two phones can agree in a test.</summary>
        internal static byte[] KeyFor(string tag) =>
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tag));
    }

    /// <summary>A radio that does nothing but remember what it was asked to do.</summary>
    private sealed class WatchedGroup : IWifiDirectGroup
    {
        public bool IsSupported => true;

        public bool Hosted { get; private set; }

        public bool Joined { get; private set; }

        public string? Group { get; private set; }

        public event Action<string>? Status { add { } remove { } }

        public event Action? GroupLost { add { } remove { } }

        public Task<WifiDirectCredentials?> HostAsync(CancellationToken cancellationToken = default) =>
            HostAsync(null, cancellationToken);

        public Task<WifiDirectCredentials?> HostAsync(
            WifiDirectCredentials? wanted, CancellationToken cancellationToken = default)
        {
            Hosted = true;
            Group = wanted?.NetworkName;
            return Task.FromResult(wanted);
        }

        public Task<bool> JoinAsync(
            WifiDirectCredentials credentials, CancellationToken cancellationToken = default)
        {
            Joined = true;
            Group = credentials.NetworkName;
            return Task.FromResult(true);
        }

        public Task LeaveAsync() => Task.CompletedTask;
    }
}
