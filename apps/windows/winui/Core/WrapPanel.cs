using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// A tiny content-sized wrap panel for settings chip groups. Unlike VariableSizedWrapGrid
/// this does not force every item to the same width, so short labels stay short.
/// </summary>
public sealed class WrapPanel : Panel
{
    public double HorizontalSpacing { get; set; } = 8;
    public double VerticalSpacing { get; set; } = 8;
    public bool UniformFill { get; set; }
    public double MinItemWidth { get; set; } = 152;
    public double MaxItemWidth { get; set; } = 216;

    private (int Cols, double CellWidth) ComputeUniformLayout(double maxWidth)
    {
        var cols = Math.Max(1, (int)Math.Floor((maxWidth + HorizontalSpacing) / (MinItemWidth + HorizontalSpacing)));
        var rawWidth = Math.Floor((maxWidth - (cols - 1) * HorizontalSpacing) / cols);
        var cellWidth = Math.Clamp(rawWidth, MinItemWidth, MaxItemWidth);
        return (cols, cellWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? double.PositiveInfinity
            : availableSize.Width;

        if (UniformFill && !double.IsInfinity(maxWidth))
        {
            var (cols, cellWidth) = ComputeUniformLayout(maxWidth);
            var coverSize = Math.Max(112, cellWidth - 8);
            double totalHeight = 0;
            double rowHeight = 0;
            var col = 0;
            foreach (var child in Children)
            {
                if (child is PlaylistMosaicCard mosaic)
                {
                    mosaic.SetCardSize(coverSize);
                }
                else if (child is AlbumCard album)
                {
                    album.SetCardSize(cellWidth);
                }
                child.Measure(new Size(cellWidth, double.PositiveInfinity));
                rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
                col++;
                if (col >= cols)
                {
                    totalHeight += rowHeight + VerticalSpacing;
                    rowHeight = 0;
                    col = 0;
                }
            }
            if (col > 0) totalHeight += rowHeight;
            else if (totalHeight > 0) totalHeight -= VerticalSpacing;
            return new Size(maxWidth, Math.Max(0, totalHeight));
        }

        double x = 0, y = 0, lineHeight = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var width = child.DesiredSize.Width;
            var height = child.DesiredSize.Height;
            if (x > 0 && x + width > maxWidth)
            {
                x = 0;
                y += lineHeight + VerticalSpacing;
                lineHeight = 0;
            }
            x += width + HorizontalSpacing;
            lineHeight = Math.Max(lineHeight, height);
        }
        return new Size(
            double.IsInfinity(maxWidth) ? Math.Max(0, x - HorizontalSpacing) : maxWidth,
            y + lineHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var maxWidth = double.IsInfinity(finalSize.Width) || finalSize.Width <= 0
            ? double.PositiveInfinity
            : finalSize.Width;

        if (UniformFill && !double.IsInfinity(maxWidth))
        {
            var (cols, cellWidth) = ComputeUniformLayout(maxWidth);
            var step = cellWidth + HorizontalSpacing;
            var totalRowWidth = cols * cellWidth + (cols - 1) * HorizontalSpacing;
            var leftOffset = Math.Max(0, Math.Floor((maxWidth - totalRowWidth) / 2.0));
            double y = 0;
            var count = Children.Count;
            for (var start = 0; start < count; start += cols)
            {
                var end = Math.Min(count, start + cols);
                double rowHeight = 0;
                for (var i = start; i < end; i++)
                {
                    rowHeight = Math.Max(rowHeight, Children[i].DesiredSize.Height);
                }
                for (var i = start; i < end; i++)
                {
                    var col = i - start;
                    Children[i].Arrange(new Rect(leftOffset + col * step, y, cellWidth, rowHeight));
                }
                y += rowHeight + VerticalSpacing;
            }
            return finalSize;
        }

        double x = 0, yLegacy = 0, lineHeight = 0;
        foreach (var child in Children)
        {
            var width = child.DesiredSize.Width;
            var height = child.DesiredSize.Height;
            if (x > 0 && x + width > maxWidth)
            {
                x = 0;
                yLegacy += lineHeight + VerticalSpacing;
                lineHeight = 0;
            }
            child.Arrange(new Rect(x, yLegacy, width, height));
            x += width + HorizontalSpacing;
            lineHeight = Math.Max(lineHeight, height);
        }
        return finalSize;
    }
}
