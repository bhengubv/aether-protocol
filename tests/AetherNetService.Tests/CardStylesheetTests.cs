// SPDX-License-Identifier: MIT
using AetherNet.Browser;
using Xunit;

namespace AetherNetService.Tests;

/// <summary>
/// A card's own stylesheet — written by its author, carried by strangers, opened by anyone.
/// </summary>
/// <remarks>
/// A card is a signed JSON blob shown inert (AppInfo/AetherNet/02_REMAINING_WORK.md §2), and its author's stylesheet
/// is confined to the card (src/AetherNet.Browser/README.md). CardPage writes what <see cref="CardCss.Safe"/> returns
/// straight into a &lt;style&gt; element of the page the browser shows in its frame.
/// </remarks>
public class CardStylesheetTests
{
    [Theory]
    [InlineData("p { color: red } </style><script>alert(1)</script><style> a { color: blue }")]
    [InlineData("a { color: red </style><script>alert(1)</script><style> }")]
    public void A_cards_stylesheet_cannot_end_its_style_element(string written)
    {
        var kept = CardCss.Safe(written);

        Assert.DoesNotContain("</style", kept, StringComparison.OrdinalIgnoreCase);
    }
}
