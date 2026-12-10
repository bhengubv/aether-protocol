// SPDX-License-Identifier: MIT
using Aether.Shared.Services;
using Android.Views;
using AndroidX.Core.View;

namespace Aether.Platforms.Android;

/// <summary>
/// The window's bars over the page's WebView, measured on every layout: how far the status bar reaches down into it
/// and the navigation bar up into it, whatever the WebView itself reports.
/// </summary>
public sealed class AndroidSystemBars : Java.Lang.Object, ISystemBars, ViewTreeObserver.IOnGlobalLayoutListener
{
    /// <summary>The one the app's page and its WebView share.</summary>
    public static AndroidSystemBars Instance { get; } = new();

    private global::Android.Webkit.WebView? _view;

    /// <inheritdoc />
    public (double Top, double Bottom) Covered { get; private set; }

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>Measure over this WebView from now on.</summary>
    public void Watch(global::Android.Webkit.WebView view)
    {
        if (ReferenceEquals(_view, view)) return;
        _view?.ViewTreeObserver?.RemoveOnGlobalLayoutListener(this);
        _view = view;
        view.ViewTreeObserver?.AddOnGlobalLayoutListener(this);
        Measure();
    }

    /// <inheritdoc />
    public void OnGlobalLayout() => Measure();

    private void Measure()
    {
        var view = _view;
        if (view is null || ViewCompat.GetRootWindowInsets(view) is not { } insets) return;

        // Where the bars are, and where the WebView is, both in the window's own coordinates: what the bars cover is
        // only the part of them over the WebView, so a WebView laid out below the status bar is covered by nothing.
        var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout());
        var at = new int[2];
        view.GetLocationInWindow(at);
        var window = view.RootView?.Height ?? 0;
        var top = Math.Max(0, bars.Top - at[1]);
        var bottom = window > 0 ? Math.Max(0, at[1] + view.Height - (window - bars.Bottom)) : 0;

        var density = view.Resources?.DisplayMetrics?.Density is > 0 and var d ? d : 1f;
        var now = (Math.Round(top / density, 1), Math.Round(bottom / density, 1));
        if (now == Covered) return;

        Covered = now;
        Changed?.Invoke();
    }
}
