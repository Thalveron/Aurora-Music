using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using UiColor = Windows.UI.Color;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>
/// Unified dynamic color palette exclusively for the "Luminous Lyrics" (流光歌词) style.
/// Uses K-Means++ clustering on the active album cover to derive a harmonious, contrast-verified
/// color system covering background gradient, normal lyrics, sung/sweeping/unsung lyrics, and chrome.
/// </summary>
public sealed record LuminousPalette(
    bool IsLightSurface,
    UiColor BgTop,
    UiColor BgMid,
    UiColor BgBottom,
    UiColor OrbPrimary,
    UiColor OrbSecondary,
    UiColor AccentColor,
    UiColor SungColor,
    UiColor SweepEdgeColor,
    UiColor UnsungActiveColor,
    UiColor NormalLyricColor,
    UiColor ChromePrimary,
    UiColor ChromeSecondary,
    UiColor ChromePillBg,
    UiColor DesktopSungColor = default,
    UiColor DesktopUnsungColor = default,
    UiColor DesktopGlowColor = default)
{
    public static LuminousPalette Default { get; } = new(
        IsLightSurface: false,
        BgTop: UiColor.FromArgb(255, 0x26, 0x3D, 0x5C),
        BgMid: UiColor.FromArgb(255, 0x2E, 0x3A, 0x58),
        BgBottom: UiColor.FromArgb(255, 0x1F, 0x32, 0x48),
        OrbPrimary: UiColor.FromArgb(0x66, 0x58, 0x90, 0xCE),
        OrbSecondary: UiColor.FromArgb(0x4E, 0x76, 0x62, 0xAD),
        AccentColor: UiColor.FromArgb(255, 0x82, 0xBE, 0xFF),
        SungColor: UiColor.FromArgb(255, 0xFF, 0xFF, 0xFF),
        SweepEdgeColor: UiColor.FromArgb(255, 0xFF, 0xFF, 0xFF),
        UnsungActiveColor: UiColor.FromArgb(132, 0xD4, 0xE4, 0xF7),
        NormalLyricColor: UiColor.FromArgb(255, 0xD4, 0xE2, 0xF4),
        ChromePrimary: UiColor.FromArgb(255, 0xFF, 0xFF, 0xFF),
        ChromeSecondary: UiColor.FromArgb(184, 0xE8, 0xF0, 0xFA),
        ChromePillBg: UiColor.FromArgb(0x18, 0xFF, 0xFF, 0xFF),
        DesktopSungColor: UiColor.FromArgb(255, 0xE8, 0xF4, 0xFF),
        DesktopUnsungColor: UiColor.FromArgb(200, 0xD4, 0xE4, 0xF7),
        DesktopGlowColor: UiColor.FromArgb(255, 0xFF, 0xFF, 0xFF));

    public static LuminousPalette Lerp(LuminousPalette a, LuminousPalette b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new LuminousPalette(
            IsLightSurface: t >= 0.5 ? b.IsLightSurface : a.IsLightSurface,
            BgTop: LerpColor(a.BgTop, b.BgTop, t),
            BgMid: LerpColor(a.BgMid, b.BgMid, t),
            BgBottom: LerpColor(a.BgBottom, b.BgBottom, t),
            OrbPrimary: LerpColor(a.OrbPrimary, b.OrbPrimary, t),
            OrbSecondary: LerpColor(a.OrbSecondary, b.OrbSecondary, t),
            AccentColor: LerpColor(a.AccentColor, b.AccentColor, t),
            SungColor: LerpColor(a.SungColor, b.SungColor, t),
            SweepEdgeColor: LerpColor(a.SweepEdgeColor, b.SweepEdgeColor, t),
            UnsungActiveColor: LerpColor(a.UnsungActiveColor, b.UnsungActiveColor, t),
            NormalLyricColor: LerpColor(a.NormalLyricColor, b.NormalLyricColor, t),
            ChromePrimary: LerpColor(a.ChromePrimary, b.ChromePrimary, t),
            ChromeSecondary: LerpColor(a.ChromeSecondary, b.ChromeSecondary, t),
            ChromePillBg: LerpColor(a.ChromePillBg, b.ChromePillBg, t),
            DesktopSungColor: LerpColor(a.DesktopSungColor, b.DesktopSungColor, t),
            DesktopUnsungColor: LerpColor(a.DesktopUnsungColor, b.DesktopUnsungColor, t),
            DesktopGlowColor: LerpColor(a.DesktopGlowColor, b.DesktopGlowColor, t));
    }

    private static UiColor LerpColor(UiColor a, UiColor b, double t) => UiColor.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t),
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}

public static class LuminousPaletteExtractor
{
    private const int SampleSize = 64;
    private const int HueBins = 24; // 15 deg per bucket
    private const int MaxCacheEntries = 96;

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LuminousPalette> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Order = new();

    public static async Task<LuminousPalette> ExtractAsync(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return LuminousPalette.Default;

        string cacheKey;
        try
        {
            var info = new FileInfo(imagePath);
            cacheKey = $"{imagePath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            return LuminousPalette.Default;
        }

        lock (CacheLock)
        {
            if (Cache.TryGetValue(cacheKey, out var cached)) return cached;
        }

        var extracted = await Task.Run(() => ExtractCore(imagePath)).ConfigureAwait(false);

        lock (CacheLock)
        {
            if (!Cache.ContainsKey(cacheKey))
            {
                Cache[cacheKey] = extracted;
                Order.Enqueue(cacheKey);
                while (Order.Count > MaxCacheEntries)
                {
                    Cache.Remove(Order.Dequeue());
                }
            }
        }
        return extracted;
    }

    private static LuminousPalette ExtractCore(string imagePath)
    {
        try
        {
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var original = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            using var sample = new Bitmap(SampleSize, SampleSize);
            using (var g = Graphics.FromImage(sample))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                // Crop 5% off all 4 edges before downsampling to 64x64 to discard cover borders/frames.
                var cropX = (int)Math.Round(original.Width * 0.05);
                var cropY = (int)Math.Round(original.Height * 0.05);
                var srcW = Math.Max(1, original.Width - cropX * 2);
                var srcH = Math.Max(1, original.Height - cropY * 2);
                g.DrawImage(
                    original,
                    new Rectangle(0, 0, SampleSize, SampleSize),
                    new Rectangle(cropX, cropY, srcW, srcH),
                    GraphicsUnit.Pixel);
            }

            var binWeight = new double[HueBins];
            var binSin = new double[HueBins];
            var binCos = new double[HueBins];
            var binSat = new double[HueBins];
            var binLig = new double[HueBins];

            int totalPixels = 0;
            int validChromaticPixels = 0;
            int brightPixels = 0;
            int darkPixels = 0;
            double sumL = 0.0;

            for (var y = 0; y < SampleSize; y++)
            {
                for (var x = 0; x < SampleSize; x++)
                {
                    var px = sample.GetPixel(x, y);
                    if (px.A < 128) continue;
                    totalPixels++;

                    RgbToHsvHsl(px.R, px.G, px.B, out var h, out _, out _, out var s, out var l);
                    sumL += l;

                    if (l >= 0.76) brightPixels++;
                    if (l <= 0.24) darkPixels++;

                    // Strict HSL discard rules:
                    // - Overly dark/black: L < 0.12
                    // - Overly bright/white/off-white: L > 0.88
                    // - Gray/low saturation: S < 0.18
                    if (l < 0.12 || l > 0.88 || s < 0.18) continue;

                    validChromaticPixels++;
                    // Vivid chroma weight S^1.5; downweight common skin-tone / muddy brown range (H 12-38 deg, S < 0.55) by 0.25
                    // so flowers, outfits, typography, and accent colors win over skin on portrait covers.
                    var w = Math.Pow(s, 1.5);
                    if (h >= 12.0 && h <= 38.0 && s < 0.55)
                    {
                        w *= 0.25;
                    }

                    var bin = (int)Math.Floor(h / 360.0 * HueBins) % HueBins;
                    if (bin < 0) bin += HueBins;

                    var rad = h * (Math.PI / 180.0);
                    binWeight[bin] += w;
                    binSin[bin] += Math.Sin(rad) * w;
                    binCos[bin] += Math.Cos(rad) * w;
                    binSat[bin] += s * w;
                    binLig[bin] += l * w;
                }
            }

            if (totalPixels == 0) return LuminousPalette.Default;

            var meanL = sumL / totalPixels;
            var brightRatio = (double)brightPixels / totalPixels;
            var darkRatio = (double)darkPixels / totalPixels;

            // Smooth 3-bin peak search across 15-degree hue buckets.
            var primaryBin = -1;
            var primarySmoothed = 0.0;
            for (var i = 0; i < HueBins; i++)
            {
                var prev = (i + HueBins - 1) % HueBins;
                var next = (i + 1) % HueBins;
                var smoothed = binWeight[i] + 0.30 * (binWeight[prev] + binWeight[next]);
                if (smoothed > primarySmoothed)
                {
                    primarySmoothed = smoothed;
                    primaryBin = i;
                }
            }

            // Fallback: if valid chromatic pixels < 3% of cropped pixels, use soft mist-blue fallback directly.
            var useFallback = validChromaticPixels < totalPixels * 0.03 || primaryBin < 0 || primarySmoothed < 1e-4;

            double h1 = 214.0, s1 = 0.42, l1 = 0.50;
            if (!useFallback)
            {
                var prev = (primaryBin + HueBins - 1) % HueBins;
                var next = (primaryBin + 1) % HueBins;
                var wSum = binWeight[primaryBin] + binWeight[prev] * 0.50 + binWeight[next] * 0.50;
                if (wSum > 1e-6)
                {
                    var sinSum = binSin[primaryBin] + binSin[prev] * 0.50 + binSin[next] * 0.50;
                    var cosSum = binCos[primaryBin] + binCos[prev] * 0.50 + binCos[next] * 0.50;
                    h1 = (Math.Atan2(sinSum, cosSum) * (180.0 / Math.PI) + 360.0) % 360.0;
                    s1 = Math.Clamp((binSat[primaryBin] + binSat[prev] * 0.50 + binSat[next] * 0.50) / wSum, 0.24, 0.92);
                    l1 = Math.Clamp((binLig[primaryBin] + binLig[prev] * 0.50 + binLig[next] * 0.50) / wSum, 0.14, 0.86);
                }
                else
                {
                    useFallback = true;
                }
            }

            // Find a harmonious secondary hue at least 2 bins (30 deg) away.
            var secondaryBin = -1;
            var secondarySmoothed = 0.0;
            if (!useFallback)
            {
                for (var i = 0; i < HueBins; i++)
                {
                    var dist = Math.Min(Math.Abs(i - primaryBin), HueBins - Math.Abs(i - primaryBin));
                    if (dist < 2) continue;
                    var prev = (i + HueBins - 1) % HueBins;
                    var next = (i + 1) % HueBins;
                    var smoothed = binWeight[i] + 0.30 * (binWeight[prev] + binWeight[next]);
                    if (smoothed > secondarySmoothed)
                    {
                        secondarySmoothed = smoothed;
                        secondaryBin = i;
                    }
                }
            }

            double h2, s2;
            if (!useFallback && secondaryBin >= 0 && secondarySmoothed >= primarySmoothed * 0.25 && binWeight[secondaryBin] > 1e-6)
            {
                h2 = (Math.Atan2(binSin[secondaryBin], binCos[secondaryBin]) * (180.0 / Math.PI) + 360.0) % 360.0;
                s2 = Math.Clamp(binSat[secondaryBin] / binWeight[secondaryBin], 0.24, 0.88);
            }
            else
            {
                h2 = (h1 + 20.0) % 360.0;
                s2 = Math.Clamp(s1 * 0.88, 0.24, 0.85);
            }

            if (useFallback)
            {
                // Soft Aurora mist-blue fallback (never raw gray or muddy skin brown).
                h1 = 214.0;
                h2 = 232.0;
                s1 = 0.42;
                s2 = 0.36;
            }

            // Decide light vs dark cover surface.
            var useLightSurface = (meanL >= 0.58 && darkRatio < 0.22) || (brightRatio >= 0.40 && meanL >= 0.52);

            if (useLightSurface)
            {
                // Light cover: visibly colored soft pastel backdrop (L in 0.84–0.90, S in 0.18–0.32 — never washed-out white/gray).
                var bgTop = HslToColor(255, h1, Math.Clamp(s1 * 0.42, 0.18, 0.26), 0.90);
                var bgMid = HslToColor(255, BlendHue(h1, h2, 0.32), Math.Clamp(s1 * 0.48, 0.22, 0.30), 0.87);
                var bgBot = HslToColor(255, h2, Math.Clamp(s2 * 0.52, 0.22, 0.32), 0.84);
                var orbA = HslToColor(0x44, h1, Math.Clamp(s1 * 0.64, 0.28, 0.56), 0.76);
                var orbB = HslToColor(0x36, h2, Math.Clamp(s2 * 0.56, 0.24, 0.48), 0.72);

                // Title & Active lit lyric: deepened same-hue high-contrast tone (L ≈ 0.20–0.32, WCAG >= 6.2:1).
                var sungSat = Math.Clamp(s1 * 0.88, 0.44, 0.72);
                var sungBase = HslToColor(255, h1, sungSat, 0.28);
                var sung = EnsureContrastDual(sungBase, bgMid, bgBot, minContrast: 6.2, darken: true);
                RgbToHsl(sung.R, sung.G, sung.B, out _, out var finalSungS, out var finalSungL);

                var sweepEdge = HslToColor(255, (h1 + 6.0) % 360.0, Math.Clamp(finalSungS * 1.08, 0.46, 0.74), Math.Clamp(finalSungL + 0.14, 0.40, 0.54));
                var accent = HslToColor(255, h1, Math.Clamp(s1 * 0.84, 0.44, 0.68), Math.Clamp(finalSungL + 0.04, 0.30, 0.42));

                // Unsung lyrics reuse same hue H with softer saturation; distance alpha creates depth.
                var unsungSat = Math.Clamp(s1 * 0.44, 0.22, 0.40);
                var unsungActive = HslToColor(182, h1, unsungSat, 0.46);
                var normalLyric = HslToColor(255, h1, unsungSat, 0.44);

                var chromePrimary = HslToColor(255, h1, Math.Clamp(s1 * 0.44, 0.22, 0.42), 0.22);
                var chromeSecondary = HslToColor(220, h1, Math.Clamp(s1 * 0.38, 0.18, 0.36), 0.36);
                var chromePillBg = HslToColor(0x18, h1, Math.Clamp(s1 * 0.44, 0.20, 0.40), 0.32);

                // Desktop lyrics: always reuse main hue H at high lightness + subtle dark shadow only (zero white border).
                var desktopSung = HslToColor(255, h1, Math.Clamp(s1 * 0.84, 0.50, 0.78), 0.80);
                var desktopGlow = HslToColor(255, (h1 + 5.0) % 360.0, Math.Clamp(s1 * 0.56, 0.26, 0.58), 0.94);
                var desktopUnsung = HslToColor(200, h1, Math.Clamp(s1 * 0.30, 0.14, 0.30), 0.86);

                return new LuminousPalette(
                    IsLightSurface: true,
                    BgTop: bgTop,
                    BgMid: bgMid,
                    BgBottom: bgBot,
                    OrbPrimary: orbA,
                    OrbSecondary: orbB,
                    AccentColor: accent,
                    SungColor: sung,
                    SweepEdgeColor: sweepEdge,
                    UnsungActiveColor: unsungActive,
                    NormalLyricColor: normalLyric,
                    ChromePrimary: chromePrimary,
                    ChromeSecondary: chromeSecondary,
                    ChromePillBg: chromePillBg,
                    DesktopSungColor: desktopSung,
                    DesktopUnsungColor: desktopUnsung,
                    DesktopGlowColor: desktopGlow);
            }
            else
            {
                // Dark cover: rich colored atmospheric gradient (L strictly in 0.14–0.28, S in 0.35–0.55).
                var topSat = Math.Clamp(s1 * 0.72, 0.35, 0.55);
                var topLight = Math.Clamp(0.24 + l1 * 0.06, 0.24, 0.28);
                var midSat = Math.Clamp(s2 * 0.66, 0.35, 0.50);
                var botSat = Math.Clamp(s2 * 0.58, 0.35, 0.46);

                var bgTop = HslToColor(255, h1, topSat, topLight);
                var bgMid = HslToColor(255, BlendHue(h1, h2, 0.38), midSat, 0.20);
                var bgBot = HslToColor(255, h2, botSat, 0.14);
                var orbA = HslToColor(0x62, h1, Math.Clamp(s1 * 0.78, 0.38, 0.66), 0.44);
                var orbB = HslToColor(0x4C, h2, Math.Clamp(s2 * 0.72, 0.34, 0.58), 0.36);

                var accent = HslToColor(255, h1, Math.Clamp(s1 * 0.96, 0.48, 0.82), 0.68);
                // Active sung lyric on dark/warm-brown/amber covers: ultra-bright pure/warm-tinted white
                // so the active line pops unmistakably from inactive lines.
                var sungBase = HslToColor(255, h1, Math.Clamp(s1 * 0.08, 0.0, 0.08), 0.99);
                var sung = EnsureContrastDual(sungBase, bgTop, bgMid, minContrast: 9.5, darken: false);
                var sweepEdge = UiColor.FromArgb(255, 0xFF, 0xFF, 0xFF);

                var unsungActive = HslToColor(132, h1, Math.Clamp(s1 * 0.26, 0.10, 0.26), 0.82);
                var normalLyric = HslToColor(255, h1, Math.Clamp(s1 * 0.24, 0.10, 0.24), 0.80);

                var chromePrimary = UiColor.FromArgb(255, 0xFF, 0xFF, 0xFF);
                var chromeSecondary = HslToColor(204, h1, Math.Clamp(s1 * 0.22, 0.10, 0.24), 0.88);
                var chromePillBg = UiColor.FromArgb(0x18, 0xFF, 0xFF, 0xFF);

                return new LuminousPalette(
                    IsLightSurface: false,
                    BgTop: bgTop,
                    BgMid: bgMid,
                    BgBottom: bgBot,
                    OrbPrimary: orbA,
                    OrbSecondary: orbB,
                    AccentColor: accent,
                    SungColor: sung,
                    SweepEdgeColor: sweepEdge,
                    UnsungActiveColor: unsungActive,
                    NormalLyricColor: normalLyric,
                    ChromePrimary: chromePrimary,
                    ChromeSecondary: chromeSecondary,
                    ChromePillBg: chromePillBg,
                    DesktopSungColor: sung,
                    DesktopUnsungColor: unsungActive,
                    DesktopGlowColor: sweepEdge);
            }
        }
        catch
        {
            return LuminousPalette.Default;
        }
    }

    private static UiColor EnsureContrastDual(UiColor fg, UiColor bg1, UiColor bg2, double minContrast, bool darken)
    {
        if (ContrastRatio(fg, bg1) >= minContrast && ContrastRatio(fg, bg2) >= minContrast) return fg;
        RgbToHsl(fg.R, fg.G, fg.B, out var h, out var s, out var l);
        for (var step = 0; step < 20; step++)
        {
            if (darken)
            {
                l = Math.Max(0.08, l - 0.035);
            }
            else
            {
                l = Math.Min(1.0, l + 0.035);
                if (l >= 0.94) s = Math.Max(0.0, s - 0.12);
            }
            var candidate = HslToColor(fg.A, h, s, l);
            if (ContrastRatio(candidate, bg1) >= minContrast && ContrastRatio(candidate, bg2) >= minContrast) return candidate;
        }
        return darken
            ? HslToColor(fg.A, h, Math.Min(s, 0.45), 0.10)
            : UiColor.FromArgb(fg.A, 0xFF, 0xFF, 0xFF);
    }

    private static void RgbToHsvHsl(byte rByte, byte gByte, byte bByte, out double h, out double sv, out double v, out double sl, out double l)
    {
        var r = rByte / 255.0;
        var g = gByte / 255.0;
        var b = bByte / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        v = max;
        l = (max + min) * 0.5;
        if (delta < 1e-5)
        {
            h = 0.0;
            sv = 0.0;
            sl = 0.0;
            return;
        }
        sv = max > 1e-5 ? delta / max : 0.0;
        sl = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
        if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
        else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
        else h = 60.0 * (((r - g) / delta) + 4.0);
        if (h < 0.0) h += 360.0;
    }

    private static double ContrastRatio(UiColor a, UiColor b)
    {
        var l1 = RelativeLuminance(a);
        var l2 = RelativeLuminance(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double RelativeLuminance(UiColor c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static double BlendHue(double h1, double h2, double t)
    {
        var diff = ((h2 - h1 + 540.0) % 360.0) - 180.0;
        return (h1 + diff * t + 360.0) % 360.0;
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        var r = rByte / 255.0;
        var g = gByte / 255.0;
        var b = bByte / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        l = (max + min) * 0.5;
        if (delta < 1e-5)
        {
            h = 0.0;
            s = 0.0;
            return;
        }
        s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
        if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
        else if (max == g) h = 60.0 * (((b - r) / delta) + 2.0);
        else h = 60.0 * (((r - g) / delta) + 4.0);
        if (h < 0.0) h += 360.0;
    }

    private static UiColor HslToColor(byte alpha, double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);
        var c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        var x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        var m = l - c * 0.5;
        double r, g, b;
        if (h < 60.0) { r = c; g = x; b = 0; }
        else if (h < 120.0) { r = x; g = c; b = 0; }
        else if (h < 180.0) { r = 0; g = c; b = x; }
        else if (h < 240.0) { r = 0; g = x; b = c; }
        else if (h < 300.0) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }
        return UiColor.FromArgb(
            alpha,
            (byte)Math.Clamp(Math.Round((r + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255.0), 0, 255));
    }
}
