// SPDX-License-Identifier: MIT
using AetherNet.Mesh;
using AetherNetNodeService;
using AetherNetNodeService.Host;
using AetherNet.Rendezvous;
using Microsoft.Extensions.Logging;

namespace AetherNetService;

/// <summary>
/// Tells AetherNetService's radios whom to keep reachable, from the contacts a connected app hands over. Every
/// contact is met on the network both phones are already on (<see cref="IRadioMesh.MeetPeer"/>), re-asserted every
/// half-minute: meeting is idempotent, and a rendezvous that dropped is picked back up.
///
/// <para>
/// The pair-by-pair radios meet one contact, chosen by <see cref="MeetingHost.Choose"/> — the lowest-sorting one who
/// is actually here, the same rule on both phones. They are pointed again only when that choice changes or its
/// contact is not reachable; re-pointing them every pass while a link was up is what kept pulling them toward an
/// absent contact who happened to sort lowest.
/// </para>
///
/// <para>
/// The fast radio — the Circle's Wi-Fi Direct group — is formed by <see cref="FastRadioService"/>, which reads the
/// same contacts from here (<see cref="ICircleContacts"/>) and hears when they change.
/// </para>
/// </summary>
internal sealed class RadioMeeting : INodeMeeting, ICircleContacts, IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly IIdentityService _me;
    private readonly IRadioMesh _radio;
    private readonly INodeNearby? _nearby;
    private readonly string? _internet;
    private readonly ILogger? _log;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private readonly object _applying = new();
    private IReadOnlyList<NodeContact> _contacts = Array.Empty<NodeContact>();

    /// <summary>Whom the pair-by-pair radios point at now.</summary>
    private string? _host;

    /// <summary>Which radios could be used on the last pass, so a change — a permission just granted — is seen.</summary>
    private string _usable = "";

    /// <summary>The radios usable right now, by name, in the mesh's order.</summary>
    private string Usable()
    {
        var names = new List<string>();
        foreach (var r in _radio.Radios)
        {
            if (r.Available) names.Add(r.Name);
        }

        return string.Join(",", names);
    }

    /// <summary>The person's other devices, met on the network both are on just as contacts are.</summary>
    private readonly AetherNetNodeService.Host.Devices.OwnDevices? _own;

    /// <param name="nearby">The device's switch for its nearby radios; switched off, only the internet leg is kept up.</param>
    /// <param name="internetRadio">The internet leg's name in this system's radios, or null where there is none.</param>
    /// <param name="own">The person's other devices, kept reachable on the network both are on.</param>
    public RadioMeeting(
        IIdentityService me, IRadioMesh radio, ILogger<RadioMeeting>? log = null, INodeNearby? nearby = null, string? internetRadio = null,
        AetherNetNodeService.Host.Devices.OwnDevices? own = null)
    {
        _me = me ?? throw new ArgumentNullException(nameof(me));
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _nearby = nearby;
        _log = log;
        _internet = internetRadio;
        _own = own;
        if (_own is not null) _own.Changed += Apply;
        _timer = new Timer(_ => Apply(), null, Every, Every);
    }

    /// <summary>
    /// Meet each of the person's other devices on the network both are on. Only there: which contact the pair-by-pair
    /// radios point at is still decided among contacts alone, so pairing a device changes nothing about who they meet.
    /// </summary>
    private void MeetOwnDevices(string me)
    {
        if (_own is null) return;
        foreach (var device in _own.All)
        {
            if (Meeting.With(me, device.Tag) is { } meeting) _radio.MeetPeer(meeting);
        }
    }

    public void Meet(IReadOnlyList<NodeContact> contacts)
    {
        lock (_gate)
        {
            _contacts = contacts ?? Array.Empty<NodeContact>();
        }

        _log?.LogInformation("Keeping {Count} contact(s) reachable", _contacts.Count);
        Apply();
        Changed?.Invoke();   // the fast radio works out its group from these too
    }

    /// <inheritdoc />
    public IReadOnlyList<CircleContact> Contacts
    {
        get
        {
            IReadOnlyList<NodeContact> contacts;
            lock (_gate)
            {
                contacts = _contacts;
            }

            var list = new List<CircleContact>(contacts.Count);
            foreach (var contact in contacts)
            {
                if (contact.Tag.Value is { Length: > 0 } tag)
                    list.Add(new CircleContact(tag, contact.PublicKey, contact.Mutual));
            }

            return list;
        }
    }

    /// <inheritdoc />
    public event Action? Changed;

    private void Apply()
    {
        IReadOnlyList<NodeContact> contacts;
        lock (_gate)
        {
            contacts = _contacts;
        }

        // AetherNet switched off: no nearby radio is woken for anyone. The internet leg is all there is, so it is the
        // one kept up — brought up once a relay is known, if it was not when the service started.
        if (_nearby is { On: false })
        {
            if (_internet is not null && !_radio.IsLinked && _radio.Radios.Any(r => r.Name == _internet && r.Available))
                _radio.SelectRadio(_internet);
            return;
        }

        // The timer and a new contact list can both arrive at once; one pass at a time keeps _host honest.
        lock (_applying)
        {
            try
            {
                var me = _me.AetherTag;
                MeetOwnDevices(me);
                if (contacts.Count == 0) return;

                var tags = new List<string>(contacts.Count);
                foreach (var contact in contacts)
                {
                    var tag = contact.Tag.Value;
                    if (string.IsNullOrEmpty(tag)) continue;
                    tags.Add(tag);

                    if (Meeting.With(me, tag) is { } meeting)
                    {
                        _radio.MeetPeer(meeting);
                    }
                }

                var host = MeetingHost.Choose(tags, _radio.IsReachable, _host);
                if (host is null) return;

                var usable = Usable();
                var usableChanged = !string.Equals(usable, _usable, StringComparison.Ordinal);
                _usable = usable;

                // Already with them, and no radio has come or gone since: leave the radios alone. A radio that has
                // just become usable — its permission granted while the service ran — is pointed at them too, or
                // it would sit idle until the host changed.
                if (host == _host && _radio.IsReachable(host) && !usableChanged) return;

                if (Meeting.With(me, host) is { } hostMeeting)
                {
                    if (host != _host) _log?.LogInformation("Radios now meet {Host} (was {Before})", host, _host ?? "nobody");
                    _host = host;
                    _radio.Link(hostMeeting);
                }
            }
            catch (Exception ex)
            {
                // On a timer thread with nobody to throw to; the next pass tries again.
                _log?.LogWarning(ex, "Could not bring the radios to the contacts");
            }
        }
    }

    public void Dispose() => _timer.Dispose();
}
