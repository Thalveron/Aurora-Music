using System;
using Windows.UI;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Resolved 3-layer same-hue palette for the borderless main window shell,
/// inset rounded content viewport, and 4-side soft recessed inner shadow.
/// Zero hardcoded blue: every color is derived dynamically from the active
/// theme primary color or dynamic cover color in HSL space.
/// </summary>
public readonly record struct RecessedShellColors(
    Color ShellColor,
    Color ShellOpaqueTop,
    Color ContentColor,
    Color ShadowBase,
    double TopAlpha,
    double BottomAlpha,
    double LeftAlpha,
    double RightAlpha,
    double TopExtent,
    double BottomExtent,
    double SideExtent)
{
    public static RecessedShellColors Lerp(RecessedShellColors a, RecessedShellColors b, double t)
    {
        var k = Math.Clamp(t, 0.0, 1.0);
        return new RecessedShellColors(
            LerpColor(a.ShellColor, b.ShellColor, k),
            LerpColor(a.ShellOpaqueTop, b.ShellOpaqueTop, k),
            LerpColor(a.ContentColor, b.ContentColor, k),
            LerpColor(a.ShadowBase, b.ShadowBase, k),
            a.TopAlpha + (b.TopAlpha - a.TopAlpha) * k,
            a.BottomAlpha + (b.BottomAlpha - a.BottomAlpha) * k,
            a.LeftAlpha + (b.LeftAlpha - a.LeftAlpha) * k,
            a.RightAlpha + (b.RightAlpha - a.RightAlpha) * k,
            a.TopExtent + (b.TopExtent - a.TopExtent) * k,
            a.BottomExtent + (b.BottomExtent - a.BottomExtent) * k,
            a.SideExtent + (b.SideExtent - a.SideExtent) * k);
    }

    private static Color LerpColor(Color x, Color y, double t) => Color.FromArgb(
        (byte)Math.Clamp((int)Math.Round(x.A + (y.A - x.A) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(x.R + (y.R - x.R) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(x.G + (y.G - x.G) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(x.B + (y.B - x.B) * t), 0, 255));
}

public static class RecessedShellPalette
{
    /// <summary>
    /// Derives the 3 same-hue layers (outer shell, inset content canvas, and 4-side inner shadow)
    /// from the currently active theme palette and optional dynamic cover color.
    /// </summary>
    public static RecessedShellColors Derive(
        ThemePalette palette,
        string appearance,
        bool hasWallpaperOrGlass,
        Color? dynamicCoverSeed = null)
    {
        // 1. Choose seed hue & saturation: prefer colorful dynamic cover when present,
        //    otherwise derive from the active theme accent/surface color; monochrome falls back to misty slate.
        double h;
        double s;
        var hasCoverHue = false;
        if (dynamicCoverSeed is { } cov)
        {
            RgbToHsl(cov, out var ch, out var cs, out _);
            if (cs >= 0.12)
            {
                h = ch;
                s = cs;
                hasCoverHue = true;
            }
            else
            {
                h = 216.0;
                s = 0.18;
            }
        }
        else
        {
            RgbToHsl(palette.Accent, out var ah, out var asat, out _);
            if (asat >= 0.10)
            {
                h = ah;
                s = asat;
            }
            else
            {
                h = 216.0;
                s = 0.16;
            }
        }

        if (palette.Dark)
        {
            // Dark mode & dark themes:
            // - Outer shell: same hue, slightly lower luminance & softer saturation (matte frosted wrap)
            // - Content canvas: same hue, slightly brighter & richer than outer shell
            // - Inner shadow: same hue deeply darkened (L ~ 0.032) + tiny trace of black (14%)
            var satBoost = hasCoverHue ? 0.50 : 0.36;
            var contentS = Math.Clamp(s * satBoost, 0.14, 0.52);
            var shellS = Math.Clamp(s * (satBoost * 0.80), 0.12, 0.40);
            var shadowS = Math.Clamp(s * 0.58, 0.18, 0.58);

            var shellOpaque = HslToRgb(h, shellS, hasCoverHue ? 0.112 : 0.104);
            var contentOpaque = HslToRgb(h, contentS, hasCoverHue ? 0.148 : 0.136);
            var shadowPure = HslToRgb(h, shadowS, 0.032);
            var shadowBase = BlendTowardBlack(shadowPure, 0.14);

            var shellColor = hasWallpaperOrGlass
                ? Color.FromArgb(0x90, shellOpaque.R, shellOpaque.G, shellOpaque.B)
                : shellOpaque;
            var contentColor = hasWallpaperOrGlass
                ? Color.FromArgb(0xB8, contentOpaque.R, contentOpaque.G, contentOpaque.B)
                : contentOpaque;

            return new RecessedShellColors(
                ShellColor: shellColor,
                ShellOpaqueTop: shellOpaque,
                ContentColor: contentColor,
                ShadowBase: shadowBase,
                TopAlpha: 0.28,
                BottomAlpha: 0.21,
                LeftAlpha: 0.18,
                RightAlpha: 0.17,
                TopExtent: 36.0,
                BottomExtent: 32.0,
                SideExtent: 30.0);
        }
        else
        {
            // Light mode & light mist themes:
            // - Outer shell: same hue soft mist noticeably deeper than pure white (L ~ 0.915)
            // - Content canvas: same hue airy bright surface (L ~ 0.985; crisp white for neutral LIGHT)
            // - Inner shadow: same hue softly darkened (L ~ 0.34, zero pure black -> never muddy)
            var isPureNeutralLight = !hasCoverHue && string.Equals(appearance, "LIGHT", StringComparison.OrdinalIgnoreCase);
            var shellS = isPureNeutralLight
                ? 0.16
                : Math.Clamp(s * (hasCoverHue ? 0.38 : 0.42), 0.12, 0.38);
            var contentS = isPureNeutralLight
                ? 0.04
                : Math.Clamp(s * 0.22, 0.06, 0.24);
            var shadowS = Math.Clamp(s * 0.45, 0.14, 0.42);

            var shellOpaque = HslToRgb(h, shellS, isPureNeutralLight ? 0.930 : 0.912);
            var contentOpaque = isPureNeutralLight
                ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF)
                : HslToRgb(h, contentS, 0.982);
            var shadowBase = HslToRgb(h, shadowS, 0.34);

            var shellColor = hasWallpaperOrGlass
                ? Color.FromArgb(0x96, shellOpaque.R, shellOpaque.G, shellOpaque.B)
                : shellOpaque;
            var contentColor = hasWallpaperOrGlass
                ? Color.FromArgb(0xCC, contentOpaque.R, contentOpaque.G, contentOpaque.B)
                : contentOpaque;

            return new RecessedShellColors(
                ShellColor: shellColor,
                ShellOpaqueTop: shellOpaque,
                ContentColor: contentColor,
                ShadowBase: shadowBase,
                TopAlpha: 0.10,
                BottomAlpha: 0.08,
                LeftAlpha: 0.065,
                RightAlpha: 0.065,
                TopExtent: 34.0,
                BottomExtent: 28.0,
                SideExtent: 26.0);
        }
    }

    private static Color BlendTowardBlack(Color c, double blackWeight)
    {
        var k = 1.0 - Math.Clamp(blackWeight, 0.0, 1.0);
        return Color.FromArgb(255,
            (byte)Math.Clamp((int)Math.Round(c.R * k), 0, 255),
            (byte)Math.Clamp((int)Math.Round(c.G * k), 0, 255),
            (byte)Math.Clamp((int)Math.Round(c.B * k), 0, 255));
    }

    public static void RgbToHsl(Color c, out double h, out double s, out double l)
    {
        var r = c.R / 255.0;
        var g = c.G / 255.0;
        var b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        l = (max + min) * 0.5;

        if (d < 1e-6)
        {
            h = 0.0;
            s = 0.0;
            return;
        }

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (Math.Abs(max - r) < 1e-6)
            h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
        else if (Math.Abs(max - g) < 1e-6)
            h = ((b - r) / d + 2.0) * 60.0;
        else
            h = ((r - g) / d + 4.0) * 60.0;
    }

    public static Color HslToRgb(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);

        if (s < 1e-6)
        {
            var v = (byte)Math.Clamp((int)Math.Round(l * 255.0), 0, 255);
            return Color.FromArgb(255, v, v, v);
        }

        var q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        var p = 2.0 * l - q;
        var hk = h / 360.0;

        static double HueToChannel(double p0, double q0, double t)
        {
            if (t < 0.0) t += 1.0;
            if (t > 1.0) t -= 1.0;
            if (t < 1.0 / 6.0) return p0 + (q0 - p0) * 6.0 * t;
            if (t < 0.5) return q0;
            if (t < 2.0 / 3.0) return p0 + (q0 - p0) * (2.0 / 3.0 - t) * 6.0;
            return p0;
        }

        var r = (byte)Math.Clamp((int)Math.Round(HueToChannel(p, q, hk + 1.0 / 3.0) * 255.0), 0, 255);
        var g = (byte)Math.Clamp((int)Math.Round(HueToChannel(p, q, hk) * 255.0), 0, 255);
        var b = (byte)Math.Clamp((int)Math.Round(HueToChannel(p, q, hk - 1.0 / 3.0) * 255.0), 0, 255);
        return Color.FromArgb(255, r, g, b);
    }
}
