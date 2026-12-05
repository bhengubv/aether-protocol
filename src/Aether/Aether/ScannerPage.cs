// SPDX-License-Identifier: MIT

using System.Linq;
using Microsoft.Extensions.Logging;
using ZXing.Net.Maui;
using ZXing.Net.Maui.Controls;

namespace Aether;

/// <summary>
/// A full-screen camera with a target square in the middle. It reads the first QR inside the square, once.
///
/// <para>
/// Built in code, not XAML: it is tiny and created by the scanner bridge, not navigated to as a route.
/// It exists as a native MAUI page because the app's UI is Blazor in a WebView and ZXing's reader is a
/// MAUI control, not an HTML element — so the bridge pushes this modally over the WebView host, and it
/// reports back through the callback the moment a code decodes or the person cancels.
/// </para>
/// <para>
/// On Android this page reads the camera's pictures itself, only inside the target and at up to 1920×1080
/// (<see cref="QrTarget"/>), instead of leaving ZXing.Net.Maui to read 640×480 pictures of the whole view: a
/// pairing code on another phone was too small in those to read on a Redmi 12. Elsewhere ZXing.Net.Maui
/// reads, and the square shows where to hold the code.
/// </para>
/// </summary>
public sealed class ScannerPage : ContentPage
{
    /// <summary>The least time between two reads, so a slow phone still has the processor for its preview.</summary>
    private const int ReadEveryMilliseconds = 100;

    /// <summary>How often the log says how reading is going, while nothing has been read.</summary>
    private const int TellEveryMilliseconds = 5000;

    private readonly Action<string?> _done;
    private readonly ILogger? _log;
    private readonly CameraBarcodeReaderView _reader;
    private int _reported;

    public ScannerPage(Action<string?> done, ILogger? log = null)
    {
        _done = done;
        _log = log;
        Title = "Scan a code";
        BackgroundColor = Colors.Black;

        _reader = new CameraBarcodeReaderView
        {
            Options = new BarcodeReaderOptions
            {
                // A QR is all an invite or a pairing code is ever encoded as; reading only that is faster and
                // refuses a stray barcode that is not ours.
                Formats = BarcodeFormat.QrCode,
                TryHarder = true,
                CameraResolutionSelector = Resolution,
            },
#if ANDROID
            IsDetecting = false,   // this page reads the pictures itself, inside the target
#endif
        };
        _reader.BarcodesDetected += OnDetected;
#if ANDROID
        _reader.FrameReady += OnFrame;
        _reader.SizeChanged += (_, _) => _view = new ViewSize(_reader.Width, _reader.Height);
#endif

        // The target: the camera dimmed around a clear square, with its corners marked. A tap focuses there.
        var target = new GraphicsView { Drawable = new Target() };
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, e) => { if (e.GetPosition(_reader) is { } at) _reader.Focus(at); };
        target.GestureRecognizers.Add(tap);

        var hint = new Label
        {
            Text = "Fit the code inside the square",
            TextColor = Colors.White,
            FontSize = 20,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(24, 64, 24, 0),
        };

        var cancel = new Button
        {
            Text = "Cancel",
            Margin = new Thickness(24, 0, 24, 40),
            VerticalOptions = LayoutOptions.End,
        };
        cancel.Clicked += (_, _) => Report(null);

        Content = new Grid { Children = { _reader, target, hint, cancel } };
    }

    /// <summary>The camera's picture: the largest <see cref="QrTarget.Pick"/> takes, or the library's own choice.</summary>
    private static CameraResolution Resolution(IReadOnlyList<CameraResolution> available)
    {
        var pick = QrTarget.Pick(available.Select(r => (r.Width, r.Height)));
        return (pick is { } p ? available.FirstOrDefault(r => r.Width == p.Width && r.Height == p.Height) : null)
            ?? available.FirstOrDefault()!;
    }

    private void OnDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        var value = e.Results?.FirstOrDefault()?.Value;
        if (!string.IsNullOrWhiteSpace(value)) Report(value);
    }

    // The hardware / gesture back is a cancel too, not a way to leave the callback unanswered.
    protected override bool OnBackButtonPressed()
    {
        Report(null);
        return true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _reader.BarcodesDetected -= OnDetected;
#if ANDROID
        _reader.FrameReady -= OnFrame;
#endif
    }

    private void Report(string? value)
    {
        if (Interlocked.Exchange(ref _reported, 1) != 0) return;   // first code (or first cancel) wins; ignore the rest
        _done(value);
    }

    /// <summary>The square, the dimmed camera around it, and its corners.</summary>
    private sealed class Target : IDrawable
    {
        public void Draw(ICanvas canvas, RectF bounds)
        {
            var (x, y, side) = QrTarget.InView(bounds.Width, bounds.Height);
            float left = (float)x, top = (float)y, s = (float)side, right = left + s, bottom = top + s;

            canvas.FillColor = Color.FromRgba(0, 0, 0, 150);
            canvas.FillRectangle(0, 0, bounds.Width, top);
            canvas.FillRectangle(0, bottom, bounds.Width, bounds.Height - bottom);
            canvas.FillRectangle(0, top, left, s);
            canvas.FillRectangle(right, top, bounds.Width - right, s);

            canvas.StrokeColor = Colors.White;
            canvas.StrokeSize = 6;
            canvas.StrokeLineCap = LineCap.Round;
            var arm = s * 0.16f;
            foreach (var (cx, cy, dx, dy) in new[] { (left, top, 1f, 1f), (right, top, -1f, 1f), (left, bottom, 1f, -1f), (right, bottom, -1f, -1f) })
            {
                canvas.DrawLine(cx, cy, cx + dx * arm, cy);
                canvas.DrawLine(cx, cy, cx, cy + dy * arm);
            }
        }
    }

#if ANDROID
    private sealed record ViewSize(double Width, double Height);

    private volatile ViewSize _view = new(0, 0);
    private byte[] _row = [];
    private byte[] _brightness = [];
    private long _lastRead;
    private long _started;
    private long _lastTold;
    private int _tries;
    private long _reading;
    private bool _toldFrame;
    private bool _toldFault;

    /// <summary>
    /// A camera picture, on the camera's own thread. Read here and now: its pixels are the camera's, and go back to it
    /// when this returns. A picture that comes while one is still being read is dropped by CameraX, which keeps only the
    /// latest.
    /// </summary>
    private void OnFrame(object? sender, CameraFrameBufferEventArgs e)
    {
        if (Volatile.Read(ref _reported) != 0) return;
        var now = Environment.TickCount64;
        if (now - _lastRead < ReadEveryMilliseconds) return;
        if (_started == 0) { _started = now; _lastTold = now; }

        try
        {
            var text = ReadFrame(e.Data);
            _tries++;
            _reading += Environment.TickCount64 - now;
            if (text is not null)
            {
                // Never the text: a pairing code carries its secret.
                _log?.LogInformation("Scanner read a code after {Tries} tries in {Seconds:0.0} s", _tries, (Environment.TickCount64 - _started) / 1000.0);
                Report(text);
                return;
            }

            if (now - _lastTold >= TellEveryMilliseconds)
            {
                _log?.LogInformation("Scanner: {Tries} tries in {Seconds:0} s, {Each} ms each, no code read yet",
                    _tries, (now - _started) / 1000.0, _reading / Math.Max(1, _tries));
                _lastTold = now;
            }
        }
        catch (Exception ex)
        {
            if (!_toldFault)
            {
                _toldFault = true;
                _log?.LogWarning(ex, "Scanner could not read a camera picture: {Type}: {Message}", ex.GetType().Name, ex.Message);
            }
        }
        finally
        {
            _lastRead = Environment.TickCount64;
        }
    }

    /// <summary>The text of a QR inside the target in this picture, or null.</summary>
    private string? ReadFrame(ZXing.Net.Maui.Readers.PixelBufferHolder frame)
    {
        var pixels = frame.Data;
        int width = (int)frame.Size.Width, height = (int)frame.Size.Height;
        if (pixels is null || width <= 0 || height <= 0) return null;

        // ZXing.Net.Maui hands the picture over as packed RGBA: four bytes a pixel, row after row.
        if (pixels.Limit() < width * height * 4)
            throw new InvalidOperationException($"a {width}×{height} picture came with {pixels.Limit()} bytes, short of packed RGBA");

        var view = _view;
        var (x, y, side) = QrTarget.InFrame(width, height, view.Width, view.Height);
        if (!_toldFrame)
        {
            _toldFrame = true;
            _log?.LogInformation("Scanner reading {Width}×{Height} pictures inside a {Side}-pixel square, for a {ViewWidth:0}×{ViewHeight:0} view; direct: {Direct}",
                width, height, side, view.Width, view.Height, pixels.IsDirect);
            MainThread.BeginInvokeOnMainThread(_reader.AutoFocus);   // once, on the target, now the camera is up
        }

        var bytes = side * 4;
        if (_row.Length < bytes) _row = new byte[bytes];
        if (_brightness.Length < side * side) _brightness = new byte[side * side];

        var address = pixels.GetDirectBufferAddress();
        for (var r = 0; r < side; r++)
        {
            var at = ((y + r) * width + x) * 4;
            if (address != IntPtr.Zero)
                System.Runtime.InteropServices.Marshal.Copy(address + at, _row, 0, bytes);
            else
            {
                pixels.Position(at);
                pixels.Get(_row, 0, bytes);
            }
            QrTarget.Brightness(_row.AsSpan(0, bytes), _brightness.AsSpan(r * side, side));
        }

        return QrTarget.Read(_brightness, side);
    }
#endif
}
