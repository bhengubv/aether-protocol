// SPDX-License-Identifier: MIT

using AetherNet.Transport.Android;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// One attach to the Wi-Fi Aware cluster at a time.
///
/// <para>
/// The mesh calls Link on a radio that is not linked again and again, and on every radio for every new meeting. Each
/// call attached afresh: one more session, publish and subscribe each time, none of them closed.
/// </para>
/// </summary>
public class WifiAwareAttachGateTests
{
    /// <summary>Linking while an attach is under way, or done, attaches nothing more.</summary>
    [Fact]
    public void Repeated_links_attach_once()
    {
        var gate = new WifiAwareAttachGate();

        Assert.True(gate.TryBegin(out var attempt));
        Assert.False(gate.TryBegin(out _));

        Assert.True(gate.Attached(attempt));
        Assert.False(gate.TryBegin(out _));
        Assert.True(gate.IsUp);
    }

    /// <summary>A refused attach is not the end: the next link tries again.</summary>
    [Fact]
    public void A_refused_attach_lets_the_next_link_try_again()
    {
        var gate = new WifiAwareAttachGate();
        gate.TryBegin(out var refused);

        Assert.True(gate.Failed(refused));

        Assert.False(gate.IsUp);
        Assert.True(gate.TryBegin(out var again));
        Assert.NotEqual(refused, again);
    }

    /// <summary>Stopping the radio lets a later link attach again, rather than leaving it believing it is attached.</summary>
    [Fact]
    public void Stopping_lets_the_next_link_attach_again()
    {
        var gate = new WifiAwareAttachGate();
        gate.TryBegin(out var first);
        gate.Attached(first);

        gate.Reset();

        Assert.False(gate.IsUp);
        Assert.True(gate.TryBegin(out _));
    }

    /// <summary>
    /// Android answers an attach in its own time. An answer to an attach that was stopped since is turned away, so
    /// its session is closed rather than kept alongside the new one.
    /// </summary>
    [Fact]
    public void A_late_answer_to_a_stopped_attach_is_turned_away()
    {
        var gate = new WifiAwareAttachGate();
        gate.TryBegin(out var stopped);
        gate.Reset();
        gate.TryBegin(out var current);

        Assert.False(gate.Attached(stopped));
        Assert.False(gate.IsCurrent(stopped));

        Assert.True(gate.Attached(current));
        Assert.True(gate.IsCurrent(current));
    }

    /// <summary>A late refusal of a stopped attach does not undo the attach that followed it.</summary>
    [Fact]
    public void A_late_refusal_leaves_the_new_attach_alone()
    {
        var gate = new WifiAwareAttachGate();
        gate.TryBegin(out var stopped);
        gate.Reset();
        gate.TryBegin(out var current);
        gate.Attached(current);

        Assert.False(gate.Failed(stopped));

        Assert.True(gate.IsCurrent(current));
        Assert.False(gate.TryBegin(out _));
    }

    /// <summary>Callbacks from before a stop carry its number and are stale from that moment, even before a new attach.</summary>
    [Fact]
    public void Nothing_is_current_after_a_stop()
    {
        var gate = new WifiAwareAttachGate();
        gate.TryBegin(out var attempt);
        gate.Attached(attempt);

        gate.Reset();

        Assert.False(gate.IsCurrent(attempt));
    }
}
