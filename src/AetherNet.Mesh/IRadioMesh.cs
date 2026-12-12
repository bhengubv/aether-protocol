// SPDX-License-Identifier: MIT

using AetherNet.Rendezvous;

namespace AetherNet.Mesh;

/// <summary>
/// One physical radio the app can link over, and whether it's usable on this device.
/// <paramref name="Reason"/> says why not, so the UI can explain instead of just greying a chip out.
/// </summary>
/// <summary>
/// A radio as the picker sees it. <paramref name="Fixable"/> separates "you can switch this on" from
/// "this phone does not have one" — both are unavailable, but only one is worth offering a tap for.
/// <paramref name="NeedsPermission"/> narrows that to "the phone is waiting for you to allow it", which is
/// granted on a different page from a switched-off radio.
/// </summary>
public sealed record RadioInfo(string Name, bool Available, string? Reason = null, bool Fixable = false, bool NeedsPermission = false);

/// <summary>
/// The app's over-the-air link across ALL of AetherNet's radios — Wi-Fi Direct, BLE, NFC,
/// NearLink, LoRa — each native inside this one APK. The UI picks a radio and links over it.
/// On non-phone hosts this is a no-op (radios are physical).
/// </summary>
public interface IRadioMesh
{
    /// <summary>This device's AetherTag — one identity shared across every radio.</summary>
    string LocalTag { get; }

    /// <summary>Every radio the app carries, with per-device availability.</summary>
    IReadOnlyList<RadioInfo> Radios { get; }

    /// <summary>The currently-selected radio's name — what the picker shows.</summary>
    string SelectedRadio { get; }

    /// <summary>
    /// The radio a packet actually leaves on right now.
    ///
    /// <para>
    /// Not the same as <see cref="SelectedRadio"/>, and the difference matters to anyone reading the
    /// screen. Sending takes the widest linked radio, so the moment Wi-Fi Direct comes up alongside
    /// BLE every byte moves to Wi-Fi Direct while the picker still says BLE — and a banner reading
    /// "connected over BLE" is then simply false. Say what is carrying the traffic.
    /// </para>
    /// </summary>
    string LinkRadio { get; }

    /// <summary>
    /// How hard the carrying link is working right now, 0 (comfortable) to 1 (failing).
    /// </summary>
    /// <remarks>
    /// The honest signal for sizing media. Unlike a bandwidth figure it needs no capacity to be known
    /// — it rises when sends start queueing, which happens before anything is lost, and every
    /// capacity figure this app has trusted turned out to be fiction.
    /// </remarks>
    double LinkStrain => 0;

    /// <summary>
    /// How many frames the radios have thrown away rather than sent, all of them together and only ever rising: a call
    /// watches it rise to ask its camera for a fresh picture at once, rather than leave the far side waiting for the next
    /// one. Every radio's, not the carrying one's, so traffic moving to another radio is never read as frames lost.
    /// </summary>
    long LinkDrops => 0;

    /// <summary>
    /// Roughly what the radio currently carrying traffic can move, in bits per second — 0 when
    /// nothing is linked or the radio will not say.
    ///
    /// <para>
    /// Exposed so media can size itself to the link rather than assume one. A codec that always asks
    /// for the same bitrate is fine right up until the link changes underneath it, which is exactly
    /// what automatic radio handover does on purpose.
    /// </para>
    /// </summary>
    long LinkBandwidthBps { get; }

    /// <summary>Whether the selected radio is usable on this device.</summary>
    bool IsSupported { get; }

    /// <summary>True once a peer has linked over the selected radio.</summary>
    bool IsLinked { get; }

    /// <summary>
    /// Who is on the other end of the link — their AetherTag once it is known, and until then the
    /// rotating wire address the radio saw in the handshake. Null when nothing is linked.
    /// </summary>
    string? PeerTag { get; }

    /// <summary>
    /// Name the peer on the current link.
    ///
    /// <para>
    /// A radio never learns who it is talking to. The long-term identity deliberately does not travel
    /// in clear — the handshake carries a rotating address — so the radio can say "someone is here"
    /// and nothing more. The result was a chat screen insisting you were <b>"connected to someone else"</b>
    /// while delivering your messages to exactly the right person.
    /// </para>
    ///
    /// <para>
    /// The identity arrives inside the session, so only the layer that opens the session can supply it.
    /// It must call this <b>after a message from that peer has actually decrypted</b>, never on the
    /// strength of the claim in a packet header: a header is a claim anyone can make, whereas ciphertext
    /// that opens under a peer's ratchet could only have come from them.
    /// </para>
    /// </summary>
    void IdentifyPeer(string aetherTag);

    /// <summary>
    /// Tell the mesh which transports a peer can also carry, as negotiated by the capability handshake.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The set is already the intersection of the two phones' transports — every tag in it is one BOTH
    /// ends have — so the mesh can prefer a radio the peer can actually receive on rather than the one
    /// that merely measures widest here. A phone with Wi-Fi Aware talking to one without it must not sit
    /// preferring Aware; this is what tells it not to.
    /// </para>
    /// <para>
    /// Wired externally (from the handshake's <c>PeerNegotiated</c> event) rather than injected, so the
    /// mesh does not depend on the handshake that depends on the sender that depends on the mesh. The
    /// default is a no-op, for hosts with no radios to choose between.
    /// </para>
    /// </remarks>
    void NotePeerTransports(string peer, IReadOnlySet<string> transports) { }

    /// <summary>Raised whenever the log or link state changes; the UI re-renders on it.</summary>
    event Action? Changed;

    /// <summary>A point-in-time snapshot of the radio log, oldest first.</summary>
    IReadOnlyList<string> Log { get; }

    /// <summary>Choose which radio to link over.</summary>
    void SelectRadio(string name);

    /// <summary>Bring the selected radio up and link to the other phone.</summary>
    void Link();

    /// <summary>
    /// Bring every radio up to meet one particular person.
    /// </summary>
    /// <remarks>
    /// <para>
    /// All of them at once, and none waiting on another. Which one ends up carrying the traffic is not
    /// decided here and is never decided by the person holding the phone — the widest linked radio
    /// takes it, and hands it on when a wider one appears.
    /// </para>
    /// <para>
    /// Deliberately without a default body. One was tried, and every call landed on it rather than on
    /// the mesh that had a real implementation — so the radios came up for everybody, nothing was
    /// told who it was meeting, and the whole thing looked like it was working. A member with no
    /// default cannot be quietly not implemented.
    /// </para>
    /// </remarks>
    void Link(Meeting meeting);

    /// <summary>
    /// Reach one particular peer over the radios that meet peers pairwise — the network everyone is
    /// already on — without disturbing the single Wi-Fi Direct group the Circle shares.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Link(Meeting)"/> brings up the ONE peer the Circle elected to host the Wi-Fi Direct
    /// group. This is the companion for everybody else: a phone can be on the same Wi-Fi as several of
    /// its contacts at once, so it meets each of them there — not only the one the tags chose. Without
    /// it, two phones in the same room could not reach each other whenever a third, absent contact
    /// sorted lowest and became the only peer anyone tried to meet.
    /// </para>
    /// <para>
    /// A no-op on a head with no pairwise radio: the web/relay build has none and reaches peers over the
    /// internet leg instead, so meeting one on the local network is nothing it can do — the honest answer
    /// there, unlike <see cref="Link(Meeting)"/> which had a real implementation a default was hiding.
    /// </para>
    /// </remarks>
    void MeetPeer(Meeting meeting) { }

    /// <summary>Whether this phone currently holds a link to that specific peer.</summary>
    /// <remarks>
    /// A phone can be linked to several peers at once — each pair meets on the shared network on its own
    /// rendezvous — so "are we linked at all" (<see cref="IsLinked"/>) and "is THIS person reachable" are
    /// different questions, and a chat header must ask the second. The default answers from the single
    /// primary <see cref="PeerTag"/>, which is right for a head that only ever holds one link; a mesh
    /// that holds many overrides it.
    /// </remarks>
    bool IsReachable(string aetherTag) =>
        !string.IsNullOrEmpty(aetherTag) && IsLinked
        && string.Equals(PeerTag, aetherTag, StringComparison.Ordinal);

    /// <summary>Send one real MeshPacket carrying <paramref name="text"/> to the linked peer.</summary>
    Task SendTestAsync(string text);

    /// <summary>
    /// Send one raw, already-serialized <c>MeshPacket</c> to the linked peer over the selected radio.
    /// This is the pipe the mesh-web rides — the directory + content planes push their packets through
    /// it. Returns false if no peer is linked / the send failed.
    /// </summary>
    Task<bool> SendPacketAsync(byte[] packetBytes);

    /// <summary>
    /// Send in a named lane. Real-time overtakes everything; bulk waits for a gap.
    /// </summary>
    /// <remarks>
    /// Hosts with one queue send in order and are no worse than they were. Where lanes exist, this is
    /// what stops a 36KB attachment chunk holding the wire while voice frames expire behind it.
    /// </remarks>
    Task<bool> SendPacketAsync(byte[] packetBytes, SendLane lane) => SendPacketAsync(packetBytes);

    /// <summary>
    /// Send a packet to the person it is addressed to, and to nobody else. False when no linked radio holds them.
    /// </summary>
    /// <remarks>
    /// <see cref="SendPacketAsync(byte[])"/> hands a packet for someone who is not linked to whoever is — a relay may carry
    /// it on, or the link has not said who it is yet — and calls it sent. Right for a call's frames, which a relay passes
    /// on as they come; wrong for a message, whose "sent" the messaging core takes for delivered. 5 December: AngelDust's
    /// word to PixieDust, which was locked, went to the Redmi12 — the phone on the link — was dropped there, and was
    /// counted sent. A message whose person is not here is kept by the store-and-forward layer instead, which delivers
    /// it when they are, or hands it on to a phone that takes custody of it. Hosts without per-person links send as
    /// <see cref="SendPacketAsync(byte[])"/> does.
    /// </remarks>
    Task<bool> SendPacketToPersonAsync(byte[] packetBytes) => SendPacketAsync(packetBytes);

    /// <summary>
    /// Send to one person over every linked radio that holds them, a copy of its own on each, for the few packets that
    /// must arrive when the radio carrying the rest is choked: a call's goodbye.
    /// </summary>
    /// <param name="aetherTag">Who it is for.</param>
    /// <param name="packetFor">
    ///   Makes one serialized packet, called once for each radio that holds them, so a sealed message is sealed afresh for
    ///   each: the same sealed bytes opened twice do not open, and the receiver reads that as a broken session.
    /// </param>
    /// <param name="cancellationToken">Stops the sending.</param>
    /// <returns>
    /// How many radios took a copy; 0 when no linked radio holds them or this host cannot tell its radios apart, and the
    /// caller sends the ordinary way.
    /// </returns>
    /// <remarks>
    /// Two calls over Wi-Fi Aware stayed up on AngelDust after PixieDust hung up: the goodbye and every repeat of it went
    /// over the one radio carrying the call, which had stalled (2026-12-12).
    /// </remarks>
    Task<int> SendToPersonOnEveryRadioAsync(
        string aetherTag, Func<CancellationToken, Task<byte[]?>> packetFor, CancellationToken cancellationToken = default)
        => Task.FromResult(0);

    /// <summary>
    /// Everyone this device holds a link to right now, by tag, on every radio — not only the main radio's last peer.
    /// A link that has not said who it is yet is not listed.
    /// </summary>
    /// <remarks>
    /// What the store-and-forward layer asks before it delivers a kept message straight to its person. Answered with the
    /// main radio's peer alone, a person linked on another radio, or second on the same one, waited for a carrier.
    /// </remarks>
    IReadOnlyCollection<string> LinkedPeople => IsLinked && PeerTag is { } peer ? [peer] : [];

    /// <summary>
    /// How this phone reached others while it ran, oldest first, the newest three hundred kept: when AetherNetService
    /// started and was unlocked, each radio brought up or not, each link made and lost, and each person here and gone,
    /// with how long it lasted and why it ended.
    /// </summary>
    /// <remarks>
    /// Read instead of a log: whether two phones reach each other is then a time and a reason, not a guess.
    /// </remarks>
    IReadOnlyList<LinkMoment> Moments => [];

    /// <summary>The people this phone reaches right now, since when and over which radios. No person is here without a link.</summary>
    IReadOnlyList<PersonHere> People => [];

    /// <summary>Raised with a raw, serialized <c>MeshPacket</c> that arrived over a radio.</summary>
    event Action<byte[]>? PacketReceived;

    /// <summary>
    /// Raised when a peer links, with the wire address (or AetherTag, once known) the radio saw.
    /// </summary>
    /// <remarks>
    /// The moment to say hello. The capability handshake opens on first contact, and first contact is
    /// exactly this — so the wiring hangs <c>InitiateAsync</c> off it rather than waiting for the first
    /// message to force a negotiation that could have happened the instant the link came up.
    /// </remarks>
    event Action<string>? PeerLinked;

    /// <summary>Tear the radios down.</summary>
    void Stop();
}
