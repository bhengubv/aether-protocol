// SPDX-License-Identifier: MIT

using AetherNet.Mesh;
using AetherNet.Protocol;
using AetherNetNodeService.Host.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// How a phone reaches others, kept by its mesh: each link made and lost, and each person here and gone.
/// </summary>
/// <remarks>
/// PixieDust and AngelDust, 2026-12-10: after both services restarted the phones took eleven minutes to link, and whether
/// that was the wait for the unlock or the radios themselves could only be guessed from logs that had already rotated.
/// Presence comes from links: there is no person here without one, and a person is gone when their last link ends.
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
        var linked = Assert.Single(mesh.Moments, m => m.Kind == LinkMomentKind.Linked);
        Assert.Equal(Ana, linked.Peer);
        Assert.Equal("Wi-Fi Aware", linked.Radio);

        radio.Drop(Ana, "link reset (the link stopped answering)");

        var unlinked = Assert.Single(mesh.Moments, m => m.Kind == LinkMomentKind.Unlinked);
        Assert.Equal(Ana, unlinked.Peer);
        Assert.Equal("link reset (the link stopped answering)", unlinked.Why);
        Assert.NotNull(unlinked.Lasted);
        Assert.True(unlinked.At >= linked.At);
    }

    [Fact]
    public void A_person_is_here_from_their_first_link_on_any_radio_and_gone_only_when_their_last_link_ends()
    {
        var wifi = new ChangingRadio("Wi-Fi");
        var aware = new ChangingRadio("Wi-Fi Aware");
        using var mesh = new Mesh(wifi, aware);

        wifi.LinkWith(Ana);
        aware.LinkWith(Ana);
        var here = Assert.Single(mesh.Moments, m => m.Kind == LinkMomentKind.Here);
        Assert.Equal(Ana, here.Peer);
        Assert.Equal("Wi-Fi", here.Radio);
        var person = Assert.Single(mesh.People);
        Assert.Equal(["Wi-Fi", "Wi-Fi Aware"], person.Radios);

        wifi.Drop(Ana, "the network went");
        Assert.DoesNotContain(mesh.Moments, m => m.Kind == LinkMomentKind.Gone);
        Assert.Equal(["Wi-Fi Aware"], Assert.Single(mesh.People).Radios);

        aware.Drop(Ana, "link reset (the link stopped answering)");
        var gone = Assert.Single(mesh.Moments, m => m.Kind == LinkMomentKind.Gone);
        Assert.Equal(Ana, gone.Peer);
        Assert.Equal("link reset (the link stopped answering)", gone.Why);
        Assert.NotNull(gone.Lasted);
        Assert.Empty(mesh.People);
    }

    [Fact]
    public void Started_and_unlocked_are_kept_in_their_place_before_the_links_that_followed()
    {
        var radio = new ChangingRadio("Wi-Fi");
        using var mesh = new Mesh(radio);
        var started = DateTimeOffset.Now.AddMinutes(-11);
        var unlocked = DateTimeOffset.Now.AddMinutes(-1);

        radio.LinkWith(Ana);
        mesh.Note(LinkMomentKind.Started, started);
        mesh.Note(LinkMomentKind.Unlocked, unlocked);

        Assert.Equal(
            [LinkMomentKind.Started, LinkMomentKind.Unlocked, LinkMomentKind.Linked, LinkMomentKind.Here],
            mesh.Moments.Select(m => m.Kind));
    }

    [Fact]
    public void Bringing_the_radios_up_is_kept()
    {
        var radio = new ChangingRadio("Wi-Fi Aware");
        using var mesh = new Mesh(radio);

        mesh.Link();

        var up = Assert.Single(mesh.Moments, m => m.Kind == LinkMomentKind.RadioUp);
        Assert.Equal("Wi-Fi Aware", up.Radio);
    }

    [Fact]
    public async Task A_link_that_ends_without_a_word_is_still_seen_ending()
    {
        var radio = new ChangingRadio("Wi-Fi");
        using var mesh = new Mesh(radio);
        radio.LinkWith(Ana);

        radio.Drop(Ana, word: null);

        var until = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        while (!mesh.Moments.Any(m => m.Kind == LinkMomentKind.Gone) && DateTime.UtcNow < until) await Task.Delay(100);
        Assert.Contains(mesh.Moments, m => m.Kind == LinkMomentKind.Unlinked);
        Assert.Contains(mesh.Moments, m => m.Kind == LinkMomentKind.Gone);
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
