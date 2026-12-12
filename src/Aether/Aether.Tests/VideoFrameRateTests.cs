// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;
using Xunit;

namespace Aether.Tests;

/// <summary>
/// The camera's frames go out at the rate the page asks for: fifteen a second while only this phone's camera is on, ten
/// while the other person's picture is being shown here too.
/// </summary>
/// <remarks>
/// <para>
/// The page looks for a new camera frame on a timer and sends one only when long enough has passed since the last. A
/// frame can only go at a look, so a rate that did not fall on a look came out at the next one down: looking fifteen
/// times a second, the ten asked for both ways went at every second look, 7.5 a second. PixieDust and AngelDust each sent
/// 75 frames in every ten seconds of a two-way call (2026-12-12), and the cap of five before it came out at four.
/// </para>
/// <para>
/// Read from the script itself, as <see cref="LinkSizingTests"/> reads its bitrate, and played out against a camera that
/// makes its frames at the rate the page asks it for. The rule played here is the script's own: the last test holds the
/// script to it, line for line.
/// </para>
/// </remarks>
public class VideoFrameRateTests
{
    [Fact]
    public void One_camera_on_sends_the_camera_rate()
    {
        var page = Page.Read();

        var sent = page.SentInTenSeconds(target: page.Fps);

        Assert.InRange(sent, 10 * page.Fps - page.Fps / 2, 10 * page.Fps + page.Fps / 2);
    }

    [Fact]
    public void Both_cameras_on_send_the_rate_asked_for_both_ways()
    {
        var page = Page.Read();

        var sent = page.SentInTenSeconds(target: page.FpsBothWays);

        Assert.InRange(sent, 10 * page.FpsBothWays - page.FpsBothWays / 2, 10 * page.FpsBothWays + page.FpsBothWays / 2);
    }

    /// <summary>The script still paces the way these tests play it.</summary>
    [Fact]
    public void The_page_paces_capture_by_the_rule_played_here()
    {
        var script = File.ReadAllText(ScriptPath());

        Assert.Contains("frameRate: { ideal: FPS, max: FPS },", script);
        Assert.Contains("const LOOK_EVERY_MS = Math.round(1000 / (2 * FPS));", script);
        Assert.Contains("}, LOOK_EVERY_MS);", script);
        Assert.Contains("if (cur.video.currentTime === cur.lastStamp) { stat.sameFrame++; return; }", script);
        Assert.Contains("const target = peers.size > 0 ? FPS_BOTH_WAYS : FPS;", script);
        Assert.Contains("if (now0 - cur.lastSentAt < (1000 / target) - 2) { stat.pacedDown++; return; }", script);
    }

    /// <summary>The page's capture loop, as its script sets it.</summary>
    private sealed record Page(int Fps, int FpsBothWays, int LookEveryMs)
    {
        public static Page Read()
        {
            var script = File.ReadAllText(ScriptPath());
            var fps = Constant(script, "FPS");

            // Math.round in the script, which takes a half up.
            return new Page(fps, Constant(script, "FPS_BOTH_WAYS"), (int)Math.Floor(1000.0 / (2 * fps) + 0.5));
        }

        /// <summary>
        /// Ten seconds of the loop: a look every <see cref="LookEveryMs"/>, and a frame sent at a look when the camera has
        /// made a new one since the last sent and <c>(1000 / target) - 2</c> ms have passed since then. The camera makes
        /// <see cref="Fps"/> frames a second, as the page asks it to.
        /// </summary>
        public int SentInTenSeconds(int target)
        {
            var cameraEveryMs = 1000.0 / Fps;
            var lastSentAt = double.NegativeInfinity;
            var lastStamp = -1L;
            var sent = 0;
            for (var now = 0; now < 10_000; now += LookEveryMs)
            {
                var stamp = (long)Math.Floor(now / cameraEveryMs);
                if (stamp == lastStamp) continue;
                if (now - lastSentAt < 1000.0 / target - 2) continue;
                lastSentAt = now;
                lastStamp = stamp;
                sent++;
            }

            return sent;
        }

        private static int Constant(string script, string name)
        {
            var m = Regex.Match(script, $@"^const {name} = (\d+);", RegexOptions.Multiline);
            Assert.True(m.Success, $"the script no longer sets {name} as a number");
            return int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static string ScriptPath([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "Aether.Shared", "wwwroot", "js", "aether-video.js");
}
