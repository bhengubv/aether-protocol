// SPDX-License-Identifier: MIT

using Xunit;
using BleHandshakeEcho = AetherNet.Transport.Android.BleHandshakeEcho;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// What a Bluetooth link does with a handshake (<see cref="BleHandshakeEcho"/>). AngelDust and PixieDust, 5 December:
/// linked both ways at once, each answered the other's answer, five a second for 69 minutes, and every one was announced
/// to the mesh as a new link, until AngelDust's AetherNetService ran out of memory.
/// </summary>
public class BleHandshakeEchoTests
{
    [Fact]
    public void Two_phones_linked_both_ways_stop_after_the_first_handshakes()
    {
        var angel = new Phone("ANGEL-ADDRESS");
        var pixie = new Phone("PIXIE-ADDRESS");

        // AngelDust's central writes its handshake to PixieDust's server. Each answer goes out on the answering phone's
        // own central connection — so it lands on the other's server, as the 5 December echo did.
        var handshakes = 1;
        var answer = pixie.HearsOnItsServer(angel.Address);
        var next = angel;
        while (answer is not null && handshakes < 100)
        {
            handshakes++;
            answer = next.HearsOnItsServer(answer);
            next = next == angel ? pixie : angel;
        }

        Assert.True(handshakes <= 3, $"{handshakes} handshakes: still echoing");
        Assert.Equal(1, angel.Announced);
        Assert.Equal(1, pixie.Announced);
        Assert.Equal(pixie.Address, angel.Known);
        Assert.Equal(angel.Address, pixie.Known);
    }

    [Fact]
    public void The_same_address_again_on_a_link_already_up_is_not_announced_or_answered()
    {
        Assert.Equal((false, false), BleHandshakeEcho.Decide(linked: true, knownAddress: "A1", address: "A1", cameFromACentral: true));
    }

    [Fact]
    public void A_peers_new_rotating_address_is_announced_and_answered_once()
    {
        Assert.Equal((true, true), BleHandshakeEcho.Decide(linked: true, knownAddress: "A1", address: "A2", cameFromACentral: true));
    }

    [Fact]
    public void A_link_made_again_after_it_was_lost_is_news()
    {
        Assert.Equal((true, true), BleHandshakeEcho.Decide(linked: false, knownAddress: "A1", address: "A1", cameFromACentral: true));
    }

    [Fact]
    public void A_handshake_heard_by_a_central_is_announced_but_never_answered()
    {
        Assert.Equal((true, false), BleHandshakeEcho.Decide(linked: false, knownAddress: null, address: "P1", cameFromACentral: false));
    }

    /// <summary>One phone's Bluetooth link, as far as handshakes go.</summary>
    private sealed class Phone(string address)
    {
        public string Address { get; } = address;
        public bool Linked { get; private set; }
        public string? Known { get; private set; }
        public int Announced { get; private set; }

        /// <summary>A handshake arrives on this phone's server; the answer, if any, is this phone's own address.</summary>
        public string? HearsOnItsServer(string address)
        {
            var (announce, answer) = BleHandshakeEcho.Decide(Linked, Known, address, cameFromACentral: true);
            Known = address;
            Linked = true;
            if (announce) Announced++;
            return answer ? Address : null;
        }
    }
}
