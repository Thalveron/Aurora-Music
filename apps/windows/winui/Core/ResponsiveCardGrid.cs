using System;

namespace Aurora.WinUI.Controls;

/// <summary>
/// Shared responsive card-grid calculator used across Home, Collection (Albums/Artists/Discover),
/// Playlists, and Online Library so every cover-card row fills the available container width
/// symmetrically without leaving an asymmetric half-column void on the right.
/// </summary>
public readonly record struct CardGridMetrics(int Columns, double SlotWidth, double CardWidth, double SlotHeight);

public static class ResponsiveCardGrid
{
    public static CardGridMetrics Compute(
        double viewportWidth,
        double minCardWidth = 152,
        double maxCardWidth = 216,
        double horizontalGap = 14,
        double textFooterHeight = 56,
        double scrollbarReserve = 14)
    {
        if (double.IsNaN(viewportWidth) || double.IsInfinity(viewportWidth) || viewportWidth <= 0)
        {
            return new CardGridMetrics(1, minCardWidth + horizontalGap, minCardWidth, minCardWidth + textFooterHeight);
        }

        var usable = Math.Max(minCardWidth + horizontalGap, viewportWidth - scrollbarReserve);
        var cols = Math.Max(1, (int)Math.Floor(usable / (minCardWidth + horizontalGap)));
        var rawSlot = Math.Floor(usable / cols);
        var cardWidth = Math.Clamp(rawSlot - horizontalGap, minCardWidth, maxCardWidth);
        var slotWidth = cardWidth + horizontalGap;
        var slotHeight = cardWidth + textFooterHeight;
        return new CardGridMetrics(cols, slotWidth, cardWidth, slotHeight);
    }
}
