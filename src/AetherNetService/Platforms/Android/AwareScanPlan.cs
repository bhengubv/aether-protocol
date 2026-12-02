// SPDX-License-Identifier: MIT
using AetherNet.Aware;

namespace AetherNetService;

/// <summary>
/// The filters Aether Aware's one Bluetooth scan carries, kept here as data so that the rule they exist for is held by a
/// test rather than by a comment.
/// </summary>
/// <remarks>
/// <para>
/// Android pauses a scan whenever the screen is off unless at least one of its filters has a field set (Bluetooth's
/// <c>ScanManager.isFilteredScan</c>: "a valid filter need at least one field not empty"). A blank filter matches every
/// advert, but on its own it counts as no filter at all. Aware carried only a blank one, and so heard Bluetooth only while
/// somebody was looking at the screen: on StarDust, a Pixel Watch 3, 2026-12-02, its scan had run 16 s and been paused
/// 201 s.
/// </para>
/// <para>
/// So the scan carries the blank one, which still lets every advert through, and real ones beside it, which make Android
/// keep it running with the screen off, at the same pace as with it on. The real ones are the adverts that must never be
/// missed: Quiet help's message, and a drone's Remote ID.
/// </para>
/// </remarks>
internal static class AwareScanPlan
{
    /// <summary>A drone's Remote ID: service data under the ASTM's 16-bit ID, 0xFFFA (ASTM F3411).</summary>
    public static readonly Guid RemoteId = Guid.Parse("0000FFFA-0000-1000-8000-00805F9B34FB");

    /// <summary>
    /// The scan's filters, one per entry: a service-data ID matched with any content, or null for the blank filter that
    /// matches every advert.
    /// </summary>
    public static IReadOnlyList<Guid?> ServiceData { get; } =
    [
        null,                       // every advert in the air
        HelpAdvert.ServiceUuid,     // Quiet help's message, in either of AetherNet's own containers
        RemoteId,                   // a drone's Remote ID
    ];

    /// <summary>
    /// Whether Android counts a scan with these filters as filtered, and so keeps it running while the screen is off:
    /// true once any one of them has a field set.
    /// </summary>
    public static bool KeepsRunningWithTheScreenOff(IEnumerable<Guid?> filters) => filters.Any(f => f is not null);

    /// <summary>
    /// How long one scan may run before Android slows it down. Google's phones and watches set Bluetooth's
    /// <c>scan_timeout_millis</c> to 5 minutes (PixieDust and StarDust, 2026-12-02); after it a filtered scan drops to
    /// Android's low-power pace, 140 ms in every 1,400 (<c>ScanManager.regularScanTimeout</c>), and on PixieDust Aware went
    /// from 17 Bluetooth devices to 0 or 1.
    /// </summary>
    public static readonly TimeSpan AndroidScanTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How often the scan is stopped and started afresh, so that no one scan runs long enough to be slowed down. Android
    /// lets an app start 5 scans in any 30 seconds; this is one in 270, beside the mesh's own one in 30.
    /// </summary>
    public static readonly TimeSpan RestartEvery = TimeSpan.FromSeconds(270);

    /// <summary>Whether a scan started afresh this often never runs long enough for Android to slow it down.</summary>
    public static bool StaysAheadOfTheTimeout(TimeSpan restartEvery) => restartEvery < AndroidScanTimeout;
}
