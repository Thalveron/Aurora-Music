using System;
using System.Globalization;
using Aurora.WinUI.Registry;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace Aurora.WinUI.Services;

/// <summary>
/// Single source of truth for building and theming navigation icons across the sidebar
/// and General Settings navigation management.
/// </summary>
public static class NavIconCatalog
{
    public static Color ResolveColor(NavEntry entry, ThemePalette palette, string sidebarIconStyle)
    {
        return sidebarIconStyle switch
        {
            "MONOCHROME" => palette.Muted,
            "THEME" => palette.Accent,
            _ => ParseHex(palette.Dark && !string.IsNullOrWhiteSpace(entry.IconColorDark)
                ? entry.IconColorDark!
                : entry.IconColor),
        };
    }

    /// <summary>
    /// Creates a 24x24 vector icon inside a Viewbox scaled cleanly to <paramref name="size"/>x<paramref name="size"/>.
    /// </summary>
    public static FrameworkElement? CreateVectorIconElement(string? vectorKey, double size, Brush foreground)
    {
        if (string.IsNullOrWhiteSpace(vectorKey)) return null;
        var canvas = BuildVectorCanvas(vectorKey, foreground);
        if (canvas is null) return null;
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas,
        };
    }

    /// <summary>
    /// Creates the unified icon element for any NavEntry (custom vector or FontIcon).
    /// </summary>
    public static FrameworkElement CreateNavEntryIcon(
        NavEntry entry,
        double size,
        ThemePalette palette,
        string sidebarIconStyle)
    {
        var brush = new SolidColorBrush(ResolveColor(entry, palette, sidebarIconStyle));
        if (!string.IsNullOrWhiteSpace(entry.VectorIconKey))
        {
            var vector = CreateVectorIconElement(entry.VectorIconKey, size, brush);
            if (vector is not null) return vector;
        }

        return new FontIcon
        {
            Glyph = entry.Glyph,
            FontSize = size,
            Foreground = brush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public static void RecolorVectorHost(FrameworkElement? element, Brush foreground)
    {
        if (element is Viewbox { Child: Canvas canvas })
        {
            foreach (var child in canvas.Children)
            {
                if (child is XamlPath path)
                {
                    if (path.Fill is not null) path.Fill = foreground;
                    if (path.Stroke is not null) path.Stroke = foreground;
                }
            }
        }
    }

    private static Canvas? BuildVectorCanvas(string vectorKey, Brush foreground)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        switch (vectorKey)
        {
            case "playing":
                // Audio rhythm waveform / equalizer: 4 clean rounded vertical bars
                canvas.Children.Add(FillPath("M4.9,9.6 A1.45,1.45 0 0 1 6.35,11.05 V15.95 A1.45,1.45 0 0 1 3.45,15.95 V11.05 A1.45,1.45 0 0 1 4.9,9.6 Z", foreground));
                canvas.Children.Add(FillPath("M9.65,3.6 A1.45,1.45 0 0 1 11.1,5.05 V18.95 A1.45,1.45 0 0 1 8.2,18.95 V5.05 A1.45,1.45 0 0 1 9.65,3.6 Z", foreground));
                canvas.Children.Add(FillPath("M14.4,7.0 A1.45,1.45 0 0 1 15.85,8.45 V18.15 A1.45,1.45 0 0 1 12.95,18.15 V8.45 A1.45,1.45 0 0 1 14.4,7.0 Z", foreground));
                canvas.Children.Add(FillPath("M19.15,5.2 A1.45,1.45 0 0 1 20.6,6.65 V17.35 A1.45,1.45 0 0 1 17.7,17.35 V6.65 A1.45,1.45 0 0 1 19.15,5.2 Z", foreground));
                return canvas;

            case "local":
                // Folder outline with crisp eighth-note inside
                canvas.Children.Add(StrokePath(
                    "M3.2,6.2 C3.2,5.1 4.1,4.2 5.2,4.2 H9.1 C9.65,4.2 10.18,4.45 10.52,4.88 L11.75,6.4 H18.8 C19.9,6.4 20.8,7.3 20.8,8.4 V17.8 C20.8,18.9 19.9,19.8 18.8,19.8 H5.2 C4.1,19.8 3.2,18.9 3.2,17.8 Z",
                    foreground, 1.9));
                canvas.Children.Add(FillPath(
                    "M12.6,9.2 L15.9,10.1 C16.3,10.22 16.55,10.6 16.45,11.0 C16.35,11.4 15.95,11.62 15.55,11.5 L13.15,10.85 V15.35 A2.05,1.65 0 1 1 11.55,13.9 V9.95 C11.55,9.4 12.08,9.05 12.6,9.2 Z",
                    foreground));
                return canvas;

            case "lists":
                // Three crisp playlist bars + eighth-note on bottom-right
                canvas.Children.Add(StrokePath("M3.2,5.6 H16.8", foreground, 2.0));
                canvas.Children.Add(StrokePath("M3.2,11.2 H13.8", foreground, 2.0));
                canvas.Children.Add(StrokePath("M3.2,16.8 H10.6", foreground, 2.0));
                canvas.Children.Add(FillPath(
                    "M17.0,9.4 L21.0,10.5 C21.45,10.62 21.72,11.08 21.6,11.52 C21.48,11.96 21.02,12.22 20.58,12.1 L17.75,11.32 V17.25 A2.35,1.95 0 1 1 15.95,15.55 V10.2 C15.95,9.62 16.48,9.25 17.0,9.4 Z",
                    foreground));
                return canvas;

            case "onlineLibrary":
                // Compass / discovery star: crisp ring + tilted diamond needle
                canvas.Children.Add(StrokePath(
                    "M12,2.6 A9.4,9.4 0 1 0 12,21.4 A9.4,9.4 0 1 0 12,2.6 Z",
                    foreground, 1.9));
                canvas.Children.Add(FillPath(
                    "M16.4,7.6 L13.9,13.9 L7.6,16.4 L10.1,10.1 Z M12,11.0 A1.0,1.0 0 1 0 12,13.0 A1.0,1.0 0 1 0 12,11.0 Z",
                    foreground, evenOdd: true));
                return canvas;

            case "radios":
                // Broadcast signal antenna waves: center emitter + mast + symmetric inner/outer wave arcs
                canvas.Children.Add(FillPath(
                    "M12,8.8 A2.3,2.3 0 1 0 12,13.4 A2.3,2.3 0 1 0 12,8.8 Z",
                    foreground));
                canvas.Children.Add(StrokePath("M12,13.4 V20.2", foreground, 1.95));
                canvas.Children.Add(StrokePath("M8.8,20.2 H15.2", foreground, 1.95));
                canvas.Children.Add(StrokePath("M7.9,7.4 A5.4,5.4 0 0 0 7.9,14.8", foreground, 1.85));
                canvas.Children.Add(StrokePath("M16.1,7.4 A5.4,5.4 0 0 1 16.1,14.8", foreground, 1.85));
                canvas.Children.Add(StrokePath("M4.9,4.9 A9.2,9.2 0 0 0 4.9,17.3", foreground, 1.85));
                canvas.Children.Add(StrokePath("M19.1,4.9 A9.2,9.2 0 0 1 19.1,17.3", foreground, 1.85));
                return canvas;

            case "recent":
                // Clock face with crisp history arrow & hands
                canvas.Children.Add(StrokePath(
                    "M12,3.0 A9.0,9.0 0 1 1 4.2,16.5",
                    foreground, 1.95));
                canvas.Children.Add(StrokePath("M3.4,12.2 L4.1,16.7 L8.4,15.6", foreground, 1.9));
                canvas.Children.Add(StrokePath("M12,7.2 V12.2 L15.6,14.2", foreground, 1.95));
                return canvas;

            case "stats":
                // Three rounded vertical equalizer/bar-chart columns + baseline
                canvas.Children.Add(FillPath("M5.2,12.2 A1.55,1.55 0 0 1 6.75,13.75 V19.0 A1.55,1.55 0 0 1 3.65,19.0 V13.75 A1.55,1.55 0 0 1 5.2,12.2 Z", foreground));
                canvas.Children.Add(FillPath("M12.0,4.2 A1.55,1.55 0 0 1 13.55,5.75 V19.0 A1.55,1.55 0 0 1 10.45,19.0 V5.75 A1.55,1.55 0 0 1 12.0,4.2 Z", foreground));
                canvas.Children.Add(FillPath("M18.8,8.4 A1.55,1.55 0 0 1 20.35,9.95 V19.0 A1.55,1.55 0 0 1 17.25,19.0 V9.95 A1.55,1.55 0 0 1 18.8,8.4 Z", foreground));
                return canvas;

            case "offlineCache":
                // Download arrow into clean horizontal tray
                canvas.Children.Add(StrokePath("M12,3.6 V14.8", foreground, 2.0));
                canvas.Children.Add(StrokePath("M7.6,10.8 L12,15.2 L16.4,10.8", foreground, 2.0));
                canvas.Children.Add(StrokePath("M4.2,15.8 V18.2 C4.2,19.2 5.0,20.0 6.0,20.0 H18.0 C19.0,20.0 19.8,19.2 19.8,18.2 V15.8", foreground, 2.0));
                return canvas;

            case "ambient":
                // Soft crescent moon + gentle calm wave
                canvas.Children.Add(StrokePath(
                    "M15.8,4.2 A7.4,7.4 0 1 0 19.6,14.6 A5.8,5.8 0 1 1 15.8,4.2 Z",
                    foreground, 1.85));
                canvas.Children.Add(StrokePath("M4.0,19.6 Q8.0,17.2 12.0,19.6 T20.0,19.6", foreground, 1.8));
                return canvas;

            default:
                return null;
        }
    }

    private static XamlPath FillPath(string data, Brush fill, bool evenOdd = false)
    {
        var geometry = ParseGeometry(data);
        if (evenOdd && geometry is PathGeometry pg)
        {
            pg.FillRule = FillRule.EvenOdd;
        }
        return new XamlPath
        {
            Data = geometry,
            Fill = fill,
        };
    }

    private static XamlPath StrokePath(string data, Brush stroke, double thickness) => new()
    {
        Data = ParseGeometry(data),
        Stroke = stroke,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
    };

    private static Geometry ParseGeometry(string data) =>
        (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);

    public static Color ParseHex(string hex)
    {
        var clean = (hex ?? "").Trim().TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return Color.FromArgb(255, 0x25, 0x7A, 0xFD);
    }
}
