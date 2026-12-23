using System;
using System.Threading.Tasks;
using UiColor = Windows.UI.Color;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// Atmospheric cover-derived palette shared across Now Playing, Full-Window Playing,
/// Bottom Mini-Lyric, and Desktop Lyrics. Delegates extraction to the unified
/// chroma-weighted LuminousPaletteExtractor so all views stay 100% consistent.
/// </summary>
public sealed record CoverAmbientPalette(
    UiColor TopColor,
    UiColor MidColor,
    UiColor BottomColor,
    UiColor OrbPrimary,
    UiColor OrbSecondary,
    UiColor AccentColor,
    UiColor LyricSungColor,
    UiColor LyricUnsungColor,
    UiColor DesktopSungColor,
    UiColor DesktopUnsungColor,
    bool IsLightSurface = false,
    UiColor? SweepGlowColor = null,
    UiColor? ChromePrimary = null,
    UiColor? ChromeSecondary = null,
    UiColor? ChromePillBg = null)
{
    public static CoverAmbientPalette Default { get; } = FromLuminous(LuminousPalette.Default);

    public static CoverAmbientPalette FromLuminous(LuminousPalette p) => new(
        TopColor: p.BgTop,
        MidColor: p.BgMid,
        BottomColor: p.BgBottom,
        OrbPrimary: p.OrbPrimary,
        OrbSecondary: p.OrbSecondary,
        AccentColor: p.AccentColor,
        LyricSungColor: p.SungColor,
        LyricUnsungColor: p.UnsungActiveColor,
        DesktopSungColor: p.DesktopSungColor.A > 0 ? p.DesktopSungColor : p.SungColor,
        DesktopUnsungColor: p.DesktopUnsungColor.A > 0 ? p.DesktopUnsungColor : p.UnsungActiveColor,
        IsLightSurface: p.IsLightSurface,
        SweepGlowColor: p.SweepEdgeColor,
        ChromePrimary: p.ChromePrimary,
        ChromeSecondary: p.ChromeSecondary,
        ChromePillBg: p.ChromePillBg);

    public static CoverAmbientPalette Lerp(CoverAmbientPalette a, CoverAmbientPalette b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new CoverAmbientPalette(
            LerpColor(a.TopColor, b.TopColor, t),
            LerpColor(a.MidColor, b.MidColor, t),
            LerpColor(a.BottomColor, b.BottomColor, t),
            LerpColor(a.OrbPrimary, b.OrbPrimary, t),
            LerpColor(a.OrbSecondary, b.OrbSecondary, t),
            LerpColor(a.AccentColor, b.AccentColor, t),
            LerpColor(a.LyricSungColor, b.LyricSungColor, t),
            LerpColor(a.LyricUnsungColor, b.LyricUnsungColor, t),
            LerpColor(a.DesktopSungColor, b.DesktopSungColor, t),
            LerpColor(a.DesktopUnsungColor, b.DesktopUnsungColor, t),
            IsLightSurface: t >= 0.5 ? b.IsLightSurface : a.IsLightSurface,
            SweepGlowColor: LerpColor(a.SweepGlowColor ?? a.LyricSungColor, b.SweepGlowColor ?? b.LyricSungColor, t),
            ChromePrimary: LerpColor(a.ChromePrimary ?? UiColor.FromArgb(255, 255, 255, 255), b.ChromePrimary ?? UiColor.FromArgb(255, 255, 255, 255), t),
            ChromeSecondary: LerpColor(a.ChromeSecondary ?? UiColor.FromArgb(196, 255, 255, 255), b.ChromeSecondary ?? UiColor.FromArgb(196, 255, 255, 255), t),
            ChromePillBg: LerpColor(a.ChromePillBg ?? UiColor.FromArgb(0x18, 255, 255, 255), b.ChromePillBg ?? UiColor.FromArgb(0x18, 255, 255, 255), t));
    }

    private static UiColor LerpColor(UiColor a, UiColor b, double t) => UiColor.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t),
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}

public static class CoverPaletteExtractor
{
    public static async Task<CoverAmbientPalette> ExtractAsync(string? imagePath)
    {
        var luminous = await LuminousPaletteExtractor.ExtractAsync(imagePath).ConfigureAwait(false);
        return CoverAmbientPalette.FromLuminous(luminous);
    }
}
