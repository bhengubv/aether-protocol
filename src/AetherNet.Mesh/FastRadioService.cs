// SPDX-License-Identifier: MIT

using AetherNet.Rendezvous;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AetherNet.Mesh;

/// <summary>
/// Brings the fast radio up, from the contact list alone.
///
/// <para>
/// The thing that took longest to see is that discovery was never needed. Two phones that have added
/// each other already hold everything required to meet: both AetherTags, so both compute the same
/// answer about who hosts, and the host's public key, so both derive the same network name and
/// passphrase. There is nothing to find out. Every earlier attempt failed trying to learn something
/// both phones already knew — service discovery could not complete, and sending credentials over the
/// link needed the link the credentials were for.
/// </para>
///
/// <para>
/// So this asks no radio anything. It reads the contact list, works out whether this phone hosts, and
/// either creates that group or joins it. It runs at start-up and whenever the contact list changes,
/// which are the only two moments the answer can differ.
/// </para>
///
/// <para>
/// It runs wherever the Wi-Fi Direct radio is: in an app that runs its own radios, fed from that app's
/// address book, and in AetherNetService, fed from the contacts a connected app hands over. It used to
/// live in the app alone, so once the radios moved into AetherNetService nothing formed the group at all.
/// </para>
/// </summary>
public sealed class FastRadioService : IDisposable
{
    private readonly ICircleContacts _circle;
    private readonly IIdentityService _me;
    private readonly IWifiDirectGroup _group;

    /// <summary>Every radio on the phone, so a meeting reaches all of them and not just one.</summary>
    private readonly IRadioMesh? _mesh;

    /// <summary>Whether a contact is linked right now, on any radio — who is actually here.</summary>
    private readonly Func<string, bool> _isHere;
    private readonly ILogger<FastRadioService> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _currentGroup;

    /// <summary>The contact the group is formed with, kept while nobody is here — see <see cref="MeetingHost"/>.</summary>
    private string? _hostTag;
    private bool _disposed;
    private int _keepingUp;

    /// <summary>
    /// How often to check we are still where we should be.
    /// <para>
    /// The joiner can be ready before the host is — measured: one phone tried to join five seconds
    /// before the other had finished creating the group, and with nothing retrying, that was the end
    /// of it until somebody restarted the app. Neither phone can know when the other became ready, so
    /// the answer is simply to keep asking.
    /// </para>
    /// </summary>
    private static readonly TimeSpan KeepUpEvery = TimeSpan.FromSeconds(8);

    /// <param name="circle">Whom this phone has added.</param>
    /// <param name="mesh">
    ///   Every radio on the phone. When given, each pass also meets every contact on the shared Wi-Fi and points the
    ///   other radios at the group's peer. AetherNetService leaves it out: its <c>RadioMeeting</c> does that already.
    /// </param>
    /// <param name="isReachable">
    ///   Whether a contact is linked right now. Defaults to <paramref name="mesh"/>'s answer, and to nobody when there
    ///   is no mesh.
    /// </param>
    public FastRadioService(ICircleContacts circle, IIdentityService me, IWifiDirectGroup group,
        ILogger<FastRadioService>? logger = null, IRadioMesh? mesh = null, Func<string, bool>? isReachable = null)
    {
        _mesh = mesh;
        _circle = circle ?? throw new ArgumentNullException(nameof(circle));
        _me = me ?? throw new ArgumentNullException(nameof(me));
        _group = group ?? throw new ArgumentNullException(nameof(group));
        _isHere = isReachable ?? (mesh is not null ? mesh.IsReachable : static _ => false);
        _log = logger ?? NullLogger<FastRadioService>.Instance;

        _circle.Changed += OnContactsChanged;

        // A group that goes away has to come back, and the radio cannot decide that for itself — it
        // does not know who belongs in one. Waiting for somebody to open the app and tap something is
        // how a mesh ends up looking unreliable when the radio was fine all along.
        _group.GroupLost += OnGroupLost;
    }

    /// <summary>Running commentary, for the radio log.</summary>
    public event Action<string>? Trace;

    /// <summary>The clock the hosting pause runs on; the test's own where a test sets it.</summary>
    internal Func<DateTimeOffset> Now { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>Hosting refused this many times in a row, since it last worked.</summary>
    private int _hostRefusals;

    /// <summary>When hosting is asked of the radio again, after it was refused.</summary>
    private DateTimeOffset _hostAgainAt = DateTimeOffset.MinValue;

    /// <summary>
    /// How long to leave the radio alone after it refused to host this many times in a row: one pass, then doubling,
    /// up to ten minutes.
    /// </summary>
    /// <remarks>
    /// It was asked again every pass. A radio that refuses every time — AngelDust's, on Circle OS, answered "Busy" to
    /// every createGroup — was asked 2,622 times in three hours, each try making and dropping the framework's objects,
    /// until AetherNetService ran out of memory and died (2026-12-03, every two and a half to three hours, a dozen
    /// times). Asked less often, it still comes up the moment the radio will host; a success resets the pause.
    /// </remarks>
    internal static TimeSpan HostPauseAfter(int refusals)
        => refusals <= 0 ? TimeSpan.Zero
            : TimeSpan.FromTicks(Math.Min(KeepUpEvery.Ticks << Math.Min(refusals - 1, 20), MaxHostPause.Ticks));

    private static readonly TimeSpan MaxHostPause = TimeSpan.FromMinutes(10);

    /// <summary>What this phone is doing right now, in words a person could read.</summary>
    public string State { get; private set; } = "not started";

    /// <summary>What was last said, so saying it again changes nothing.</summary>
    private string _said = "";

    /// <summary>
    /// Say something, once.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This loop runs every few seconds forever, and while a phone has nobody added it has the same
    /// thing to report every time. Written out each pass, that is two lines every eight seconds, and
    /// Android's log daemon responds by evicting the tag — <c>chatty: WifiP2pService expire 58
    /// lines</c>. It does not throttle the noise, it drops whatever the buffer needs to lose.
    /// </para>
    /// <para>
    /// Measured 2026-08-25: the app's entire buffer held 98 lines, nearly all of them this one
    /// sentence, and the Wi-Fi Direct lines that would have shown whether a group formed had already
    /// been expired out of it. I read that absence twice and reported a working radio as broken. A log
    /// that eats itself is worse than no log, because it looks like evidence.
    /// </para>
    /// <para>
    /// The screen still updates every pass — <see cref="State"/> and <see cref="Trace"/> are set
    /// unconditionally. Only the writing-down is suppressed, and only while nothing has changed.
    /// </para>
    /// </remarks>
    private void T(string message)
    {
        State = message;
        Trace?.Invoke(message);

        if (string.Equals(message, _said, StringComparison.Ordinal)) return;
        _said = message;
        _log.LogInformation("[FastRadio] {Message}", message);
    }

    /// <summary>
    /// Who this phone forms the Circle's group with: the lowest-sorting contact who is actually here — see
    /// <see cref="MeetingHost.Choose"/> — and whichever of the two sorts lower hosts it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately not pairwise. A phone can only be in one Wi-Fi Direct group at a time, so a
    /// per-pair answer would have a phone with two contacts trying to be in two groups. One host for
    /// the Circle means a third phone joining computes the same credentials the second one did, and
    /// they all end up in the same group.
    /// </para>
    /// <para>
    /// It used to be the lowest-sorting contact whether or not they were anywhere near. On a P30 whose
    /// contacts included an absent Redmi that sorted lowest, that meant a group for somebody not there,
    /// while the Pixel beside it waited on a group nobody was forming (2026-09-30). The contacts actually
    /// here come first now; with nobody here, the choice stays where it was.
    /// </para>
    /// </remarks>
    private CircleContact? HostContact()
    {
        var contacts = _circle.Contacts;
        var tags = new List<string>(contacts.Count);
        foreach (var contact in contacts)
        {
            // A tag is all this needs, and demanding mutuality as well was circular. Becoming mutual
            // requires their add-request to arrive; their add-request travels over the radio; the
            // radio needs a group; the group needs a host chosen HERE. So two phones that had never
            // met sat forever, each one added by the other, each one refusing to form the group that
            // was the only way to finish adding. Measured on a clean pair: both said "nobody added
            // yet — the group forms as soon as there is somebody to form it with", with the other
            // person plainly in the contact list.
            //
            // Adding somebody is a decision to associate with them. Their half of it is a fact about
            // the conversation, not a precondition for switching a radio on.
            //
            // And their key is not one either — which is the same circle again, one layer down. Who
            // hosts is decided by comparing two tags, and the host builds the group out of its OWN
            // key, which it always has. Requiring the contact's key HERE meant a phone that had been
            // given a tag and nothing else never even reached the question, so the lower-tagged phone
            // never hosted, so the group that was the only way to learn the key never formed.
            //
            // Measured on this pair: both added by typed tag, both showed "waiting for them", and
            // neither radio started a single P2P operation — the framework logs were empty, because
            // nothing had asked them for anything.
            if (contact.Tag is { Length: > 0 }) tags.Add(contact.Tag);
        }

        _hostTag = MeetingHost.Choose(tags, _isHere, _hostTag);
        if (_hostTag is null) return null;

        foreach (var contact in contacts)
            if (string.Equals(contact.Tag, _hostTag, StringComparison.Ordinal)) return contact;

        return null;
    }

    /// <summary>
    /// Keep the fast radio up for as long as the app is running.
    ///
    /// <para>
    /// Idempotent and cheap: when the phone is already in the right group this does nothing at all.
    /// It exists because there is no moment either phone can point to and say "the other one is ready
    /// now" — so rather than trying to be clever about timing, both sides simply keep asking until
    /// they are in the same group.
    /// </para>
    /// </summary>
    public void KeepUp(CancellationToken cancellationToken = default)
    {
        if (_disposed || Interlocked.Exchange(ref _keepingUp, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            while (!_disposed && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // Held for as long as the app is running, and measured rather than assumed.
                    //
                    // It was torn down after 45s idle, to spare the phone's own Wi-Fi. The numbers that
                    // justified that were taken on a handset whose Wi-Fi was switched off, and are
                    // wrong. Measured properly, on two healthy phones with the group up on 2437 while
                    // both stations sat on 5500: the client goes from 21ms to 39ms average and the host
                    // from 15ms to 23ms, and NEITHER station drops. That is a real cost and a small one.
                    //
                    // Tearing down cost far more than it saved: a phone whose radio is down cannot be
                    // told it has an incoming call, so every call to an idle phone rang out. A doubling
                    // of ping latency is worth paying to be reachable.
                    await BringUpAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { _log.LogDebug(ex, "[FastRadio] keep-up"); }

                try { await Task.Delay(KeepUpEvery, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            Interlocked.Exchange(ref _keepingUp, 0);
        }, CancellationToken.None);
    }

    /// <summary>
    /// Say that something needs the fast radio now — a message to send, a call, a transfer.
    /// </summary>
    /// <remarks>
    /// Cheap and idempotent; call it whenever traffic appears. The link comes up if it is not up and
    /// the clock restarts, so a conversation keeps it alive without anybody managing it.
    /// </remarks>
    public void Wake()
    {
        _wantedUntil = DateTimeOffset.UtcNow + HoldFor;
        if (_disposed || _group.IsInGroup) return;

        _ = Task.Run(async () =>
        {
            try { await BringUpAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log.LogDebug(ex, "[FastRadio] wake"); }
        });
    }

    /// <summary>Whether anything has wanted the link recently enough to keep holding it.</summary>
    private bool Wanted => DateTimeOffset.UtcNow < _wantedUntil;

    /// <summary>
    /// Put the radio away when nobody has needed it for a while.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the difference between a connection and a residence. Holding a Wi-Fi Direct group
    /// permanently makes the phone an access point that beacons around the clock, and on this hardware
    /// the host loses its own Wi-Fi for as long as it does — measured, the station went to
    /// "DISCONNECTED, Frequency: -1MHz" and the other phone's latency to its gateway went from 4ms to
    /// 836ms. All of that to carry nothing, because most of the time there is nothing to carry.
    /// </para>
    /// <para>
    /// The cost is a few seconds before the first packet of a new conversation. That is a tick
    /// appearing a moment later, or a ring taking slightly longer — against a radio the phone gets to
    /// keep the rest of the day.
    /// </para>
    /// </remarks>
    private async Task DropIfIdleAsync()
    {
        if (!_group.IsInGroup || _currentGroup is null) return;

        T("nothing needs the fast radio — putting it away so this phone gets its Wi-Fi back");
        _currentGroup = null;
        await _group.LeaveAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// How long the link is held after the last thing that wanted it.
    /// </summary>
    /// <remarks>
    /// Long enough to cover the gaps in a conversation — nobody types continuously — and short enough
    /// that a phone put down in a pocket is not still running an access point ten minutes later.
    /// </remarks>
    private static readonly TimeSpan HoldFor = TimeSpan.FromSeconds(45);

    private DateTimeOffset _wantedUntil = DateTimeOffset.MinValue;

    /// <summary>
    /// How many refused joins before a phone that was told to join hosts instead.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The tags decide who hosts, and they decide it without asking whether the radio can. A phone
    /// whose driver refuses to create a group at every channel on the ladder returned null, said "could
    /// not create the group", and tried again the same way for as long as the app ran — while the other
    /// phone sat in the join branch, perfectly able to host, and was never asked. Neither of the two
    /// phones here has ever done that, which is exactly why it went unnoticed.
    /// </para>
    /// <para>
    /// So the tag ordering is a first answer rather than a final one. The phone it chose gets its whole
    /// attempt, and only when that has actually failed does the other take over. Nothing is negotiated
    /// and nothing new is on the wire: a radio that can host succeeds on the first pass, so the joiner
    /// never reaches this count and the stand-in never happens.
    /// </para>
    /// </remarks>
    private const int StandInAfter = 3;

    /// <summary>Refused joins in a row, as the phone the tags told to join.</summary>
    private int _joinsRefused;

    /// <summary>Failed joins in a row, in any role, at the group named in <see cref="_joinTarget"/>.</summary>
    private int _joinFailures;

    /// <summary>The group the failed joins were at: a different group starts the count again.</summary>
    private string? _joinTarget;

    /// <summary>When the group is knocked at again, after the joins failed.</summary>
    private DateTimeOffset _joinAgainAt = DateTimeOffset.MinValue;

    /// <summary>
    /// How long to leave a group alone after this many failed joins in a row: the first ones at once — they are what makes
    /// the phone the tags told to join stand in to host (<see cref="StandInAfter"/>) — then a pause that grows as hosting's
    /// does, up to ten minutes.
    /// </summary>
    /// <remarks>
    /// A phone whose own radio will not host joins its peer's group, and if the peer cannot host either there is no group to
    /// join. It knocked every pass regardless: PixieDust, 5 December, "joinGroup failed (Busy)" every eight seconds for an
    /// hour and a half, 444 an hour, each knock the framework's objects made and dropped — the pattern that ran AngelDust
    /// out of memory when it was hosting that was asked every pass (<see cref="HostPauseAfter"/>). Knocked at less often,
    /// it still gets in soon after the group comes up; a join that works resets the pause.
    /// </remarks>
    internal static TimeSpan JoinPauseAfter(int failures)
        => failures < StandInAfter ? TimeSpan.Zero : HostPauseAfter(failures - StandInAfter + 1);

    /// <summary>Set when this phone was told to host and the radio would not, at any channel.</summary>
    private bool _cannotHost;

    /// <summary>
    /// Host the Circle's group, or join it. Safe to call as often as you like — it does nothing when
    /// the phone is already where it should be.
    /// </summary>
    public async Task BringUpAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !_group.IsSupported) return;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A pairing holds the radio for its few minutes, ahead of the Circle — and ahead of "nobody added yet"
            // below, because the device being added has nobody added yet.
            if (_oneOff is { } held)
            {
                if (Now() < held.Until)
                {
                    await HoldOneOffAsync(held, cancellationToken).ConfigureAwait(false);
                    return;
                }

                _oneOff = null;
            }

            if (_oneOffGroup is { } over)
            {
                // The pairing is over: its group is let go, and the Circle's comes back below — or, with nobody added,
                // nothing does, which is right for a device nobody is meeting.
                _oneOffGroup = null;
                if (string.Equals(_currentGroup, over, StringComparison.Ordinal))
                {
                    _currentGroup = null;
                    T($"the pairing is over — leaving {over}");
                    await _group.LeaveAsync().ConfigureAwait(false);
                }
            }

            var peer = HostContact();
            if (peer is null)
            {
                T("nobody added yet — the group forms as soon as there is somebody to form it with");
                return;
            }

            // The network everyone is already on is pairwise, so meet EVERY added peer over it — every
            // pass, and regardless of what Wi-Fi Direct is doing below. Wi-Fi Direct can host only ONE
            // group for the whole Circle, so on its own the phone only ever reached the one peer the tags
            // elected to host; this is what lets two phones on the same Wi-Fi reach each other even when
            // some third, absent contact sorts lowest and would otherwise be the only one met. Idempotent
            // — the transport leaves a rendezvous it is already keeping alone. Kept ahead of the "already
            // in the group" shortcut below, so it runs even once Wi-Fi Direct has settled.
            if (_mesh is not null)
                foreach (var c in _circle.Contacts)
                    if (c.Tag is { Length: > 0 } && Meeting.With(_me.AetherTag, c.Tag) is { } m)
                        _mesh.MeetPeer(m);

            // Everyone in the Circle derives from the same phone's key, so everyone lands on the same
            // group. Whether that phone is this one only changes whether we create it or join it.
            var iHost = GroupRole.HostsTheGroup(_me.AetherTag, peer.Tag);
            var hostKey = iHost ? _me.PublicKey : peer.PublicKey;

            // Two ways to the same door, and both phones have to choose the same one.
            //
            // The stronger door is derived from the host's key: nobody who has not been given that key
            // can compute it. The other is derived from the two tags, which both phones certainly hold
            // the moment one has added the other — and it is what makes a typed tag work at all, since
            // a tag is a hash of a key and cannot be turned back into one. Without it a phone holding
            // only a tag had nowhere to go, and waited for a key that could only arrive over the link
            // it was trying to build. See Meeting.
            //
            // WHICH door has to be answered the same way on both handsets, and "do I have their key"
            // is not that question — the host has its own key and the joiner does not, so each would
            // answer for itself and they would stand at different doors. Measured: one hosting
            // DIRECT-612K452N1 while the other knocked at DIRECT-S2YY2QM37.
            //
            // So the question is whether the two of them have exchanged keys AT ALL, which flips on
            // both phones at the same moment: their key is here, and they have added us back, which
            // they could only have done by reaching us.
            var settled = peer.PublicKey is { Length: > 0 } && peer.AddedByThem;

            var credentials = settled
                ? GroupCredentials.ForHost(hostKey)
                : GroupCredentials.ForMeeting(Meeting.With(_me.AetherTag, peer.Tag));

            if (!WifiDirectCredentials.IsUsable(credentials))
            {
                T($"cannot work out where to meet {peer.Tag}");
                return;
            }

            var firstTime = !settled;

            // Ask the radio, do not trust what we remember. A join that was accepted and then failed
            // to form would otherwise be recorded as done and never tried again.
            if (string.Equals(_currentGroup, credentials!.NetworkName, StringComparison.Ordinal)
                && _group.IsInGroup)
                return;   // genuinely where we should be

            _currentGroup = null;

            // Every other radio is told the same thing at the same time, in terms it can use. Wi-Fi
            // puts the rendezvous on a multicast group, LoRa will put it in an address; none of them
            // waits on Wi-Fi Direct, and Wi-Fi Direct waits on none of them.
            // Every radio is told the same thing at the same time, in terms it can use. Wi-Fi puts
            // the rendezvous on a multicast group, LoRa will put it in an address; none of them waits
            // on Wi-Fi Direct, and Wi-Fi Direct waits on none of them.
            if (Meeting.With(_me.AetherTag, peer.Tag) is { } meeting) _mesh?.Link(meeting);

            // Who the tags chose, then whether the radio can actually deliver it. A phone told to host
            // that could not — its radio refused every channel, or hosting would cost it the Wi-Fi it is
            // on — joins instead; a phone told to join that cannot get in hosts instead. See
            // StandInAfter and IWifiDirectGroup.CanHostWithoutLosingWifi.
            //
            // The Wi-Fi cost is the case the tags alone got wrong: the lower tag can be the phone whose
            // station sits on a DFS channel, so owning the group drops its internet and leaves a fragile
            // link — while the higher-tagged peer could have hosted without losing a thing. Read fresh
            // every pass, so a phone that moves off such a channel takes the role back on its own.
            var canKeepWifi = _group.CanHostWithoutLosingWifi;
            var standingIn = !iHost && _joinsRefused >= StandInAfter;
            var hosting = GroupRole.HostsTheGroup(iHost, canKeepWifi, _cannotHost, standingIn);

            if (hosting && Now() < _hostAgainAt)
            {
                // Refused last time: the radio is left alone until the pause is over (HostPauseAfter).
                return;
            }

            if (hosting)
            {
                T(standingIn
                    ? $"{peer.Tag} should be hosting {credentials!.NetworkName} and is not — hosting it here instead"
                    : firstTime
                        ? $"hosting {credentials!.NetworkName} — where {peer.Tag} will look for us the first time"
                        : $"hosting {credentials!.NetworkName} for the Circle");
                var hosted = await _group.HostAsync(credentials, cancellationToken).ConfigureAwait(false);
                _currentGroup = hosted is null ? null : credentials.NetworkName;

                if (hosted is null)
                {
                    // Only the phone the tags chose stands down. A stand-in that fails simply keeps
                    // trying: if it gave up too, both ends would be joining a group nobody hosts — but
                    // after a pause that grows with each refusal, not on every pass.
                    if (iHost) _cannotHost = true;
                    _hostRefusals++;
                    var pause = HostPauseAfter(_hostRefusals);
                    _hostAgainAt = Now() + pause;
                    T(iHost
                        ? $"could not create the group — this radio refused every channel, so the other phone will be left to host (asked again in {pause.TotalSeconds:0} s)"
                        : $"could not create the group (asked again in {pause.TotalSeconds:0} s)");
                }
                else
                {
                    _cannotHost = false;
                    _joinsRefused = 0;
                    _hostRefusals = 0;
                    _hostAgainAt = DateTimeOffset.MinValue;
                    _joinFailures = 0;
                    _joinAgainAt = DateTimeOffset.MinValue;
                    T($"hosting {credentials.NetworkName} — anyone in the Circle can join it now");
                }
            }
            else
            {
                // A different group starts the count again; the same one, knocked at in vain, waits (JoinPauseAfter).
                if (!string.Equals(_joinTarget, credentials.NetworkName, StringComparison.Ordinal))
                {
                    _joinTarget = credentials.NetworkName;
                    _joinFailures = 0;
                    _joinAgainAt = DateTimeOffset.MinValue;
                }

                if (Now() < _joinAgainAt) return;

                T(iHost && !canKeepWifi
                    ? $"hosting here would drop this phone's own Wi-Fi — {peer.Tag} can host without that, so joining {credentials.NetworkName}"
                    : _cannotHost
                        ? $"this radio will not host, so {peer.Tag} has to — joining {credentials.NetworkName}"
                        : $"{peer.Tag} hosts {credentials.NetworkName} — joining");
                var joined = await _group.JoinAsync(credentials, cancellationToken).ConfigureAwait(false);
                _currentGroup = joined ? credentials.NetworkName : null;

                // Counted only for the phone the tags told to join. The one that stood down from
                // hosting must keep waiting for its peer rather than taking the role back.
                if (!iHost) _joinsRefused = joined ? 0 : _joinsRefused + 1;

                var wait = TimeSpan.Zero;
                if (joined)
                {
                    _joinFailures = 0;
                    _joinAgainAt = DateTimeOffset.MinValue;
                }
                else
                {
                    wait = JoinPauseAfter(++_joinFailures);
                    _joinAgainAt = Now() + wait;
                }

                T(joined
                    ? $"on {credentials.NetworkName} with {peer.Tag} — the fast radio is up"
                    : wait > TimeSpan.Zero
                        ? $"{credentials.NetworkName} is not up yet — knocked at again in {wait.TotalSeconds:0} s"
                        : $"{credentials.NetworkName} is not up yet — trying again shortly");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _currentGroup = null;
            _log.LogWarning(ex, "[FastRadio] Could not bring the fast radio up");
            T("could not bring the fast radio up");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A meeting the radio holds for a while instead of the Circle's group — a pairing — and until when.
    /// </summary>
    private volatile OneOff? _oneOff;

    /// <summary>The group a one-off meeting formed, so it is let go once the meeting is over.</summary>
    private string? _oneOffGroup;

    private sealed class OneOff(Meeting meeting, DateTimeOffset until)
    {
        public Meeting Meeting { get; } = meeting;
        public DateTimeOffset Until { get; } = until;

        /// <summary>Hosting or joining refused, in a row, in the role this end holds now.</summary>
        public int Refused { get; set; }

        /// <summary>Swapped roles: hosting where the meeting said join, or joining where it said host.</summary>
        public bool Swapped { get; set; }
    }

    /// <summary>
    /// Hold Wi-Fi Direct for one meeting, for a while, instead of the Circle's group: two devices that are not each
    /// other's contacts — a pairing — meet device to device on a group derived from their meeting alone, the one that
    /// opens it hosting. When it is over (<paramref name="forHowLong"/>, or <see cref="EndMeeting"/>), the radio goes
    /// back to the Circle's group.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The Circle's group is formed from the contact list, so on its own it can never be a pairing's: the device being
    /// added has no contacts yet, and the one adding it does not have it as one. A phone is in one group at a time, so
    /// for these few minutes the Circle's group gives way, and contacts reach this phone on the other radios meanwhile.
    /// </para>
    /// <para>
    /// The group's name and passphrase come from the meeting (<see cref="GroupCredentials.ForMeeting"/>), and a pairing's
    /// meeting from the code one device shows: only a device that was shown it can work out where to go.
    /// </para>
    /// </remarks>
    public void MeetFor(Meeting meeting, TimeSpan forHowLong)
    {
        if (_disposed || !_group.IsSupported) return;
        _oneOff = new OneOff(meeting, Now() + forHowLong);
        T($"meeting a device being paired at {GroupCredentials.ForMeeting(meeting)?.NetworkName ?? "nowhere"} for up to {forHowLong.TotalMinutes:0.#} min");
        Kick("bring the pairing's group up");
    }

    /// <summary>The one-off meeting is over: let its group go and go back to the Circle's.</summary>
    public void EndMeeting(Meeting meeting)
    {
        if (_oneOff is not { } held || !string.Equals(held.Meeting.Rendezvous, meeting.Rendezvous, StringComparison.Ordinal)) return;
        _oneOff = null;
        Kick("go back to the Circle's group after the pairing");
    }

    // At once rather than at the next pass — where the radio is being kept up at all (Wi-Fi Direct switched on).
    private void Kick(string what)
    {
        if (_disposed || Volatile.Read(ref _keepingUp) == 0) return;
        _ = Task.Run(async () =>
        {
            try { await BringUpAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log.LogDebug(ex, "[FastRadio] {What}", what); }
        });
    }

    /// <summary>
    /// A one-off meeting, ahead of the Circle: the device that opens hosts and the other joins, until either has been
    /// refused <see cref="StandInAfter"/> times — then they swap. AngelDust's radio will not host at all (2026-12-03),
    /// and a pairing lasts minutes, not the hours the Circle's stand-in has.
    /// </summary>
    private async Task HoldOneOffAsync(OneOff held, CancellationToken cancellationToken)
    {
        var credentials = GroupCredentials.ForMeeting(held.Meeting);
        if (!WifiDirectCredentials.IsUsable(credentials))
        {
            T("cannot work out where to meet the device being paired");
            return;
        }

        var name = credentials!.NetworkName;
        if (string.Equals(_currentGroup, name, StringComparison.Ordinal) && _group.IsInGroup) return;
        _currentGroup = null;

        var hosting = held.Meeting.IStart != held.Swapped;
        bool up;
        if (hosting)
        {
            T($"hosting {name} for the device being paired");
            up = await _group.HostAsync(credentials, cancellationToken).ConfigureAwait(false) is not null;
        }
        else
        {
            T($"joining {name}, where the device being paired is");
            up = await _group.JoinAsync(credentials, cancellationToken).ConfigureAwait(false);
        }

        if (up)
        {
            _currentGroup = name;
            _oneOffGroup = name;
            held.Refused = 0;
            T(hosting ? $"hosting {name} — the device being paired can join it now" : $"on {name} with the device being paired");
            return;
        }

        if (++held.Refused >= StandInAfter)
        {
            held.Swapped = !held.Swapped;
            held.Refused = 0;
            T($"{name} did not come up — {(hosting ? "joining it instead, for the other device to host" : "hosting it here instead")}");
        }
        else
        {
            T($"{name} is not up yet — trying again shortly");
        }
    }

    /// <summary>The group dropped. Work out where we should be and go back there.</summary>
    private void OnGroupLost()
    {
        if (_disposed) return;
        _currentGroup = null;
        _ = Task.Run(async () =>
        {
            // A moment's grace: the radio has just torn the interface down, and asking it to build a
            // group while it is doing that is how you get BUSY back.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                await BringUpAsync().ConfigureAwait(false);
            }
            catch (Exception ex) { _log.LogDebug(ex, "[FastRadio] rebuild after the group dropped"); }
        });
    }

    /// <summary>
    /// Somebody was added or removed. That can change who hosts, so the answer is worked out again.
    /// </summary>
    private void OnContactsChanged()
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            try { await BringUpAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log.LogDebug(ex, "[FastRadio] rebuild after contact change"); }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _circle.Changed -= OnContactsChanged;
        _group.GroupLost -= OnGroupLost;
        _gate.Dispose();
    }
}
