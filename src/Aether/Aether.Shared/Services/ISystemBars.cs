// SPDX-License-Identifier: MIT
namespace Aether.Shared.Services;

/// <summary>
/// How much of the page the phone's own bars (the status bar, the navigation bar) cover, in the page's pixels, for a
/// head whose WebView may not say so itself.
/// </summary>
/// <remarks>
/// A WebView reports this to the page as <c>env(safe-area-inset-*)</c>, and the page's stylesheet reads it. Not every
/// one does: AngelDust's AOSP WebView 134 reports 0 while Android 16 draws every app under its status bar, so Aether's
/// header sat beneath the clock (2026-12-10). The app knows from its window and tells the page as well
/// (<c>--sys-top</c>, <c>--sys-bottom</c>); the stylesheet takes the larger of the two, so nothing is counted twice.
/// </remarks>
public interface ISystemBars
{
    /// <summary>Covered at the top and at the bottom, in CSS pixels.</summary>
    (double Top, double Bottom) Covered { get; }

    /// <summary>What is covered changed: the phone turned, or a bar came or went.</summary>
    event Action? Changed;
}
