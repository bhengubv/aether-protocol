// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Protocol;
using AetherNetNodeService.Host.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// What a radio mesh says about itself while traffic flows.
/// </summary>
/// <remarks>
/// AngelDust, 2026-12-10: during a call every packet received, fifty audio frames a second, became a line in the mesh's
/// log, and every line is the mesh's <see cref="IRadioMesh.Changed"/>. Each Changed reached Aether as three pushes (the
/// link, the radio mesh, the mesh web), 150 a second, and its screens redrew so often that Hang up and Camera taps were
/// lost. Traffic is not a change.
/// </remarks>
public sealed class RadioMeshQuietTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Ana = "7RB9G-97RTG";

    [Fact]
    public void A_stream_of_packets_reaches_the_app_without_a_change_for_each_one()
    {
        var radio = new TalkingRadio();
        var mesh = new Mesh(radio);
        var changes = 0;
        var delivered = 0;
        mesh.Changed += () => changes++;
        mesh.PacketReceived += _ => delivered++;

        for (var i = 0; i < 500; i++) radio.Hear(PacketFromAna(i));

        Assert.Equal(500, delivered);
        Assert.True(changes <= 10, $"{changes} changes for 500 packets: every packet was told to every app as a change");
    }

    private static byte[] PacketFromAna(int n) => PacketSerializer.Serialize(new MeshPacket
    {
        Type = PacketType.Data,
        SourceUhid = Ana,
        DestinationUhid = Me,
        Payload = [(byte)n, 2, 3],
    });

    private sealed class Mesh : RadioMesh
    {
        public Mesh(params IRadio[] radios)
            : base(new FakeIdentity(Me), NullLogger.Instance, circle: null, switches: null)
        {
            foreach (var radio in radios) Register(radio);
        }
    }

    /// <summary>A radio linked to one peer whose packets arrive when the test says so, as a call's frames do.</summary>
    private sealed class TalkingRadio : IRadio
    {
        public string Name => "Wi-Fi Aware";
        public bool IsAvailable => true;
        public long MaxBandwidthBps => 50_000_000;
        public bool IsLinked => true;
        public string? PeerTag => Ana;
        public IReadOnlyCollection<string> Peers => [Ana];

        public void Link() { }

        public Task<bool> SendAsync(byte[] data) => Task.FromResult(true);

        public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane) => Task.FromResult(true);

        public void Stop() { }

        public void Hear(byte[] packet) => DataReceived?.Invoke(Ana, packet);

        public event Action<string>? PeerLinked { add { } remove { } }
        public event Action<string, byte[]>? DataReceived;
        public event Action<string>? Status { add { } remove { } }
    }
}
