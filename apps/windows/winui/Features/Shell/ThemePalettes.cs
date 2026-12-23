using Windows.UI;

namespace AuroraWinUI.Features.Shell;

/// <summary>One resolved visual theme. Colors use Windows.UI.Color (ARGB).</summary>
public sealed record ThemePalette(
    bool Dark,
    bool Glass,
    Color Window,
    Color Sidebar,
    Color Card,
    Color Player,
    Color Field,
    Color Hairline,
    Color Text,
    Color Muted,
    Color Faint,
    Color Accent,
    Color OnAccent,
    Color Hover,
    Color Selected,
    Color Scrim,
    Color OrbA,
    Color OrbB,
    Color GradientTop,
    Color GradientBottom);

public static class ThemePalettes
{
    public static ThemePalette Resolve(string appearance, string family, bool systemDark)
    {
        var dark = appearance switch
        {
            "DARK" => true,
            "SYSTEM" => systemDark,
            _ => false,
        };
        var glass = family == "GLASS";
        return glass ? GlassTheme(dark) : ClassicTheme(appearance, dark);
    }

    private static Color Argb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);

    private static ThemePalette ClassicTheme(string appearance, bool dark)
    {
        if (dark)
        {
            return new ThemePalette(
                Dark: true, Glass: false,
                Window: Argb(0x12, 0x14, 0x18),
                Sidebar: Argb(0x16, 0x18, 0x1D),
                Card: Argb(0x1A, 0x1D, 0x23),
                Player: Argb(0x15, 0x17, 0x1C),
                Field: Argb(0x22, 0x26, 0x2E),
                Hairline: Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF),
                Text: Argb(0xF2, 0xF4, 0xF8),
                Muted: Argb(0xA4, 0xAC, 0xBA),
                Faint: Argb(0x76, 0x7E, 0x8C),
                Accent: Argb(0x7E, 0xA9, 0xFF),
                OnAccent: Argb(0x0A, 0x16, 0x26),
                Hover: Color.FromArgb(0x28, 0x7E, 0xA9, 0xFF),
                Selected: Color.FromArgb(0x44, 0x7E, 0xA9, 0xFF),
                Scrim: Color.FromArgb(0x66, 0, 0, 0),
                OrbA: Argb(0x7E, 0xA9, 0xFF), OrbB: Argb(0xA9, 0x8C, 0xFF),
                GradientTop: Argb(0x12, 0x14, 0x18), GradientBottom: Argb(0x12, 0x14, 0x18));
        }

        return appearance switch
        {
            "LIGHT_PINK" => new ThemePalette(
                Dark: false, Glass: false,
                Window: Argb(0xFC, 0xEB, 0xF2),
                Sidebar: Argb(0xF6, 0xDD, 0xE9),
                Card: Argb(0xFC, 0xEB, 0xF2),
                Player: Argb(0xF6, 0xDD, 0xE9),
                Field: Argb(0xF3, 0xD3, 0xE2),
                Hairline: Color.FromArgb(0x22, 0x00, 0x00, 0x00),
                Text: Argb(0x33, 0x20, 0x2A),
                Muted: Argb(0x74, 0x57, 0x65),
                Faint: Argb(0x9A, 0x7D, 0x8B),
                Accent: Argb(0xD6, 0x5A, 0x91),
                OnAccent: Argb(0xFF, 0xFF, 0xFF),
                Hover: Color.FromArgb(0x1F, 0xD6, 0x5A, 0x91),
                Selected: Color.FromArgb(0x33, 0xD6, 0x5A, 0x91),
                Scrim: Color.FromArgb(0x22, 0x33, 0x20, 0x2A),
                OrbA: Argb(0xFF, 0x8F, 0xC5), OrbB: Argb(0xA9, 0x8C, 0xFF),
                GradientTop: Argb(0xFC, 0xEB, 0xF2), GradientBottom: Argb(0xF6, 0xDD, 0xE9)),
            "LIGHT" => new ThemePalette(
                Dark: false, Glass: false,
                Window: Argb(0xF3, 0xF6, 0xFA),
                Sidebar: Argb(0xEB, 0xF0, 0xF6),
                Card: Argb(0xFF, 0xFF, 0xFF),
                Player: Argb(0xEB, 0xF0, 0xF6),
                Field: Argb(0xEA, 0xEF, 0xF5),
                Hairline: Color.FromArgb(0x22, 0x00, 0x00, 0x00),
                Text: Argb(0x1B, 0x24, 0x30),
                Muted: Argb(0x5B, 0x66, 0x75),
                Faint: Argb(0x8A, 0x94, 0xA3),
                Accent: Argb(0x1F, 0x5F, 0xD6),
                OnAccent: Argb(0xFF, 0xFF, 0xFF),
                Hover: Color.FromArgb(0x1F, 0x1F, 0x5F, 0xD6),
                Selected: Color.FromArgb(0x33, 0x1F, 0x5F, 0xD6),
                Scrim: Color.FromArgb(0x22, 0, 0, 0),
                OrbA: Argb(0x7E, 0xA9, 0xFF), OrbB: Argb(0xA9, 0x8C, 0xFF),
                GradientTop: Argb(0xFF, 0xFF, 0xFF), GradientBottom: Argb(0xF5, 0xF7, 0xFA)),
            _ => new ThemePalette(
                Dark: false, Glass: false,
                Window: Argb(0xEA, 0xF2, 0xFC),
                Sidebar: Argb(0xDC, 0xE9, 0xF8),
                Card: Argb(0xEA, 0xF2, 0xFC),
                Player: Argb(0xDC, 0xE9, 0xF8),
                Field: Argb(0xD4, 0xE3, 0xF3),
                Hairline: Color.FromArgb(0x24, 0x00, 0x00, 0x00),
                Text: Argb(0x18, 0x2A, 0x3A),
                Muted: Argb(0x56, 0x6B, 0x80),
                Faint: Argb(0x8A, 0x9C, 0xB0),
                Accent: Argb(0x28, 0x78, 0xD0),
                OnAccent: Argb(0xFF, 0xFF, 0xFF),
                Hover: Color.FromArgb(0x1F, 0x28, 0x78, 0xD0),
                Selected: Color.FromArgb(0x33, 0x28, 0x78, 0xD0),
                Scrim: Color.FromArgb(0x14, 0x18, 0x2A, 0x3A),
                OrbA: Argb(0x6C, 0x8C, 0xFF), OrbB: Argb(0xFF, 0x8F, 0xC7),
                GradientTop: Argb(0xEA, 0xF2, 0xFC), GradientBottom: Argb(0xDC, 0xE9, 0xF8)),
        };
    }

    private static ThemePalette GlassTheme(bool dark)
    {
        if (dark)
        {
            return new ThemePalette(
                Dark: true, Glass: true,
                Window: Argb(0x0E, 0x0A, 0x16),
                Sidebar: Color.FromArgb(0xB8, 0x16, 0x11, 0x24),
                Card: Color.FromArgb(0xA8, 0x1B, 0x14, 0x2E),
                Player: Color.FromArgb(0xC8, 0x16, 0x11, 0x24),
                Field: Color.FromArgb(0x30, 0xFF, 0x8F, 0xC5),
                Hairline: Color.FromArgb(0x38, 0xFF, 0x8F, 0xC5),
                Text: Argb(0xF6, 0xF1, 0xFB),
                Muted: Argb(0xC2, 0xB6, 0xD8),
                Faint: Argb(0x94, 0x89, 0xAB),
                Accent: Argb(0xFF, 0x8F, 0xC5),
                OnAccent: Argb(0x2A, 0x0F, 0x1F),
                Hover: Color.FromArgb(0x26, 0xFF, 0x8F, 0xC5),
                Selected: Color.FromArgb(0x40, 0xFF, 0x8F, 0xC5),
                Scrim: Color.FromArgb(0x4D, 0x00, 0x00, 0x00),
                OrbA: Argb(0xFF, 0x8F, 0xC5), OrbB: Argb(0xA9, 0x8C, 0xFF),
                GradientTop: Argb(0x1B, 0x0F, 0x2B), GradientBottom: Argb(0x0D, 0x07, 0x16));
        }
        return new ThemePalette(
            Dark: false, Glass: true,
            Window: Argb(0xFD, 0xF6, 0xFA),
            Sidebar: Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF),
            Card: Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF),
            Player: Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF),
            Field: Color.FromArgb(0x24, 0xD6, 0x5A, 0x91),
            Hairline: Color.FromArgb(0x44, 0xD6, 0x5A, 0x91),
            Text: Argb(0x2A, 0x1E, 0x26),
            Muted: Argb(0x7C, 0x66, 0x73),
            Faint: Argb(0xA3, 0x8C, 0x99),
            Accent: Argb(0xD6, 0x5A, 0x91),
            OnAccent: Argb(0xFF, 0xFF, 0xFF),
            Hover: Color.FromArgb(0x1F, 0xD6, 0x5A, 0x91),
            Selected: Color.FromArgb(0x33, 0xD6, 0x5A, 0x91),
            Scrim: Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF),
            OrbA: Argb(0xFF, 0x8F, 0xC5), OrbB: Argb(0xA9, 0x8C, 0xFF),
            GradientTop: Argb(0xFD, 0xF6, 0xFA), GradientBottom: Argb(0xF6, 0xE3, 0xEE));
    }
}
