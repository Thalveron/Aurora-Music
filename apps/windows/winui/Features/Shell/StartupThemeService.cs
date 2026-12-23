using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;
using Aurora.WinUI;
using AuroraWinUI.Core;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Synchronously reads the persisted appearance & shell preferences from session.json before
/// Application.InitializeComponent() and MainWindow construction, so WinUI 3's ApplicationTheme,
/// ResourceDictionary brushes, DWM dark caption, and initial WM_ERASEBKGND paint all match the
/// user's chosen theme from Frame 1 with zero light/white flash.
/// </summary>
public sealed record StartupThemeSnapshot(
    string Appearance,
    string ThemeFamily,
    string Style,
    string AccentColorHex,
    string HoverColor,
    string SelectionColor,
    string HoverColorHex,
    string SelectionColorHex,
    string SidebarIconStyle,
    bool HasCustomBackground,
    IReadOnlyList<string>? HiddenPages,
    IReadOnlyList<string>? NavOrder,
    bool IsDark,
    ThemePalette Palette,
    RecessedShellColors Recessed,
    bool CloseToTray = true);

public static class StartupThemeService
{
    public static StartupThemeSnapshot Current { get; private set; } = CreateDefault();

    public static bool DetectSystemDark()
    {
        try
        {
            var ui = new UISettings();
            var bg = ui.GetColorValue(UIColorType.Background);
            return (bg.R * 299 + bg.G * 587 + bg.B * 114) < 128000;
        }
        catch (Exception ex)
        {
            AppLogger.Diag("StartupThemeService", $"System dark detection fallback: {ex.Message}");
            return false;
        }
    }

    private static StartupThemeSnapshot CreateDefault()
    {
        var systemDark = DetectSystemDark();
        const string appearance = "DARK";
        const string family = "CLASSIC";
        var palette = ResolvePalette(appearance, family, "OCEAN", "", systemDark);
        var recessed = RecessedShellPalette.Derive(palette, appearance, false, null);
        return new StartupThemeSnapshot(
            Appearance: appearance,
            ThemeFamily: family,
            Style: "OCEAN",
            AccentColorHex: "",
            HoverColor: "LIGHT_BLUE",
            SelectionColor: "LIGHT_BLUE",
            HoverColorHex: "",
            SelectionColorHex: "",
            SidebarIconStyle: "COLORED",
            HasCustomBackground: false,
            HiddenPages: null,
            NavOrder: null,
            IsDark: palette.Dark,
            Palette: palette,
            Recessed: recessed,
            CloseToTray: true);
    }

    /// <summary>
    /// Reads session.json synchronously on startup. Never throws; falls back cleanly to factory defaults.
    /// </summary>
    public static StartupThemeSnapshot InitializeSynchronously()
    {
        var systemDark = DetectSystemDark();
        var appearance = "DARK";
        var family = "CLASSIC";
        var style = "OCEAN";
        var accentHex = "";
        var hoverColor = "LIGHT_BLUE";
        var selectionColor = "LIGHT_BLUE";
        var hoverHex = "";
        var selectionHex = "";
        var sidebarIconStyle = "COLORED";
        var hasCustomBg = false;
        var closeToTray = true;
        IReadOnlyList<string>? hiddenPages = null;
        IReadOnlyList<string>? navOrder = null;

        try
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AuroraMusicWindows", "session.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuroraMusic", "session.json"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AuroraMusic", "session.json"),
            };
            foreach (var path in candidates)
            {
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) break;

                // Existing session.json without an explicit appearance field uses historical Session default ("LIGHT").
                appearance = NormalizeAppearance(ReadString(root, "appearance"), fallback: "LIGHT");
                family = NormalizeFamily(ReadString(root, "themeFamily"));
                style = NormalizeStyle(ReadString(root, "style"));
                accentHex = ReadString(root, "accentColorHex");
                hoverColor = NormalizeInteractionColor(ReadString(root, "hoverColor"), fallback: "LIGHT_BLUE");
                selectionColor = NormalizeInteractionColor(ReadString(root, "selectionColor"), fallback: "BLUE");
                hoverHex = ReadString(root, "hoverColorHex");
                selectionHex = ReadString(root, "selectionColorHex");
                sidebarIconStyle = NormalizeSidebarIconStyle(ReadString(root, "sidebarIconStyle"));
                hasCustomBg = !string.IsNullOrWhiteSpace(ReadString(root, "backgroundFile"))
                    || !string.IsNullOrWhiteSpace(ReadString(root, "backgroundUrl"))
                    || !string.IsNullOrWhiteSpace(ReadString(root, "backgroundVideoFile"))
                    || !string.IsNullOrWhiteSpace(ReadString(root, "backgroundVideoUrl"));
                hiddenPages = ReadStringList(root, "hiddenPages");
                navOrder = ReadStringList(root, "navOrder");
                if (root.TryGetProperty("closeToTray", out var ctt) &&
                    (ctt.ValueKind == JsonValueKind.True || ctt.ValueKind == JsonValueKind.False))
                {
                    closeToTray = ctt.ValueKind == JsonValueKind.True;
                }
                break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("StartupThemeService", "Failed reading session.json for first-frame theme", ex);
        }

        var palette = ResolvePalette(appearance, family, style, accentHex, systemDark);
        var hasWallpaperOrGlass = hasCustomBg || palette.Glass;
        var recessed = RecessedShellPalette.Derive(palette, appearance, hasWallpaperOrGlass, null);
        Current = new StartupThemeSnapshot(
            Appearance: appearance,
            ThemeFamily: family,
            Style: style,
            AccentColorHex: accentHex,
            HoverColor: hoverColor,
            SelectionColor: selectionColor,
            HoverColorHex: hoverHex,
            SelectionColorHex: selectionHex,
            SidebarIconStyle: sidebarIconStyle,
            HasCustomBackground: hasCustomBg,
            HiddenPages: hiddenPages,
            NavOrder: navOrder,
            IsDark: palette.Dark,
            Palette: palette,
            Recessed: recessed,
            CloseToTray: closeToTray);
        return Current;
    }

    /// <summary>
    /// Pre-mutates global ResourceDictionary brushes right after App.InitializeComponent()
    /// and before MainWindow is instantiated so XAML static resources resolve to the saved theme on Frame 1.
    /// </summary>
    public static void ApplyToApplicationResources(ResourceDictionary resources, StartupThemeSnapshot snapshot)
    {
        var palette = snapshot.Palette;
        var recessed = snapshot.Recessed;

        void SetBrush(string key, Color color)
        {
            if (resources.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
            {
                brush.Color = color;
            }
            else
            {
                resources[key] = new SolidColorBrush(color);
            }
        }

        SetBrush("TextBrush", palette.Text);
        SetBrush("HeadingBrush", palette.Dark ? Color.FromArgb(255, 248, 251, 255) : Color.FromArgb(255, 16, 37, 72));
        SetBrush("ActiveHeadingBrush", palette.Dark ? Color.FromArgb(255, 226, 241, 255) : Color.FromArgb(255, 35, 60, 152));
        if (resources.TryGetValue("DisplayHeadingBrush", out var displayObj) && displayObj is LinearGradientBrush display && display.GradientStops.Count >= 2)
        {
            display.GradientStops[0].Color = palette.Dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 23, 54, 116);
            display.GradientStops[1].Color = palette.Dark ? Color.FromArgb(255, 191, 220, 255) : Color.FromArgb(255, 81, 51, 165);
        }
        SetBrush("MutedBrush", palette.Muted);
        SetBrush("FaintBrush", palette.Faint);
        SetBrush("AccentBrush", palette.Accent);
        SetBrush("OnAccentBrush", palette.OnAccent);
        SetBrush("HairlineBrush", palette.Hairline);
        SetBrush("SongRowDividerBrush", palette.Dark
            ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x11, 0x00, 0x00, 0x00));
        var scrollThumbRest = palette.Dark
            ? Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF) // rgba(255,255,255,0.12)
            : Color.FromArgb(0x1A, 0x00, 0x00, 0x00); // rgba(0,0,0,0.10)
        var scrollThumbHover = palette.Dark
            ? Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF) // rgba(255,255,255,0.28)
            : Color.FromArgb(0x38, 0x00, 0x00, 0x00); // rgba(0,0,0,0.22)
        var scrollThumbPressed = palette.Dark
            ? Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF) // rgba(255,255,255,0.45)
            : Color.FromArgb(0x61, 0x00, 0x00, 0x00); // rgba(0,0,0,0.38)
        SetBrush("AuroraScrollThumbBrush", scrollThumbRest);
        SetBrush("AuroraScrollThumbHoverBrush", scrollThumbHover);
        SetBrush("AuroraScrollThumbPressedBrush", scrollThumbPressed);
        SetBrush("ScrollBarThumbFill", scrollThumbRest);
        SetBrush("ScrollBarThumbFillPointerOver", scrollThumbHover);
        SetBrush("ScrollBarThumbFillPressed", scrollThumbPressed);
        SetBrush("ScrollBarPanningThumbBackground", scrollThumbRest);
        SetBrush("TableSurfaceBrush", Colors.Transparent);
        SetBrush("ContentCanvasBrush", recessed.ContentColor);
        SetBrush("ContentCanvasBorderBrush", Colors.Transparent);
        SetBrush("ShellDividerBrush", Colors.Transparent);
        SetBrush("WindowBackgroundBrush", palette.Window);
        SetBrush("SidebarBackgroundBrush", palette.Sidebar);
        SetBrush("CardBackgroundBrush", Color.FromArgb(palette.Glass ? (byte)0xC6 : (byte)0xE8, palette.Card.R, palette.Card.G, palette.Card.B));
        SetBrush("FieldBrush", Color.FromArgb(palette.Glass ? (byte)0xB8 : (byte)0xFF, palette.Field.R, palette.Field.G, palette.Field.B));
        SetBrush("HoverBrush", palette.Hover);
        SetBrush("SelectedBrush", palette.Selected);
        SetBrush("PlayingRowBackgroundBrush", Color.FromArgb(palette.Dark ? (byte)0x1E : (byte)0x16, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("PlayingRowPulseBrush", Color.FromArgb(palette.Dark ? (byte)0x46 : (byte)0x36, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("PlayingArtistBrush", Color.FromArgb(0xCC, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("LocateFabBackgroundBrush", palette.Dark
            ? Color.FromArgb(0x78, palette.Card.R, palette.Card.G, palette.Card.B)
            : Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
        SetBrush("LocateFabHoverBackgroundBrush", palette.Dark
            ? Color.FromArgb(0xD8, palette.Card.R, palette.Card.G, palette.Card.B)
            : Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));
        SetBrush("LocateFabBorderBrush", palette.Dark
            ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x24, 0x10, 0x25, 0x48));
        SetBrush("NavTextBrush", palette.Dark ? Color.FromArgb(255, 240, 245, 252) : Color.FromArgb(255, 24, 42, 64));
        SetBrush("NavCategoryBrush", palette.Dark ? Color.FromArgb(0x94, 0xE8, 0xF0, 0xFA) : Color.FromArgb(0x99, 0x26, 0x3A, 0x52));
        SetBrush("SubtitleBrush", palette.Dark ? Color.FromArgb(255, 222, 237, 255) : Color.FromArgb(255, 37, 62, 104));
        SetBrush("NavDisabledBrush", palette.Faint);
        SetBrush("NavHoverBrush", palette.Hover);
        SetBrush("NavSelectedBrush", palette.Selected);
        SetBrush("PlayerBackgroundBrush", palette.Player);
        SetBrush("ButtonForeground", palette.Text);
        SetBrush("TextControlBackground", palette.Field);
        SetBrush("TextControlBackgroundPointerOver", palette.Card);
        SetBrush("TextControlBackgroundFocused", palette.Window);
        SetBrush("TextControlBorderBrush", palette.Hairline);
        SetBrush("TextControlForeground", palette.Text);
    }

    private static ThemePalette ResolvePalette(string appearance, string family, string style, string accentHex, bool systemDark)
    {
        var palette = ThemePalettes.Resolve(appearance, family, systemDark);
        var accent = ParseHexColor(accentHex) ?? style switch
        {
            "SAKURA" => Color.FromArgb(255, 0xF2, 0x8F, 0xB8),
            "VIOLET" => Color.FromArgb(255, 0xA9, 0x8C, 0xFF),
            "MINT" => Color.FromArgb(255, 0x5F, 0xD6, 0xB0),
            "OCEAN" => Color.FromArgb(255, 0x7E, 0xA9, 0xFF),
            _ => palette.Accent,
        };
        if (accent != palette.Accent)
        {
            palette = palette with
            {
                Accent = accent,
                OnAccent = Color.FromArgb(255, 0x0A, 0x12, 0x1C),
                Hover = Color.FromArgb(0x33, accent.R, accent.G, accent.B),
                Selected = Color.FromArgb(0x55, accent.R, accent.G, accent.B),
                OrbA = accent,
                OrbB = Color.FromArgb(255, (byte)(accent.R / 2 + 0x50), (byte)(accent.G / 2 + 0x40), 0xFF),
            };
        }
        return palette;
    }

    private static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? ""
            : "";

    private static IReadOnlyList<string>? ReadStringList(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array) return null;
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                list.Add(item.GetString()!);
            }
        }
        return list;
    }

    private static string NormalizeAppearance(string raw, string fallback) => raw.Trim().ToUpperInvariant() switch
    {
        "DARK" or "深色" => "DARK",
        "LIGHT" or "浅色" => "LIGHT",
        "LIGHT_BLUE" or "浅蓝色" => "LIGHT_BLUE",
        "LIGHT_PINK" or "浅粉色" => "LIGHT_PINK",
        "SYSTEM" or "跟随系统" => "SYSTEM",
        _ => fallback,
    };

    private static string NormalizeFamily(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "glass" or "毛玻璃卡片" => "GLASS",
        _ => "CLASSIC",
    };

    private static string NormalizeStyle(string raw) => raw.Trim() switch
    {
        "樱花粉" or "SAKURA" or "sakura" => "SAKURA",
        "深海蓝" or "OCEAN" or "ocean" => "OCEAN",
        "紫罗兰" or "VIOLET" or "violet" => "VIOLET",
        "薄荷绿" or "MINT" or "mint" => "MINT",
        _ => "OCEAN",
    };

    private static string NormalizeInteractionColor(string raw, string fallback) => raw.Trim().ToLowerInvariant() switch
    {
        "pink" or "粉色" => "PINK",
        "light_blue" or "浅蓝色" => "LIGHT_BLUE",
        "blue" or "蓝色" => "BLUE",
        "purple" or "紫色" => "PURPLE",
        "white" or "白色" => "WHITE",
        _ => fallback,
    };

    private static string NormalizeSidebarIconStyle(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "MONOCHROME" => "MONOCHROME",
        "THEME" => "THEME",
        _ => "COLORED",
    };

    private static Color? ParseHexColor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().TrimStart('#');
        if (s.Length != 6) return null;
        if (byte.TryParse(s.Substring(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(s.Substring(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(s.Substring(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Color.FromArgb(255, r, g, b);
        }
        return null;
    }
}
