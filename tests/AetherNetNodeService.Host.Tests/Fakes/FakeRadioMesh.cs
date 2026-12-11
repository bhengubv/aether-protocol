// SPDX-License-Identifier: MIT

using AetherNet.Rendezvous;
using AetherNetNodeService.Host;

namespace AetherNetNodeService.Host.Tests.Fakes;

/// <summary>
/// A radio that can be linked, unlinked, made to refuse, and wired to another instance so two
/// services can talk. Everything a real radio does that the chat layer depends on, and nothing else.
/// </summary>
public sealed class FakeRadioMesh : IRadioMesh
{
    public FakeRadioMesh(string localTag) => LocalTag = localTag;

    /// <summary>Where packets go when this radio sends. Set to wire two fakes together.</summary>
    public FakeRadioMesh? Peer { get; set; }

    /// <summary>When false every send fails, the way a dead link does.</summary>
    public bool CanSend { get; set; } = true;

    /// <summary>
    /// What the radio calls its peer when it links. A real radio has only a rotating wire address to
    /// go on until the first message inside the session says who is actually there — set this to that
    /// address to link the way the hardware does.
    /// </summary>
    public string? PeerLabel { get; set; }

    /// <summary>Every packet this radio was asked to send, whether or not it went.</summary>
    public List<byte[]> Sent { get; } = [];

    /// <summary>Only the packets that actually went — asked-and-refused is not the same as delivered.</summary>
    public List<byte[]> Delivered { get; } = [];

    public string LocalTag { get; }
    public IReadOnlyList<RadioInfo> Radios { get; set; } = [new("Fake", true, null)];
    public string SelectedRadio => "Fake";
    public string LinkRadio => "Fake";

    /// <summary>What the fake radio claims to carry. Tests set it to size the codec.</summary>
    public long LinkBandwidthBps { get; set; }

    /// <summary>Frames the fake link has thrown away. Tests raise it as a backed-up lane would.</summary>
    public long LinkDrops { get; set; }
    public bool IsSupported => true;
    public bool IsLinked { get; private set; }

    /// <summary>
    /// What the radio calls its peer — the wire address it linked with, or the person's tag once that
    /// has been proven. Mirrors the real radio, so a test can watch a link stop being anonymous.
    /// </summary>
    public string? PeerTag => _identified ?? _wireAddress;

    private string? _wireAddress;
    private string? _identified;

    /// <summary>Every tag this radio was told its peer really is, in order.</summary>
    public List<string> Identified { get; } = [];

    public void IdentifyPeer(string aetherTag)
    {
        if (string.IsNullOrEmpty(aetherTag) || _wireAddress is null || _wireAddress == aetherTag) return;
        if (_identified == aetherTag) return;      // already known — not news, exactly as the real radio
        Identified.Add(aetherTag);
        _identified = aetherTag;
        Changed?.Invoke();
    }

    public IReadOnlyList<string> Log { get; } = [];

    public event Action? Changed;
    public event Action<byte[]>? PacketReceived;
    public event Action<string>? PeerLinked;

    /// <summary>Every (peer, transports) the mesh was told about, so a test can watch negotiation land.</summary>
    public List<(string Peer, IReadOnlySet<string> Transports)> NotedTransports { get; } = [];

    /// <inheritdoc />
    public void NotePeerTransports(string peer, IReadOnlySet<string> transports)
        => NotedTransports.Add((peer, transports));

    public void SelectRadio(string name) { }
    public void Stop() => Unlink();
    public Task SendTestAsync(string text) => Task.CompletedTask;

    public void Link()
    {
        IsLinked = true;
        _wireAddress = PeerLabel ?? Peer?.LocalTag;
        Changed?.Invoke();
        if (_wireAddress is { } wire) PeerLinked?.Invoke(wire);
    }

    /// <summary>Who this mesh was last told to meet, so a test can say what the radios were asked.</summary>
    public Meeting? Meeting { get; private set; }

    /// <inheritdoc />
    public void Link(Meeting meeting)
    {
        Meeting = meeting;
        Link();
    }

    public void Unlink()
    {
        IsLinked = false;
        // A new link is a new wire address, and last time's identification does not carry over — the
        // radio must go back to not knowing who is there.
        _wireAddress = null;
        _identified = null;
        Changed?.Invoke();
    }

    public Task<bool> SendPacketAsync(byte[] packetBytes)
    {
        Sent.Add(packetBytes);
        if (!CanSend || !IsLinked) return Task.FromResult(false);

        Delivered.Add(packetBytes);
        Peer?.Deliver(packetBytes);
        return Task.FromResult(true);
    }

    /// <summary>The packets asked to go to their person only, whether or not they went.</summary>
    public List<byte[]> SentToPerson { get; } = [];

    /// <summary>One link, one peer: to the person only is to the peer, when the peer is them, as the real mesh's is.</summary>
    public Task<bool> SendPacketToPersonAsync(byte[] packetBytes)
    {
        SentToPerson.Add(packetBytes);
        return SendPacketAsync(packetBytes);
    }

    /// <summary>Hand a packet to whatever is listening on this radio.</summary>
    public void Deliver(byte[] packetBytes) => PacketReceived?.Invoke(packetBytes);
}
