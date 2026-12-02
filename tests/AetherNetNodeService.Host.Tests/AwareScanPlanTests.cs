// SPDX-License-Identifier: MIT

using AetherNet.Aware;
using AetherNetService;
using Xunit;

namespace AetherNetNodeService.Host.Tests;

/// <summary>
/// Aether Aware's Bluetooth scan keeps running with the screen off and still hears every advert (<see cref="AwareScanPlan"/>).
/// Android pauses a scan whose filters are all blank whenever the screen is off: with only a blank one, Aware on a Pixel
/// Watch 3 heard Bluetooth only while somebody looked at it (StarDust, 2026-12-02).
/// </summary>
public class AwareScanPlanTests
{
    [Fact]
    public void A_blank_filter_alone_is_paused_with_the_screen_off()
        => Assert.False(AwareScanPlan.KeepsRunningWithTheScreenOff([null]));

    [Fact]
    public void Awares_scan_keeps_running_with_the_screen_off()
        => Assert.True(AwareScanPlan.KeepsRunningWithTheScreenOff(AwareScanPlan.ServiceData));

    [Fact]
    public void Awares_scan_still_hears_every_advert()
        => Assert.Contains(null, AwareScanPlan.ServiceData);

    [Fact]
    public void Quiet_help_and_a_drones_Remote_ID_are_the_adverts_never_missed()
    {
        Assert.Contains((Guid?)HelpAdvert.ServiceUuid, AwareScanPlan.ServiceData);
        Assert.Contains((Guid?)Guid.Parse("0000FFFA-0000-1000-8000-00805F9B34FB"), AwareScanPlan.ServiceData);
    }
}
