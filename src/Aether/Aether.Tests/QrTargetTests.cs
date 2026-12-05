// SPDX-License-Identifier: MIT

extern alias service;

using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;
using Card = service::AetherNetNodeService.Host.Devices.PairingCard;
using Svg = service::AetherNet.Browser.QrSvg;
using Tag = service::AetherNet.Identity.AetherNetTag;

namespace Aether.Tests;

/// <summary>
/// The scanner's target and what it reads inside it (<see cref="QrTarget"/>, compiled in from the app's head).
/// </summary>
/// <remarks>
/// Found 2026-12-04: a Redmi 12 could not read another phone's pairing code. ZXing.Net.Maui read a 640×480 picture of
/// the whole view, and the code (61 modules across, about 3 cm on the showing phone) came out under 3 pixels a module
/// unless the camera was nearer than it can focus. These tests draw the code the way the showing phone does, from the
/// app's own renderer, into the picture a camera hands over, and read it the way the scanner does.
/// </remarks>
public sealed class QrTargetTests
{
    // A Redmi 12 in portrait, in view units, and the picture its camera hands over: 1920×1080, in the sensor's own
    // orientation, a quarter turn from the screen.
    private const double ViewWidth = 392.7, ViewHeight = 894.5;
    private const int FrameWidth = 1920, FrameHeight = 1080;

    // ── where the target is ───────────────────────────────────────────────────

    [Fact]
    public void The_target_is_a_square_in_the_middle_of_the_view()
    {
        var (x, y, side) = QrTarget.InView(ViewWidth, ViewHeight);

        Assert.Equal(ViewWidth * QrTarget.Share, side, 6);
        Assert.Equal((ViewWidth - side) / 2, x, 6);
        Assert.Equal((ViewHeight - side) / 2, y, 6);
    }

    [Fact]
    public void The_target_falls_in_the_middle_of_a_picture_turned_from_the_screen()
    {
        // The preview fills the view: the picture's 1080 across scales to the view's height (894.5 / 1920 a pixel).
        var scale = ViewHeight / 1920.0;
        var expected = (int)Math.Round(ViewWidth * QrTarget.Share * (1 + 2 * QrTarget.Margin) / scale);

        var turned = QrTarget.InFrame(FrameWidth, FrameHeight, ViewWidth, ViewHeight);
        var upright = QrTarget.InFrame(FrameHeight, FrameWidth, ViewWidth, ViewHeight);

        Assert.Equal(((FrameWidth - expected) / 2, (FrameHeight - expected) / 2, expected), turned);
        Assert.Equal(((FrameHeight - expected) / 2, (FrameWidth - expected) / 2, expected), upright);
    }

    [Fact]
    public void Before_the_view_has_a_size_the_middle_of_the_picture_is_read()
    {
        var (x, y, side) = QrTarget.InFrame(FrameWidth, FrameHeight, 0, 0);

        Assert.Equal((int)Math.Round(FrameHeight * QrTarget.Share * (1 + 2 * QrTarget.Margin)), side);
        Assert.Equal((FrameWidth - side) / 2, x);
        Assert.Equal((FrameHeight - side) / 2, y);
    }

    [Fact]
    public void The_largest_preview_sized_picture_is_read_16_by_9_first()
    {
        var phone = new[] { (4000, 3000), (1920, 1440), (1920, 1080), (1440, 1080), (1280, 720), (640, 480) };
        var fourByThree = new[] { (4000, 3000), (1920, 1440), (1440, 1080), (1280, 960), (640, 480) };

        Assert.Equal((1920, 1080), QrTarget.Pick(phone)!.Value);
        Assert.Equal((1440, 1080), QrTarget.Pick(fourByThree)!.Value);
        Assert.Null(QrTarget.Pick(new[] { (4000, 3000), (3840, 2160) }));
        Assert.Null(QrTarget.Pick(Array.Empty<(int, int)>()));
    }

    // ── reading a pairing code ────────────────────────────────────────────────

    /// <summary>
    /// A pairing code as the showing phone draws it (brand-blue eyes, round dots, the mark in the middle, error
    /// correction H), held a little crooked, slightly out of focus, through a camera's contrast and noise.
    /// </summary>
    [Theory]
    [InlineData(4.0)]
    [InlineData(5.0)]
    [InlineData(6.5)]
    [InlineData(9.0)]
    [InlineData(11.0)]
    public void A_pairing_code_inside_the_target_is_read(double pixelsPerModule)
    {
        var code = PairingCode();
        var frame = Camera(Svg.Render(code), pixelsPerModule, centre: (FrameWidth / 2.0, FrameHeight / 2.0), degrees: 6);

        Assert.Equal(code, ReadLikeTheScanner(frame));
    }

    [Fact]
    public void A_code_outside_the_target_is_not_read()
    {
        var code = PairingCode();
        var frame = Camera(Svg.Render(code), 6.5, centre: (260, 540), degrees: 0);

        Assert.Null(ReadLikeTheScanner(frame));
    }

    [Fact]
    public void A_pairing_code_is_the_length_these_tests_assume()
    {
        // 96 characters: version 9 at error correction H, 53 modules and the quiet zone. A longer card is denser.
        Assert.Equal(96, PairingCode().Length);
    }

    // ── the scanner's read, off the phone ─────────────────────────────────────

    /// <summary>What <c>ScannerPage</c> does with a picture on Android: the target's rows, as brightness, read.</summary>
    private static string? ReadLikeTheScanner(byte[] rgba)
    {
        var (x, y, side) = QrTarget.InFrame(FrameWidth, FrameHeight, ViewWidth, ViewHeight);
        var brightness = new byte[side * side];
        for (var r = 0; r < side; r++)
            QrTarget.Brightness(rgba.AsSpan(((y + r) * FrameWidth + x) * 4, side * 4), brightness.AsSpan(r * side, side));
        return QrTarget.Read(brightness, side);
    }

    private static string PairingCode()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        return Card.New(Tag.FromPublicKey(key), key).Format();
    }

    // ── a camera, looking at a phone showing the code ─────────────────────────

    /// <summary>
    /// The RGBA picture a camera hands over of <paramref name="svg"/> on a phone's white tile: drawn with
    /// <paramref name="pixelsPerModule"/>, turned by <paramref name="degrees"/>, on a dark card; then blurred, its contrast
    /// squeezed and noise added, as a camera does.
    /// </summary>
    private static byte[] Camera(string svg, double pixelsPerModule, (double X, double Y) centre, double degrees)
    {
        var size = double.Parse(Regex.Match(svg, "viewBox=\"0 0 ([0-9.]+) ").Groups[1].Value, CultureInfo.InvariantCulture);
        var picture = new Picture(FrameWidth, FrameHeight, centre, size, pixelsPerModule, degrees);

        picture.Fill(0x2c, 0x3e, 0x50);                                     // the card around the tile
        picture.RoundRect(-2.2, -2.2, size + 4.4, size + 4.4, 0, Colour("#ffffff"), null);   // the tile's padding

        string groupFill = "#000000";
        foreach (Match m in Regex.Matches(svg, "<(circle|rect|g)\\b([^>]*?)/?>|</g>"))
        {
            if (m.Value == "</g>") { groupFill = "#000000"; continue; }
            var a = Regex.Matches(m.Groups[2].Value, "([\\w-]+)=\"([^\"]*)\"").ToDictionary(x => x.Groups[1].Value, x => x.Groups[2].Value);
            double N(string name) => a.TryGetValue(name, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : 0;
            var fill = a.TryGetValue("fill", out var f) ? f : groupFill;

            switch (m.Groups[1].Value)
            {
                case "g":
                    groupFill = fill;
                    break;
                case "rect":
                    ((byte, byte, byte) Colour, double Width)? stroke = a.TryGetValue("stroke", out var sc) ? (Colour(sc), N("stroke-width")) : null;
                    picture.RoundRect(N("x"), N("y"), N("width"), N("height"), N("rx"), fill == "none" ? null : Colour(fill), stroke);
                    break;
                case "circle":
                    ((byte, byte, byte) Colour, double Width)? ring = a.TryGetValue("stroke", out var cs) ? (Colour(cs), N("stroke-width")) : null;
                    picture.Circle(N("cx"), N("cy"), N("r"), fill == "none" ? null : Colour(fill), ring);
                    break;
            }
        }

        return picture.Photograph(blur: 0.9, black: 30, white: 226, noise: 6, seed: 2026);
    }

    private static (byte R, byte G, byte B) Colour(string hex) =>
        (Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    /// <summary>
    /// A camera picture drawn shape by shape: each shape's pixels sampled 4×4 in the code's own units (modules), so the
    /// edges come out as a lens sees them, partly covered.
    /// </summary>
    private sealed class Picture(int width, int height, (double X, double Y) centre, double size, double scale, double degrees)
    {
        private readonly float[] _rgb = new float[width * height * 3];
        private readonly double _cos = Math.Cos(degrees * Math.PI / 180), _sin = Math.Sin(degrees * Math.PI / 180);

        public void Fill(byte r, byte g, byte b)
        {
            for (var i = 0; i < _rgb.Length; i += 3) { _rgb[i] = r; _rgb[i + 1] = g; _rgb[i + 2] = b; }
        }

        public void RoundRect(double x, double y, double w, double h, double radius, (byte, byte, byte)? fill, ((byte, byte, byte) Colour, double Width)? stroke)
        {
            double cx = x + w / 2, cy = y + h / 2, hx = w / 2, hy = h / 2, rr = Math.Min(radius, Math.Min(hx, hy));
            double Distance(double u, double v)
            {
                double qx = Math.Abs(u - cx) - (hx - rr), qy = Math.Abs(v - cy) - (hy - rr);
                return Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2)) + Math.Min(Math.Max(qx, qy), 0) - rr;
            }
            var reach = stroke?.Width / 2 ?? 0;
            if (fill is { } f) Paint(x, y, x + w, y + h, f, (u, v) => Distance(u, v) <= 0);
            if (stroke is { } s) Paint(x - reach, y - reach, x + w + reach, y + h + reach, s.Colour, (u, v) => Math.Abs(Distance(u, v)) <= reach);
        }

        public void Circle(double cx, double cy, double r, (byte, byte, byte)? fill, ((byte, byte, byte) Colour, double Width)? stroke)
        {
            double Distance(double u, double v) => Math.Sqrt((u - cx) * (u - cx) + (v - cy) * (v - cy)) - r;
            var reach = stroke?.Width / 2 ?? 0;
            if (fill is { } f) Paint(cx - r, cy - r, cx + r, cy + r, f, (u, v) => Distance(u, v) <= 0);
            if (stroke is { } s) Paint(cx - r - reach, cy - r - reach, cx + r + reach, cy + r + reach, s.Colour, (u, v) => Math.Abs(Distance(u, v)) <= reach);
        }

        /// <summary>Covers the picture's pixels where <paramref name="inside"/> holds, in proportion to how much of each it holds in.</summary>
        private void Paint(double u0, double v0, double u1, double v1, (byte R, byte G, byte B) colour, Func<double, double, bool> inside)
        {
            // The shape's box, in picture pixels.
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var (u, v) in new[] { (u0, v0), (u1, v0), (u0, v1), (u1, v1) })
            {
                var (px, py) = ToPicture(u, v);
                minX = Math.Min(minX, px); maxX = Math.Max(maxX, px); minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
            }

            for (var py = Math.Max(0, (int)Math.Floor(minY)); py <= Math.Min(height - 1, (int)Math.Ceiling(maxY)); py++)
            for (var px = Math.Max(0, (int)Math.Floor(minX)); px <= Math.Min(width - 1, (int)Math.Ceiling(maxX)); px++)
            {
                var covered = 0;
                for (var sy = 0; sy < 4; sy++)
                for (var sx = 0; sx < 4; sx++)
                {
                    var (u, v) = ToCode(px + (sx + 0.5) / 4, py + (sy + 0.5) / 4);
                    if (inside(u, v)) covered++;
                }
                if (covered == 0) continue;

                var a = covered / 16f;
                var i = (py * width + px) * 3;
                _rgb[i] += (colour.R - _rgb[i]) * a;
                _rgb[i + 1] += (colour.G - _rgb[i + 1]) * a;
                _rgb[i + 2] += (colour.B - _rgb[i + 2]) * a;
            }
        }

        private (double X, double Y) ToPicture(double u, double v)
        {
            double du = (u - size / 2) * scale, dv = (v - size / 2) * scale;
            return (centre.X + du * _cos - dv * _sin, centre.Y + du * _sin + dv * _cos);
        }

        private (double U, double V) ToCode(double x, double y)
        {
            double dx = x - centre.X, dy = y - centre.Y;
            return (size / 2 + (dx * _cos + dy * _sin) / scale, size / 2 + (-dx * _sin + dy * _cos) / scale);
        }

        /// <summary>The picture as a camera hands it over: blurred, between <paramref name="black"/> and <paramref name="white"/>, with noise; RGBA.</summary>
        public byte[] Photograph(double blur, int black, int white, int noise, int seed)
        {
            var radius = (int)Math.Ceiling(blur * 3);
            var kernel = Enumerable.Range(-radius, 2 * radius + 1).Select(k => Math.Exp(-k * k / (2 * blur * blur))).ToArray();
            var total = kernel.Sum();
            for (var k = 0; k < kernel.Length; k++) kernel[k] /= total;

            var across = new float[_rgb.Length];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            for (var c = 0; c < 3; c++)
            {
                double sum = 0;
                for (var k = -radius; k <= radius; k++)
                    sum += kernel[k + radius] * _rgb[(y * width + Math.Clamp(x + k, 0, width - 1)) * 3 + c];
                across[(y * width + x) * 3 + c] = (float)sum;
            }

            var random = new Random(seed);
            var rgba = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                for (var c = 0; c < 3; c++)
                {
                    double sum = 0;
                    for (var k = -radius; k <= radius; k++)
                        sum += kernel[k + radius] * across[(Math.Clamp(y + k, 0, height - 1) * width + x) * 3 + c];
                    var level = black + sum * (white - black) / 255 + random.Next(-noise, noise + 1);
                    rgba[(y * width + x) * 4 + c] = (byte)Math.Clamp(Math.Round(level), 0, 255);
                }
                rgba[(y * width + x) * 4 + 3] = 255;
            }
            return rgba;
        }
    }
}
