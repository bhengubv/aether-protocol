// SPDX-License-Identifier: MIT

using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace Aether;

/// <summary>
/// The scanner's target, a square in the middle of the camera view, and reading a QR inside it from a camera picture.
/// </summary>
/// <remarks>
/// <para>
/// Platform-neutral on purpose: the head only hands over the picture's pixels, and Aether.Tests compiles this file in.
/// </para>
/// <para>
/// Found 2026-12-04, pairing a Redmi 12 with another phone: the scanner read nothing. ZXing.Net.Maui read a 640×480
/// picture of the whole view, and a pairing code (96 characters at error correction H, 61 modules across with its
/// quiet zone, about 3 cm on the phone showing it) came out under 3 pixels a module unless the camera was nearer than
/// it can focus. The scanner now reads a picture up to 1920×1080, and only inside the target, so a code there has
/// several pixels a module at a distance the camera focuses at.
/// </para>
/// </remarks>
public static class QrTarget
{
    /// <summary>The target's side, as a share of the view's narrower side.</summary>
    public const double Share = 0.68;

    /// <summary>
    /// How far past the target's edge a code is still read, as a share of its side, on each side. The picture and the
    /// preview are not promised to line up to the pixel, and a code half a module over the line is still the one meant.
    /// </summary>
    public const double Margin = 0.10;

    /// <summary>The largest picture read: what every Android camera streams beside a preview.</summary>
    public const int LongestSide = 1920, ShortestSide = 1080;

    /// <summary>The target in view units: a square in the middle.</summary>
    public static (double X, double Y, double Side) InView(double viewWidth, double viewHeight)
    {
        var side = Math.Min(viewWidth, viewHeight) * Share;
        return ((viewWidth - side) / 2, (viewHeight - side) / 2, side);
    }

    /// <summary>
    /// Where the target falls in a camera picture, in its pixels, with <see cref="Margin"/> around it: a square in the
    /// middle.
    /// </summary>
    /// <remarks>
    /// The preview fills the view, centred (CameraX's FILL_CENTER), so the picture maps to the view by one scale, the
    /// larger of the two that fill it. A picture in the sensor's own orientation is a quarter turn from a portrait view;
    /// a square in the middle is still a square in the middle once turned, so only the picture's sides swap for the
    /// scale. With no view size yet, the middle of the picture is read.
    /// </remarks>
    public static (int X, int Y, int Side) InFrame(int frameWidth, int frameHeight, double viewWidth, double viewHeight)
    {
        var shorter = Math.Min(frameWidth, frameHeight);
        double side;
        if (viewWidth <= 0 || viewHeight <= 0)
            side = shorter * Share * (1 + 2 * Margin);
        else
        {
            var turned = frameWidth > frameHeight != viewWidth > viewHeight;
            double across = turned ? frameHeight : frameWidth, down = turned ? frameWidth : frameHeight;
            var scale = Math.Max(viewWidth / across, viewHeight / down);   // view units to a picture pixel
            side = Math.Min(viewWidth, viewHeight) * Share * (1 + 2 * Margin) / scale;
        }

        var s = Math.Clamp((int)Math.Round(side), 1, shorter);
        return ((frameWidth - s) / 2, (frameHeight - s) / 2, s);
    }

    /// <summary>
    /// Which of the camera's picture sizes to read: the largest within <see cref="LongestSide"/> by
    /// <see cref="ShortestSide"/>, 16:9 first. Null when none fits.
    /// </summary>
    /// <remarks>
    /// ZXing.Net.Maui asks once for both the preview and the picture analysed, so the two come out the same shape and
    /// the preview shows what is read. 1920×1080 is a preview-sized pair every camera streams together. 16:9 because a
    /// phone's screen is taller than 4:3, and a 4:3 picture filling it loses more of its width to the crop, which is
    /// where the target is.
    /// </remarks>
    public static (int Width, int Height)? Pick(IEnumerable<(int Width, int Height)> available)
    {
        var fits = available
            .Where(s => s.Width > 0 && s.Height > 0
                && Math.Max(s.Width, s.Height) <= LongestSide && Math.Min(s.Width, s.Height) <= ShortestSide)
            .ToList();
        if (fits.Count == 0) return null;

        static bool Wide((int Width, int Height) s) =>
            Math.Abs((double)Math.Max(s.Width, s.Height) / Math.Min(s.Width, s.Height) - 16.0 / 9) < 0.03;

        return fits.OrderByDescending(Wide).ThenByDescending(s => (long)s.Width * s.Height).First();
    }

    /// <summary>One row of RGBA pixels as brightness (ITU-R BT.601 weights), into <paramref name="brightness"/>.</summary>
    public static void Brightness(ReadOnlySpan<byte> rgba, Span<byte> brightness)
    {
        for (int i = 0, p = 0; i < brightness.Length; i++, p += 4)
            brightness[i] = (byte)((rgba[p] * 77 + rgba[p + 1] * 150 + rgba[p + 2] * 29) >> 8);
    }

    private static readonly IDictionary<DecodeHintType, object> Hints = new Dictionary<DecodeHintType, object>
    {
        [DecodeHintType.TRY_HARDER] = true,
        [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.QR_CODE },
        [DecodeHintType.CHARACTER_SET] = "UTF-8",
    };

    /// <summary>
    /// The text of a QR in a square of brightness values <paramref name="side"/> pixels across, read row by row from
    /// the start of <paramref name="brightness"/>. Null when none reads.
    /// </summary>
    public static string? Read(byte[] brightness, int side)
    {
        var picture = new PlanarYUVLuminanceSource(brightness, side, side, 0, 0, side, side, false);
        var result = new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(picture)), Hints);
        return string.IsNullOrEmpty(result?.Text) ? null : result.Text;
    }
}
