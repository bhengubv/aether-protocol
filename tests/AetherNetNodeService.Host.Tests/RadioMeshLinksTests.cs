// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Protocol;
using AetherNetNodeService.Host.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// When each link started and ended, kept by the mesh.
/// </summary>
/// <remarks>
/// PixieDust and AngelDust, 2026-12-10: after both services restarted the phones did not reach each other, and whether
/// they ever had, on which radio and why it stopped, could only be guessed from logs that had already rotated.
/// </remarks>
public sealed class RadioMeshLinksTests
{
    private const string Me = "KXJB7-MN2P4";
    private const string Ana = "7RB9G-97RTG";

    [Fact]
    public void A_link_that_starts_and_ends_is_kept_with_how_long_it_lasted_and_why()
    {
        var radio = new ChangingRadio("Wi-Fi Aware");
        using var mesh = new Mesh(radio);

        radio.LinkWith(Ana);
        var start = Assert.Single(mesh.Links);
        Assert.True(start.Up);
        Assert.Equal(Ana, start.Peer);
        Assert.Equal("Wi-Fi Aware", start.Radio);

        radio.Drop(Ana, "link reset (the link stopped answering)");

        Assert.Equal(2, mesh.Links.Count);
        var end = mesh.Links[^1];
        Assert.False(end.Up);
        Assert.Equal(Ana, end.Peer);
        Assert.Equal("link reset (the link stopped answering)", end.Why);
        Assert.NotNull(end.Lasted);
        Assert.True(end.At >= start.At);
    }

    [Fact]
    public async Task A_link_that_ends_without_a_word_is_still_seen_ending()
    {
        var radio = new ChangingRadio("Wi-Fi");
        using var mesh = new Mesh(radio);
        radio.LinkWith(Ana);

        radio.Drop(Ana, word: null);

        var until = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        while (mesh.Links.Count < 2 && DateTime.UtcNow < until) await Task.Delay(100);
        Assert.Equal([true, false], mesh.Links.Select(l => l.Up));
    }

    private sealed class Mesh : RadioMesh
    {
        public Mesh(params IRadio[] radios)
            : base(new FakeIdentity(Me), NullLogger.Instance, circle: null, switches: null)
        {
            foreach (var radio in radios) Register(radio);
        }
    }

    /// <summary>A radio whose peers come and go when the test says, saying a word as it loses one, or not.</summary>
    private sealed class ChangingRadio(string name) : IRadio
    {
        private readonly List<string> _peers = [];

        public string Name => name;
        public bool IsAvailable => true;
        public long MaxBandwidthBps => 50_000_000;
        public bool IsLinked { get { lock (_peers) return _peers.Count > 0; } }
        public string? PeerTag { get { lock (_peers) return _peers.LastOrDefault(); } }
        public IReadOnlyCollection<string> Peers { get { lock (_peers) return _peers.ToArray(); } }

        public void Link() { }

        public Task<bool> SendAsync(byte[] data) => Task.FromResult(true);

        public Task<bool> SendToAsync(string peerAddress, byte[] data, SendLane lane) => Task.FromResult(true);

        public void Stop() { }

        public void LinkWith(string peer)
        {
            lock (_peers) _peers.Add(peer);
            PeerLinked?.Invoke(peer);
        }

        public void Drop(string peer, string? word)
        {
            lock (_peers) _peers.Remove(peer);
            if (word is not null) Status?.Invoke(word);
        }

        public event Action<string>? PeerLinked;
        public event Action<string, byte[]>? DataReceived { add { } remove { } }
        public event Action<string>? Status;
    }
}
