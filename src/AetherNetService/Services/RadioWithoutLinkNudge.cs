// SPDX-License-Identifier: MIT
using AetherNet.Rendezvous;

namespace AetherNetService;

/// <summary>
/// The node's radio as Aether's chat is handed it: all of it but <see cref="IRadioMesh.Changed"/>. On that event chat
/// starts a session with whoever just linked, and the phone at the other end does the same at the same moment: the two
/// sessions cross, and what was sealed on the one replaced does not open. A session is started where there is something
/// to send, by the node and by chat alike.
/// <para>
/// Chat's own handover of the rotating-address key goes nowhere: the node's (<see cref="RoutingKeyShare"/>) is the one
/// handover on the device, made once the other phone can open it. Chat's went as soon as a session was built, before
/// the other phone had one, and was lost.
/// </para>
/// </summary>
internal sealed class RadioWithoutLinkNudge(IRadioMesh inner, RoutingKeyShare? keys = null) : IRadioMesh
{
    public string LocalTag => inner.LocalTag;
    public IReadOnlyList<RadioInfo> Radios => inner.Radios;
    public string SelectedRadio => inner.SelectedRadio;
    public string LinkRadio => inner.LinkRadio;
    public double LinkStrain => inner.LinkStrain;
    public long LinkBandwidthBps => inner.LinkBandwidthBps;
    public bool IsSupported => inner.IsSupported;
    public bool IsLinked => inner.IsLinked;
    public string? PeerTag => inner.PeerTag;
    public IReadOnlyList<string> Log => inner.Log;
    public IReadOnlyCollection<string> LinkedPeople => inner.LinkedPeople;
    public IReadOnlyList<LinkMoment> Moments => inner.Moments;
    public IReadOnlyList<PersonHere> People => inner.People;

    public event Action? Changed { add { } remove { } }

    public event Action<byte[]>? PacketReceived
    {
        add => inner.PacketReceived += value;
        remove => inner.PacketReceived -= value;
    }

    public event Action<string>? PeerLinked
    {
        add => inner.PeerLinked += value;
        remove => inner.PeerLinked -= value;
    }

    public void IdentifyPeer(string aetherTag) => inner.IdentifyPeer(aetherTag);
    public void NotePeerTransports(string peer, IReadOnlySet<string> transports) => inner.NotePeerTransports(peer, transports);
    public void SelectRadio(string name) => inner.SelectRadio(name);
    public void Link() => inner.Link();
    public void Link(Meeting meeting) => inner.Link(meeting);
    public void MeetPeer(Meeting meeting) => inner.MeetPeer(meeting);
    public bool IsReachable(string aetherTag) => inner.IsReachable(aetherTag);
    public Task SendTestAsync(string text) => inner.SendTestAsync(text);
    public Task<bool> SendPacketAsync(byte[] packetBytes)
        => IsHandover(packetBytes, out var peer) ? HandOverAsync(peer) : inner.SendPacketAsync(packetBytes);

    public Task<bool> SendPacketAsync(byte[] packetBytes, SendLane lane)
        => IsHandover(packetBytes, out var peer) ? HandOverAsync(peer) : inner.SendPacketAsync(packetBytes, lane);

    public Task<bool> SendPacketToPersonAsync(byte[] packetBytes)
        => IsHandover(packetBytes, out var peer) ? HandOverAsync(peer) : inner.SendPacketToPersonAsync(packetBytes);

    private bool IsHandover(byte[] packetBytes, out string peer)
    {
        peer = "";
        return keys is not null && RoutingKeyShare.IsHandover(packetBytes, out peer);
    }

    private static Task<bool> HandOverAsync(string peer) => Task.FromResult(true);   // the node's handover is the one
    public void Stop() => inner.Stop();
}
