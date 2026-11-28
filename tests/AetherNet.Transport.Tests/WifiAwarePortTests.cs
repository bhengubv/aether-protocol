// SPDX-License-Identifier: MIT

using AetherNet.Transport.Android;
using Xunit;

namespace AetherNet.Transport.Tests;

/// <summary>
/// Which port the Wi-Fi Aware radio dials.
///
/// <para>
/// The publisher used to advertise its port through Android, which Android allows only on a secure data path, so every
/// open path was refused before a byte crossed it. Removing the advertisement alone was not the fix either: the
/// subscriber dialled whatever Android reported, and with nothing advertised Android reports 0.
/// </para>
/// </summary>
public class WifiAwarePortTests
{
    private const int Agreed = 8889;

    /// <summary>Nothing advertised, as on the open path: the agreed port, where the publisher actually listens.</summary>
    [Fact]
    public void Port_zero_means_the_agreed_port()
    {
        Assert.True(WifiAwarePort.TryResolve(0, Agreed, out var port, out var problem));

        Assert.Equal(Agreed, port);
        Assert.Null(problem);
    }

    /// <summary>A peer that did advertise, on a secure path, is reached where it says it listens.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(8888)]
    [InlineData(8889)]
    [InlineData(65535)]
    public void An_advertised_port_is_the_one_dialled(int advertised)
    {
        Assert.True(WifiAwarePort.TryResolve(advertised, Agreed, out var port, out var problem));

        Assert.Equal(advertised, port);
        Assert.Null(problem);
    }

    /// <summary>A number no TCP port can be is refused, and the refusal says what was reported.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void A_number_no_port_can_be_is_refused_with_a_reason(int advertised)
    {
        Assert.False(WifiAwarePort.TryResolve(advertised, Agreed, out var port, out var problem));

        Assert.Equal(0, port);
        Assert.Contains(advertised.ToString(System.Globalization.CultureInfo.InvariantCulture), problem);
    }

    /// <summary>The agreed port is the caller's own constant, so a wrong one is a mistake to fail on, not to dial.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-8889)]
    [InlineData(65536)]
    public void An_agreed_port_that_is_not_a_port_is_a_mistake(int agreed)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WifiAwarePort.TryResolve(0, agreed, out _, out _));
    }
}
