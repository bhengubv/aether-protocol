// SPDX-License-Identifier: MIT
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AetherNet.Identity;
using AetherNet.Mesh;
using AetherNet.Messaging;
using AetherNet.Messaging.Models;
using AetherNet.Security.Sync;
using Microsoft.Extensions.Logging;

namespace AetherNetNodeService.Host.Devices;

/// <summary>A contact, as one of the person's devices hands it to another.</summary>
public sealed record PairedContact(string Tag, byte[]? PublicKey, string? Name);

/// <summary>The person's contacts, as pairing reads them on one device and adds them on the other.</summary>
public interface IPairedContacts
{
    /// <summary>The contacts on this device.</summary>
    IReadOnlyList<PairedContact> Export();

    /// <summary>Add the contacts another of the person's devices handed over.</summary>
    Task ImportAsync(IReadOnlyList<PairedContact> contacts, string fromDevice);
}

/// <summary>Why a pairing did not happen, in words the person can act on.</summary>
public sealed class PairingException(string message) : Exception(message);

/// <summary>
/// Pairs one of a person's devices with another, offline, with no account and no server (IDENTITY_AND_DATA_SOVEREIGNTY.md
/// §3): the new device shows a card, the device the person already has reads it and the person confirms there, and the
/// two exchange signed <see cref="DeviceLink"/>s. From then on the new device knows the person's devices and contacts.
/// </summary>
/// <remarks>
/// <para>
/// <b>How the two find each other.</b> Radios meet only at places worked out from two tags, and the new device knows
/// neither the other's tag nor anything else about it. So the card carries a secret, and both devices meet at a place
/// worked out from the new device's tag and that secret (<see cref="PairingCard.MeetAt"/>): the new device opens and
/// waits there, and the one that read the card goes to it — device to device over Wi-Fi Direct, and on the network
/// both may be on (<see cref="IOneOffMeetings"/>). The mesh seals everything between them, as for any contact, and
/// what the pairing itself carries is sealed again under the card (<see cref="PairingCard.Seal"/>).
/// </para>
/// <para>
/// <b>Who may pair.</b> The device that read the card proves it with the secret, which never went over the air: any
/// other device that happens to meet the new one cannot. The person confirms on that device, on AetherNetService's own
/// prompt, before it starts. The new device takes the first proof that holds and stops showing its card.
/// </para>
/// <para>
/// <b>What changes hands.</b> The device that read the card signs a link vouching for the new device, and hands over
/// the person's other devices (with the links vouching for them) and the person's contacts. The new device signs a
/// link vouching for it back. Each keeps all of it sealed (<see cref="OwnDevices"/>).
/// </para>
/// </remarks>
public sealed partial class DevicePairing : IDisposable
{
    /// <summary>The mesh message type a pairing message is sent as — for this device's own records only.</summary>
    public const string MessageType = "aether-device";

    /// <summary>
    /// What every pairing message begins with. The mesh carries no message type to the other side — what arrives says
    /// "text" whatever was sent — so a pairing message says what it is in its own bytes, as the add-back handshake's
    /// "XQ7F3KADD" does. AetherNetService keeps these to itself: no app sees one.
    /// </summary>
    public static ReadOnlySpan<byte> Prefix => "AETHERDEVICE\n"u8;

    /// <summary>Whether a message that arrived is a pairing message.</summary>
    public static bool IsPairing(ReadOnlySpan<byte> payload) => payload.StartsWith(Prefix);

    /// <summary>
    /// Whether <paramref name="data"/> is exactly what a device link signs (<see cref="DeviceLinkCodec.SignedBody"/>):
    /// its version, a device id, a 32-byte key and a time, and nothing else. A link is this device's word that another
    /// device is the person's own, so AetherNetService gives it only here, once the person has confirmed — and an app
    /// asking the node to sign bytes of this shape is refused.
    /// </summary>
    public static bool IsLinkBody(ReadOnlySpan<byte> data)
    {
        const int fixedPart = 1 + 2 + 32 + 8;
        if (data.Length < fixedPart || data[0] != DeviceLinkCodec.FormatVersion) return false;
        var idLength = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[1..3]);
        return data.Length == fixedPart + idLength;
    }

    /// <summary>
    /// Whether <paramref name="data"/> is what a device revocation signs: it begins with the revocation's own domain tag
    /// (<see cref="DeviceRevocationCodec.SignedBody"/>). Cutting one of the person's devices off is AetherNetService's to
    /// sign, when the person forgets it — never an app's.
    /// </summary>
    public static bool IsRevocationBody(ReadOnlySpan<byte> data) => data.StartsWith("aether-device-revocation-v1"u8);

    /// <summary>How long a card shown stays good.</summary>
    public static readonly TimeSpan CardLasts = TimeSpan.FromMinutes(5);

    /// <summary>How long the device that read the card waits for the new one to answer.</summary>
    /// <remarks>
    /// Three minutes: device to device, the two may have to swap who hosts the Wi-Fi Direct group before it comes up
    /// (<see cref="FastRadioService.MeetFor"/>) — AngelDust's radio will not host — and that alone can take a minute.
    /// </remarks>
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan TryAgainEvery = TimeSpan.FromSeconds(2);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly INodeIdentity _me;
    private readonly IMessagingService _messaging;
    private readonly IRadioMesh _radio;
    private readonly OwnDevices _devices;
    private readonly IPairedContacts? _contacts;
    private readonly Func<string, bool>? _ownerConfirmed;
    private readonly string _myName;
    private readonly ILogger? _log;
    private readonly IOneOffMeetings? _meetings;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Pending> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private readonly TimeSpan _answerWithin;
    private readonly TimeSpan _askAgainAfter;
    private Showing? _showing;

    /// <param name="ownerConfirmed">
    /// Takes the person's yes, given on AetherNetService's own prompt, for one thing — <see cref="NodeLockWords.AddDevice"/>
    /// on the device that reads a code, <see cref="NodeLockWords.PairThisDevice"/> on the one that shows it: true once
    /// for each yes. Both ends ask, so neither device can be paired on the quiet by whoever is holding it. Null where
    /// the service has no prompt of its own, and there the device's own sign-in is the check.
    /// </param>
    /// <param name="myName">What this device is called on the person's other devices.</param>
    /// <param name="answerWithin">How long to wait for the other device; <see cref="AnswerWithin"/> unless a test says.</param>
    /// <param name="meetings">
    /// Where the two devices meet: device to device over Wi-Fi Direct, and the network both may be on. Without it, the
    /// network alone (<see cref="IRadioMesh.MeetPeer"/>).
    /// </param>
    /// <param name="askAgainAfter">
    /// How long a device being caught up has to say it has the list before it is told again; <see cref="AskAgainAfter"/>
    /// unless a test says.
    /// </param>
    public DevicePairing(
        INodeIdentity me, IMessagingService messaging, IRadioMesh radio, OwnDevices devices, IPairedContacts? contacts,
        Func<string, bool>? ownerConfirmed, string myName, ILogger<DevicePairing>? log = null, TimeProvider? time = null,
        TimeSpan? answerWithin = null, IOneOffMeetings? meetings = null, TimeSpan? askAgainAfter = null)
    {
        _meetings = meetings;
        _answerWithin = answerWithin ?? AnswerWithin;
        _askAgainAfter = askAgainAfter ?? AskAgainAfter;
        _me = me ?? throw new ArgumentNullException(nameof(me));
        _messaging = messaging ?? throw new ArgumentNullException(nameof(messaging));
        _radio = radio ?? throw new ArgumentNullException(nameof(radio));
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _contacts = contacts;
        _ownerConfirmed = ownerConfirmed;
        _myName = string.IsNullOrWhiteSpace(myName) ? "Device" : myName.Trim();
        _log = log;
        _time = time ?? TimeProvider.System;
        _messaging.MessageReceived += OnReceived;

        // Meeting one of the person's devices is when to catch it up (DevicePairing.CatchUp.cs).
        _radio.PeerLinked += OnPeerLinked;
    }

    /// <summary>Raised when a pairing ends one way or the other, so a screen can say how.</summary>
    public event Action<PairingOutcome>? Ended;

    /// <summary>The person's other devices.</summary>
    public IReadOnlyList<OwnDevice> Devices => _devices.All;

    /// <summary>
    /// Show a card, so that a device the person already has can pair with this one, once the person has confirmed here.
    /// A new card replaces the last one.
    /// </summary>
    /// <remarks>
    /// Confirmed on this device as well as on the one that reads the card: a device left unlocked, or picked up, does not
    /// show a card that pairs it with someone else's phone.
    /// </remarks>
    /// <returns>The card, as the link its QR carries.</returns>
    /// <exception cref="PairingException">The person has not confirmed (<see cref="NodeLockWords.ConfirmFirst"/>); nothing is shown.</exception>
    public async Task<string> ShowCardAsync(CancellationToken cancellationToken = default)
    {
        if (_ownerConfirmed is { } confirmed && !confirmed(NodeLockWords.PairThisDevice))
            throw new PairingException(NodeLockWords.ConfirmFirst);

        var tag = await _me.GetOrMintAsync(cancellationToken).ConfigureAwait(false);
        var key = await _me.GetPublicKeyAsync(cancellationToken).ConfigureAwait(false);
        var card = PairingCard.New(tag, key);
        Showing? replaced;
        lock (_gate)
        {
            replaced = _showing;
            _showing = new Showing(card, _time.GetUtcNow() + CardLasts);
        }

        if (replaced is not null) EndMeeting(replaced.Card.MeetAt(newDevice: true));
        Meet(card.MeetAt(newDevice: true), CardLasts);
        _log?.LogInformation("Showing a pairing card for {Minutes} minutes", (int)CardLasts.TotalMinutes);
        return card.Format();
    }

    /// <summary>Stop showing the card, if one is shown.</summary>
    public void StopShowing()
    {
        Showing? stopped;
        lock (_gate)
        {
            stopped = _showing;
            _showing = null;
        }

        if (stopped is not null) EndMeeting(stopped.Card.MeetAt(newDevice: true));
    }

    // Device to device over Wi-Fi Direct and on the network both may be on, for as long as the pairing can last.
    private void Meet(AetherNet.Rendezvous.Meeting meeting, TimeSpan forHowLong)
    {
        if (_meetings is not null) _meetings.Meet(meeting, forHowLong);
        else _radio.MeetPeer(meeting);
    }

    private void EndMeeting(AetherNet.Rendezvous.Meeting meeting) => _meetings?.End(meeting);

    /// <summary>
    /// Pair with the device whose card this device read, once the person has confirmed here.
    /// </summary>
    /// <returns>The device, now one of the person's.</returns>
    /// <exception cref="PairingException">The card is not one, the person has not confirmed, or the device never answered.</exception>
    public async Task<OwnDevice> PairAsync(string cardText, CancellationToken cancellationToken = default)
    {
        if (!PairingCard.TryParse(cardText, out var card))
            throw new PairingException("That code is not a device's pairing code.");

        var myTag = (await _me.GetOrMintAsync(cancellationToken).ConfigureAwait(false)).Value;
        if (string.Equals(card.Tag.Value, myTag, StringComparison.OrdinalIgnoreCase))
            throw new PairingException("That is this device's own code.");

        if (_ownerConfirmed is { } confirmed && !confirmed(NodeLockWords.AddDevice))
            throw new PairingException(NodeLockWords.ConfirmFirst);

        var myKey = await _me.GetPublicKeyAsync(cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        var linkForThem = await SignLinkAsync(card.Tag.Value, card.PublicKey, now, cancellationToken).ConfigureAwait(false);

        var pending = new Pending(card, linkForThem, myTag, myKey);
        _pending[card.Tag.Value] = pending;
        var meeting = card.MeetAt(newDevice: false);
        try
        {
            Meet(meeting, _answerWithin);

            var request = new Wire
            {
                Kind = "pair",
                Tag = myTag,
                Key = Convert.ToBase64String(myKey),
                Name = _myName,
                Proof = Convert.ToBase64String(card.Proof("request", myTag, Convert.ToBase64String(myKey), card.Tag.Value)),
                Link = Convert.ToBase64String(linkForThem),
                Devices = _devices.All.Select(WireDevice.From).ToList(),
                Contacts = (_contacts?.Export() ?? []).Select(WireContact.From).ToList(),
            };

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(_answerWithin);

            var sending = SendUntilGoneAsync(card.Tag.Value, Sealed(card, "request", request), patience.Token);
            try
            {
                return await pending.Answered.Task.WaitAsync(patience.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                var reached = await sending.ConfigureAwait(false);
                throw new PairingException(reached
                    ? "The device was reached but did not answer. Show its pairing code again and scan it again."
                    : "The device could not be reached. Keep the two devices close together, show its code again and scan it again.");
            }
        }
        finally
        {
            _pending.TryRemove(KeyValuePair.Create(card.Tag.Value, pending));
            EndMeeting(meeting);
        }
    }

    /// <summary>
    /// Cut one of the person's devices off: forget it here, and tell the person's other devices — and the device itself
    /// — with a revocation signed by this one, so they forget it too (IDENTITY_AND_DATA_SOVEREIGNTY.md §3). A device
    /// that is away hears it the next time it meets any of the person's devices that has heard it (the catch-up).
    /// </summary>
    /// <returns>False when the tag was not one of the person's devices.</returns>
    public async Task<bool> ForgetAsync(string tag, CancellationToken cancellationToken = default)
    {
        if (_devices.Find(tag) is not { } device) return false;

        var myTag = (await _me.GetOrMintAsync(cancellationToken).ConfigureAwait(false)).Value;
        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        const string reason = "forgotten";
        var body = DeviceRevocationCodec.SignedBody(device.Tag, device.PublicKey, now, reason);
        var signature = await _me.SignAsync(body, cancellationToken).ConfigureAwait(false);
        var revocation = DeviceRevocationCodec.Serialize(new DeviceRevocation(device.Tag, device.PublicKey, now, reason, signature));

        var tellThem = _devices.All.Select(d => d.Tag).Where(t => !string.Equals(t, device.Tag, StringComparison.OrdinalIgnoreCase)).ToList();
        _devices.Revoke(device.Tag, device.PublicKey, now);
        _log?.LogInformation("Cut off {Device} ({Name}); telling {Count} other device(s)", device.Tag, device.Name, tellThem.Count);

        var wire = new Wire { Kind = "revoke", Tag = myTag, Link = Convert.ToBase64String(revocation) };
        foreach (var other in tellThem.Append(device.Tag)) _ = TellAsync(other, wire);
        return true;
    }

    /// <summary>Send to one of the person's devices in the background, for as long as an answer is waited for.</summary>
    private async Task TellAsync(string to, Wire wire)
    {
        try
        {
            using var patience = new CancellationTokenSource(_answerWithin);
            if (!await SendUntilGoneAsync(to, wire, patience.Token).ConfigureAwait(false))
                _log?.LogInformation("{Device} could not be told ({Kind}): it was not reached in time", to, wire.Kind);
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "{Device} could not be told ({Kind})", to, wire.Kind);
        }
    }

    private void OnReceived(object? sender, MeshMessage message)
    {
        // Hearing from one of the person's devices, about anything, is meeting it: catch it up.
        CatchUp(message.SenderUhid);

        if (!IsPairing(message.EncryptedContent)) return;

        // One device's messages are handled in the order they came, each after the one before has finished: a device's
        // catch-up must not overtake the pairing answer that tells this one who that device is.
        var from = message.SenderUhid ?? "";
        lock (_inOrder)
        {
            var before = _inOrder.TryGetValue(from, out var last) ? last : Task.CompletedTask;
            _inOrder[from] = before.ContinueWith(_ => HandleAsync(message), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    // The last message being handled from each device, so the next waits for it.
    private readonly Dictionary<string, Task> _inOrder = new(StringComparer.OrdinalIgnoreCase);

    private async Task HandleAsync(MeshMessage message)
    {
        try
        {
            var wire = JsonSerializer.Deserialize<Wire>(message.EncryptedContent.AsSpan(Prefix.Length), Json);
            switch (wire?.Kind)
            {
                case "pair":
                {
                    PairingCard? showing;
                    lock (_gate) showing = _showing?.Card;
                    if (showing is null)
                        _log?.LogWarning("A pairing request came from {Peer} while no pairing code was shown; ignored", message.SenderUhid);
                    else if (Opened(wire, showing, "request") is { } request)
                        await OnRequestAsync(message.SenderUhid, request).ConfigureAwait(false);
                    else
                        _log?.LogWarning("A pairing request from {Peer} was not sealed with this device's code; ignored", message.SenderUhid);
                    break;
                }
                case "paired":
                    if (_pending.TryGetValue(message.SenderUhid, out var pending) && Opened(wire, pending.Card, "answer") is { } answer)
                        await OnAnswerAsync(message.SenderUhid, answer).ConfigureAwait(false);
                    else
                        _log?.LogWarning("A pairing answer from {Peer} was not sealed with a code read here; ignored", message.SenderUhid);
                    break;
                case "added":
                    await OnAddedAsync(message.SenderUhid, wire).ConfigureAwait(false);
                    break;
                case "revoke":
                    await OnRevokeAsync(message.SenderUhid, wire).ConfigureAwait(false);
                    break;
                case "devices":
                    await OnDevicesAsync(message.SenderUhid, wire).ConfigureAwait(false);
                    break;
                case "have":
                    OnHave(message.SenderUhid, wire);
                    break;
            }
        }
        catch (Exception ex)
        {
            // Never Debug: a pairing that dies here dies silently on both devices otherwise.
            _log?.LogWarning(ex, "A pairing message from {Peer} could not be read", message.SenderUhid);
        }
    }

    /// <summary>On the new device: the device that read the card asks to pair.</summary>
    private async Task OnRequestAsync(string from, Wire request)
    {
        PairingCard card;
        lock (_gate)
        {
            if (_showing is not { } showing || showing.Until < _time.GetUtcNow())
            {
                _log?.LogWarning("A pairing request came from {Peer} while no pairing code was shown; ignored", from);
                return;
            }

            card = showing.Card;
        }

        var myTag = card.Tag.Value;
        var key = FromBase64(request.Key);
        var link = FromBase64(request.Link);
        if (!string.Equals(request.Tag, from, StringComparison.OrdinalIgnoreCase) || key is null
            || !AetherNetTag.Verify(from, key)
            || !card.Proves(FromBase64(request.Proof), "request", from, request.Key!, myTag))
        {
            _log?.LogWarning("A pairing request from {Peer} did not prove it read this device's code; ignored", from);
            return;
        }

        if (link is null || !Vouches(link, by: key, forTag: myTag, forKey: card.PublicKey))
        {
            _log?.LogWarning("A pairing request from {Peer} carried no valid link for this device; ignored", from);
            return;
        }

        lock (_gate)
        {
            // The first proof that holds is the one: the card is spent.
            if (_showing?.Card != card) return;
            _showing = null;
        }

        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        var linkForThem = await SignLinkAsync(from, key, now, CancellationToken.None).ConfigureAwait(false);

        // The person's devices this one had before: the device that read the card learns them from the answer, and they
        // learn it, and its others, from this device — so a device joining through this one reaches all of them.
        var before = _devices.All.Where(d => !string.Equals(d.Tag, from, StringComparison.OrdinalIgnoreCase)).ToList();

        _devices.Unrevoke(from);   // the person paired it themselves, so it is theirs again if it had been cut off
        _devices.VouchedForMe(new Vouch(from, link));
        var them = new OwnDevice(from, key, request.Name ?? "Device", now, [new Vouch(myTag, linkForThem)], PairedAtMs: now);
        _devices.Put(them);

        // Their other devices: each kept with the links that vouch for it, where the link holds.
        var learned = Learn(request.Devices, from, key, myTag, now);

        if (_contacts is not null && request.Contacts is { Count: > 0 } contacts)
        {
            await _contacts.ImportAsync(
                contacts.Where(c => !string.Equals(c.Tag, myTag, StringComparison.OrdinalIgnoreCase))
                    .Select(c => new PairedContact(c.Tag, FromBase64(c.Key), c.Name)).ToList(),
                request.Name ?? from).ConfigureAwait(false);
        }

        _log?.LogInformation("Paired with {Peer} ({Name}): {Devices} device(s), {Contacts} contact(s)",
            from, request.Name, _devices.All.Count, request.Contacts?.Count ?? 0);
        Ended?.Invoke(new PairingOutcome(true, them, null));

        await TellOfNewcomersAsync(before.Select(d => d.Tag).ToList(), [_devices.Find(from) ?? them, .. learned], myTag, now)
            .ConfigureAwait(false);

        var answer = new Wire
        {
            Kind = "paired",
            Tag = myTag,
            Name = _myName,
            Proof = Convert.ToBase64String(card.Proof("answer", myTag, from)),
            Link = Convert.ToBase64String(linkForThem),
            Devices = before.Count > 0 ? before.Select(WireDevice.From).ToList() : null,
        };
        using var patience = new CancellationTokenSource(_answerWithin);
        await SendUntilGoneAsync(from, Sealed(card, "answer", answer), patience.Token).ConfigureAwait(false);

        // Answered: the meeting has done its work, and the radios go back to the person's Circle.
        EndMeeting(card.MeetAt(newDevice: true));

        // And the new one is caught up on what pairing does not carry: the devices the person cut off.
        CatchUp(from);
    }

    /// <summary>
    /// What the two devices say to each other while pairing — keys, links, the person's contacts and devices — sealed
    /// under the code, so a device that was not shown it reads nothing, whatever device a message lands on. Only the
    /// kind and the sender's tag stay outside, for the message to find its way.
    /// </summary>
    private static Wire Sealed(PairingCard card, string step, Wire wire) => new()
    {
        Kind = wire.Kind,
        Tag = wire.Tag,
        Sealed = Convert.ToBase64String(card.Seal(step, JsonSerializer.SerializeToUtf8Bytes(wire, Json))),
    };

    /// <summary>What a sealed pairing message says, opened with the code; null when it was not sealed with this one.</summary>
    private static Wire? Opened(Wire outer, PairingCard? card, string step)
    {
        if (card is null || FromBase64(outer.Sealed) is not { } sealedBytes) return null;
        if (card.Open(step, sealedBytes) is not { } plain) return null;
        var inner = JsonSerializer.Deserialize<Wire>(plain, Json);
        return inner is not null && string.Equals(inner.Kind, outer.Kind, StringComparison.Ordinal) ? inner : null;
    }

    /// <summary>
    /// The devices another of the person's devices listed: each kept on a link that vouches for it, signed by a device
    /// whose key is known here — the one pairing, or another in the same list, each proven by the tag its key derives.
    /// </summary>
    /// <returns>The ones that were not known here before, now kept.</returns>
    private List<OwnDevice> Learn(IReadOnlyList<WireDevice>? listed, string from, byte[] fromKey, string myTag, long now)
    {
        var known = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase) { [from] = fromKey };
        foreach (var device in listed ?? [])
        {
            if (FromBase64(device.Key) is { } k && AetherNetTag.Verify(device.Tag, k)) known[device.Tag] = k;
        }

        var learned = new List<OwnDevice>();
        foreach (var device in listed ?? [])
        {
            if (string.Equals(device.Tag, myTag, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(device.Tag, from, StringComparison.OrdinalIgnoreCase)) continue;
            if (!known.TryGetValue(device.Tag, out var deviceKey)) continue;
            var vouches = (device.Links ?? [])
                .Select(l => (l.By, Link: FromBase64(l.Link)))
                .Where(l => l.Link is not null && known.TryGetValue(l.By, out var byKey) && Vouches(l.Link!, byKey, device.Tag, deviceKey))
                .Select(l => new Vouch(l.By, l.Link!))
                .ToList();
            if (vouches.Count == 0) continue;

            var wasKnown = _devices.Contains(device.Tag);
            _devices.Put(new OwnDevice(device.Tag, deviceKey, device.Name ?? "Device", now, vouches));
            if (!wasKnown && _devices.Find(device.Tag) is { } kept) learned.Add(kept);   // not kept if it was cut off
        }

        return learned;
    }

    /// <summary>
    /// Tell the person's devices this one already had about the ones it has just met through a pairing — each on this
    /// device's own signed word, the only word they take it on — so two sets of the person's devices become one in a
    /// single pairing.
    /// </summary>
    private async Task TellOfNewcomersAsync(IReadOnlyList<string> before, IReadOnlyList<OwnDevice> newcomers, string myTag, long now)
    {
        if (before.Count == 0 || newcomers.Count == 0) return;

        var vouched = new List<WireDevice>();
        foreach (var device in newcomers)
        {
            var kept = device;
            if (!device.Links.Any(l => string.Equals(l.By, myTag, StringComparison.OrdinalIgnoreCase)))
            {
                var link = await SignLinkAsync(device.Tag, device.PublicKey, now, CancellationToken.None).ConfigureAwait(false);
                _devices.Put(device with { Links = [new Vouch(myTag, link)] });   // beside the links already kept
                kept = _devices.Find(device.Tag) ?? device with { Links = [.. device.Links, new Vouch(myTag, link)] };
            }

            vouched.Add(WireDevice.From(kept));
        }

        var added = new Wire { Kind = "added", Tag = myTag, Devices = vouched };
        foreach (var other in before) _ = TellAsync(other, added);
    }

    /// <summary>On the device that read the card: the new device answers.</summary>
    private async Task OnAnswerAsync(string from, Wire answer)
    {
        if (!_pending.TryGetValue(from, out var pending)) return;

        var card = pending.Card;
        var link = FromBase64(answer.Link);
        if (!string.Equals(answer.Tag, from, StringComparison.OrdinalIgnoreCase)
            || !card.Proves(FromBase64(answer.Proof), "answer", from, pending.MyTag))
        {
            _log?.LogWarning("An answer from {Peer} did not prove it showed the code read here; ignored", from);
            return;
        }

        if (link is null || !Vouches(link, by: card.PublicKey, forTag: pending.MyTag, forKey: pending.MyKey))
        {
            _log?.LogWarning("An answer from {Peer} carried no valid link for this device; ignored", from);
            return;
        }

        var now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        var others = _devices.All.Select(d => d.Tag).Where(t => !string.Equals(t, from, StringComparison.OrdinalIgnoreCase)).ToList();
        _devices.Unrevoke(from);   // the person paired it themselves, so it is theirs again if it had been cut off
        _devices.VouchedForMe(new Vouch(from, link));
        var them = new OwnDevice(from, card.PublicKey, answer.Name ?? "Device", now, [new Vouch(pending.MyTag, pending.LinkForThem)],
            PairedAtMs: now);
        _devices.Put(them);

        // The person's devices the new one already had, on the links that vouch for them: a device that joined the
        // person's set through one of them reaches the rest.
        var learned = Learn(answer.Devices, from, card.PublicKey, pending.MyTag, now);
        _log?.LogInformation("Paired with {Peer} ({Name}), learning {Learned} more; telling {Count} other device(s)",
            from, answer.Name, learned.Count, others.Count);
        Ended?.Invoke(new PairingOutcome(true, them, null));
        pending.Answered.TrySetResult(them);

        // The person's other devices learn the new one too, and its others, with this device's word for each.
        await TellOfNewcomersAsync(others, [_devices.Find(from) ?? them, .. learned], pending.MyTag, now).ConfigureAwait(false);

        // And the new one is caught up on what pairing does not carry: the devices the person cut off.
        CatchUp(from);
    }

    /// <summary>One of the person's devices paired another: learn it, on that device's signed word for it.</summary>
    private async Task OnAddedAsync(string from, Wire wire)
    {
        if (_devices.Find(from) is not { } by)
        {
            _log?.LogWarning("{Peer}, which is not one of this person's devices, said it added one; ignored", from);
            return;
        }

        var myTag = (await _me.GetOrMintAsync().ConfigureAwait(false)).Value;
        LearnListed(from, by, wire.Devices, myTag);
    }

    /// <summary>One of the person's devices cut one off: forget it too, on that device's signed word.</summary>
    private async Task OnRevokeAsync(string from, Wire wire)
    {
        if (_devices.Find(from) is not { } by)
        {
            _log?.LogWarning("{Peer}, which is not one of this person's devices, tried to cut one off; ignored", from);
            return;
        }

        if (FromBase64(wire.Link) is { } bytes) await ApplyRevocationAsync(from, by, bytes).ConfigureAwait(false);
    }

    /// <summary>
    /// A revocation one of the person's devices signed: forget the device it names, keeping its key and the time so that
    /// devices away now hear of it later — unless the person paired that device here directly since, which took it back.
    /// </summary>
    private async Task ApplyRevocationAsync(string from, OwnDevice by, byte[] bytes)
    {
        DeviceRevocation revocation;
        try
        {
            revocation = DeviceRevocationCodec.Deserialize(bytes);
        }
        catch (FormatException)
        {
            return;
        }

        if (!DeviceRevocationCodec.Verify(revocation, by.PublicKey))
        {
            _log?.LogWarning("A revocation from {Peer} was not signed by it; ignored", from);
            return;
        }

        var myTag = (await _me.GetOrMintAsync().ConfigureAwait(false)).Value;
        if (string.Equals(revocation.DeviceId, myTag, StringComparison.OrdinalIgnoreCase))
        {
            var myKey = await _me.GetPublicKeyAsync().ConfigureAwait(false);
            if (!revocation.DevicePublicKey.AsSpan().SequenceEqual(myKey)) return;

            // Paired again since — a link vouching for this device, issued after it was cut off — and the cut-off is
            // history, not news.
            if (_devices.VouchingForMe.Any(v => IssuedAfter(v.Link, revocation.RevokedAtMs))) return;

            // This device is the one cut off — lost, or taken. It is not one of the person's any more, so it lets go of
            // every one of theirs: whoever holds it now learns nothing more of them from it.
            _devices.ForgetAll();
            _log?.LogWarning("{Peer} cut this device off; it no longer knows the person's other devices", from);
            return;
        }

        if (_devices.Find(revocation.DeviceId) is { } target)
        {
            if (!target.PublicKey.AsSpan().SequenceEqual(revocation.DevicePublicKey))
            {
                _log?.LogWarning("A revocation from {Peer} named {Device} with another key; ignored", from, revocation.DeviceId);
                return;
            }

            if (target.PairedAtMs > revocation.RevokedAtMs)
            {
                _log?.LogInformation("{Peer} cut off {Device}, which the person has paired here again since; kept", from, revocation.DeviceId);
                return;
            }
        }

        var already = _devices.IsRevoked(revocation.DeviceId);
        _devices.Revoke(revocation.DeviceId, revocation.DevicePublicKey, revocation.RevokedAtMs);
        if (!already) _log?.LogInformation("{Peer} cut off {Device}; forgotten here too", from, revocation.DeviceId);
    }

    /// <summary>Whether <paramref name="link"/> is a device link issued after <paramref name="atMs"/>.</summary>
    private static bool IssuedAfter(byte[] link, long atMs)
    {
        try { return DeviceLinkCodec.Deserialize(link).IssuedAtMs > atMs; }
        catch (FormatException) { return false; }
    }

    /// <summary>Sign a link vouching that the device with this tag and key is one of the person's.</summary>
    private async Task<byte[]> SignLinkAsync(string tag, byte[] key, long now, CancellationToken cancellationToken)
    {
        var body = DeviceLinkCodec.SignedBody(tag, key, now);
        var signature = await _me.SignAsync(body, cancellationToken).ConfigureAwait(false);
        return DeviceLinkCodec.Serialize(new DeviceLink(tag, key, now, signature));
    }

    /// <summary>Whether <paramref name="link"/> is a link, signed by <paramref name="by"/>, vouching for that tag and key.</summary>
    private static bool Vouches(byte[] link, byte[] by, string forTag, byte[] forKey)
    {
        try
        {
            var parsed = DeviceLinkCodec.Deserialize(link);
            return string.Equals(parsed.DeviceId, forTag, StringComparison.OrdinalIgnoreCase)
                && parsed.DevicePublicKey.AsSpan().SequenceEqual(forKey)
                && DeviceLinkCodec.Verify(parsed, by);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Send until it goes: the first send to a device this one has never spoken to waits for the mesh to build a
    /// session with it, which needs a link first. The same message id each time, so it goes once.
    /// </summary>
    /// <returns>Whether it went.</returns>
    private async Task<bool> SendUntilGoneAsync(string to, Wire wire, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        byte[] bytes = [.. Prefix, .. JsonSerializer.SerializeToUtf8Bytes(wire, Json)];
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var message = new MeshMessage { Id = id, RecipientUhid = to, MessageType = MessageType };
                if (await _messaging.SendAsync(message, bytes, cancellationToken).ConfigureAwait(false)) return true;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log?.LogDebug(ex, "pairing message to {Peer} not sent yet", to);
            }

            try { await Task.Delay(TryAgainEvery, _time, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }

        return false;
    }

    private static byte[]? FromBase64(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { return null; }
    }

    public void Dispose()
    {
        _messaging.MessageReceived -= OnReceived;
        _radio.PeerLinked -= OnPeerLinked;
    }

    private sealed record Showing(PairingCard Card, DateTimeOffset Until);

    private sealed class Pending(PairingCard card, byte[] linkForThem, string myTag, byte[] myKey)
    {
        public PairingCard Card { get; } = card;
        public byte[] LinkForThem { get; } = linkForThem;
        public string MyTag { get; } = myTag;
        public byte[] MyKey { get; } = myKey;
        public TaskCompletionSource<OwnDevice> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Wire
    {
        public string? Kind { get; set; }
        public int V { get; set; } = 1;
        public string? Tag { get; set; }
        public string? Key { get; set; }
        public string? Name { get; set; }
        public string? Proof { get; set; }
        public string? Link { get; set; }
        public List<WireDevice>? Devices { get; set; }
        public List<WireContact>? Contacts { get; set; }

        /// <summary>A pairing request or answer, sealed under the code (<see cref="PairingCard.Seal"/>).</summary>
        public string? Sealed { get; set; }

        /// <summary>A catch-up's fingerprint of what it lists ("devices"), said back by the device caught up ("have").</summary>
        public string? Have { get; set; }

        /// <summary>A catch-up's devices cut off: each a revocation the sender signed, base64.</summary>
        public List<string>? Revocations { get; set; }

        /// <summary>A catch-up's sender, with the links the person's devices signed for it, to introduce itself.</summary>
        public WireDevice? Self { get; set; }
    }

    private sealed class WireDevice
    {
        public string Tag { get; set; } = "";
        public string? Key { get; set; }
        public string? Name { get; set; }
        public List<WireVouch>? Links { get; set; }

        public static WireDevice From(OwnDevice d) => new()
        {
            Tag = d.Tag,
            Key = Convert.ToBase64String(d.PublicKey),
            Name = d.Name,
            Links = d.Links.Select(l => new WireVouch { By = l.By, Link = Convert.ToBase64String(l.Link) }).ToList(),
        };
    }

    private sealed class WireVouch
    {
        public string By { get; set; } = "";
        public string? Link { get; set; }
    }

    private sealed class WireContact
    {
        public string Tag { get; set; } = "";
        public string? Key { get; set; }
        public string? Name { get; set; }

        public static WireContact From(PairedContact c) => new()
        {
            Tag = c.Tag,
            Key = c.PublicKey is null ? null : Convert.ToBase64String(c.PublicKey),
            Name = c.Name,
        };
    }
}

/// <summary>One of the person's devices, as an app lists it: no keys, no links.</summary>
/// <param name="Tag">Its AetherTag.</param>
/// <param name="Name">What it is called.</param>
/// <param name="AddedAtMs">When this device learned of it.</param>
public sealed record DeviceView(string Tag, string Name, long AddedAtMs)
{
    /// <summary>The view of one device.</summary>
    public static DeviceView Of(OwnDevice device) => new(device.Tag, device.Name, device.AddedAtMs);
}

/// <summary>How a pairing ended.</summary>
/// <param name="Paired">Whether it did.</param>
/// <param name="Device">The device paired with, when it did.</param>
/// <param name="Why">Why not, when it did not.</param>
public sealed record PairingOutcome(bool Paired, OwnDevice? Device, string? Why);
