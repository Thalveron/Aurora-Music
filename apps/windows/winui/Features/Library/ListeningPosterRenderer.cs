using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using AuroraWinUI.Core;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Renders a 1080x1920 (9:16) high-resolution PNG listening report poster completely locally
/// using System.Drawing (zero network upload, zero external assets beyond the bundled app icon).
/// </summary>
public static class ListeningPosterRenderer
{
    public const int PosterWidth = 1080;
    public const int PosterHeight = 1920;

    public sealed class PosterInput
    {
        public string ReportTitle { get; init; } = "我的听歌报告";
        public string PeriodLabel { get; init; } = "全部";
        public int TotalPlays { get; init; }
        public string TotalPlaysLabel { get; init; } = "总播放次数";
        public string DurationValue { get; init; } = "0 分钟";
        public string DurationLabel { get; init; } = "累计听歌时长";
        public int UniqueTracks { get; init; }
        public string UniqueTracksLabel { get; init; } = "常听曲目";
        public int UniqueArtists { get; init; }
        public string UniqueArtistsLabel { get; init; } = "常听歌手";
        public string TopSongsHeading { get; init; } = "常听歌曲 TOP 3";
        public string TopArtistsHeading { get; init; } = "常听歌手 TOP 3";
        public string PlaysUnitFormat { get; init; } = "{0} 次";
        public IReadOnlyList<PosterSongItem> TopSongs { get; init; } = Array.Empty<PosterSongItem>();
        public IReadOnlyList<PosterArtistItem> TopArtists { get; init; } = Array.Empty<PosterArtistItem>();
        public string? LogoPath { get; init; }
        public string DateLabel { get; init; } = DateTime.Now.ToString("yyyy-MM-dd");
    }

    public sealed class PosterSongItem
    {
        public string Title { get; init; } = "";
        public string Artist { get; init; } = "";
        public int Plays { get; init; }
        public string? CoverPath { get; init; }
    }

    public sealed class PosterArtistItem
    {
        public string Name { get; init; } = "";
        public int Plays { get; init; }
    }

    public static byte[] RenderPng(PosterInput input)
    {
        using var bmp = new Bitmap(PosterWidth, PosterHeight, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // Extract accent color from Top 1 cover if available, blended into deep ocean aurora.
        var dominant = ExtractDominantColor(input.TopSongs.Count > 0 ? input.TopSongs[0].CoverPath : null)
                       ?? Color.FromArgb(42, 120, 224);

        DrawAuroraBackground(g, dominant);

        const int margin = 76;
        const int contentWidth = PosterWidth - margin * 2;
        var y = 88;

        // 1. Header: circular Aurora logo + "我的听歌报告" + period pill
        y = DrawHeader(g, input, margin, y, contentWidth, dominant);

        // 2. Core KPI card
        y = DrawKpiCard(g, input, margin, y + 36, contentWidth);

        // 3. Top 3 Songs card
        y = DrawTopSongsCard(g, input, margin, y + 34, contentWidth);

        // 4. Top 3 Artists card
        DrawTopArtistsCard(g, input, margin, y + 34, contentWidth, dominant);

        // 5. Footer watermark + date
        DrawFooter(g, input, margin);

        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static void DrawAuroraBackground(Graphics g, Color dominant)
    {
        var topColor = Blend(Color.FromArgb(9, 17, 36), dominant, 0.28f);
        var midColor = Blend(Color.FromArgb(13, 27, 56), dominant, 0.20f);
        var bottomColor = Color.FromArgb(6, 12, 26);

        using (var bgBrush = new LinearGradientBrush(
            new Rectangle(0, 0, PosterWidth, PosterHeight),
            topColor, bottomColor, 115f))
        {
            var cb = new ColorBlend(3)
            {
                Colors = new[] { topColor, midColor, bottomColor },
                Positions = new[] { 0f, 0.45f, 1f },
            };
            bgBrush.InterpolationColors = cb;
            g.FillRectangle(bgBrush, 0, 0, PosterWidth, PosterHeight);
        }

        // Soft radial aurora glows
        DrawRadialGlow(g, new Rectangle(-180, -140, 920, 920), Color.FromArgb(95, dominant.R, dominant.G, dominant.B));
        DrawRadialGlow(g, new Rectangle(380, 420, 880, 880), Color.FromArgb(62, 56, 168, 255));
        DrawRadialGlow(g, new Rectangle(-160, 1180, 860, 860), Color.FromArgb(52, 82, 116, 245));
    }

    private static void DrawRadialGlow(Graphics g, Rectangle bounds, Color centerColor)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(bounds);
        using var pgb = new PathGradientBrush(path)
        {
            CenterColor = centerColor,
            SurroundColors = new[] { Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B) },
        };
        g.FillEllipse(pgb, bounds);
    }

    private static int DrawHeader(Graphics g, PosterInput input, int x, int y, int width, Color dominant)
    {
        const int logoSize = 84;
        var logoRect = new Rectangle(x, y, logoSize, logoSize);
        DrawCircularImage(g, input.LogoPath, logoRect, dominant, "A");

        var textX = x + logoSize + 24;
        using var brandFont = MakeFont(22, FontStyle.Regular);
        using var titleFont = MakeFont(44, FontStyle.Bold);
        using var mutedBrush = new SolidBrush(Color.FromArgb(185, 224, 236, 255));
        using var titleBrush = new SolidBrush(Color.FromArgb(250, 248, 251, 255));

        g.DrawString("AURORA MUSIC", brandFont, mutedBrush, textX, y + 4);
        g.DrawString(input.ReportTitle, titleFont, titleBrush, textX, y + 34);

        // Period pill on top right
        using var pillFont = MakeFont(22, FontStyle.Bold);
        var pillTextSize = g.MeasureString(input.PeriodLabel, pillFont);
        var pillW = (int)Math.Ceiling(pillTextSize.Width) + 42;
        const int pillH = 48;
        var pillRect = new Rectangle(x + width - pillW, y + 18, pillW, pillH);
        using var pillPath = RoundedRect(pillRect, 24);
        using var pillBg = new SolidBrush(Color.FromArgb(48, 255, 255, 255));
        using var pillBorder = new Pen(Color.FromArgb(85, 255, 255, 255), 1.5f);
        g.FillPath(pillBg, pillPath);
        g.DrawPath(pillBorder, pillPath);
        var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(input.PeriodLabel, pillFont, titleBrush, pillRect, sfCenter);

        return y + logoSize + 12;
    }

    private static int DrawKpiCard(Graphics g, PosterInput input, int x, int y, int width)
    {
        const int cardH = 340;
        var cardRect = new Rectangle(x, y, width, cardH);
        DrawGlassCard(g, cardRect, 28);

        using var labelFont = MakeFont(22, FontStyle.Regular);
        using var bigNumFont = MakeFont(64, FontStyle.Bold);
        using var subNumFont = MakeFont(34, FontStyle.Bold);
        using var mutedBrush = new SolidBrush(Color.FromArgb(175, 212, 226, 248));
        using var whiteBrush = new SolidBrush(Color.FromArgb(252, 250, 252, 255));
        using var accentBrush = new SolidBrush(Color.FromArgb(255, 118, 200, 255));

        var padX = x + 44;
        var col2X = x + width / 2 + 12;

        // Row 1: Total Plays + Total Duration
        g.DrawString(input.TotalPlaysLabel, labelFont, mutedBrush, padX, y + 36);
        g.DrawString(input.TotalPlays.ToString("N0"), bigNumFont, whiteBrush, padX, y + 74);

        g.DrawString(input.DurationLabel, labelFont, mutedBrush, col2X, y + 36);
        g.DrawString(input.DurationValue, bigNumFont, accentBrush, new RectangleF(col2X, y + 74, width / 2f - 48, 90),
            new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });

        // Hairline divider
        using var divPen = new Pen(Color.FromArgb(36, 255, 255, 255), 1.5f);
        g.DrawLine(divPen, padX, y + 196, x + width - 44, y + 196);

        // Row 2: Unique Tracks + Unique Artists
        g.DrawString(input.UniqueTracksLabel, labelFont, mutedBrush, padX, y + 220);
        g.DrawString(input.UniqueTracks.ToString("N0"), subNumFont, whiteBrush, padX, y + 256);

        g.DrawString(input.UniqueArtistsLabel, labelFont, mutedBrush, col2X, y + 220);
        g.DrawString(input.UniqueArtists.ToString("N0"), subNumFont, whiteBrush, col2X, y + 256);

        return y + cardH;
    }

    private static int DrawTopSongsCard(Graphics g, PosterInput input, int x, int y, int width)
    {
        var songs = input.TopSongs;
        var count = Math.Min(3, songs.Count);
        const int headerH = 82;
        const int rowH = 148;
        var cardH = headerH + Math.Max(1, count) * rowH + 24;
        var cardRect = new Rectangle(x, y, width, cardH);
        DrawGlassCard(g, cardRect, 28);

        using var sectionFont = MakeFont(26, FontStyle.Bold);
        using var rankFont = MakeFont(34, FontStyle.Bold);
        using var songTitleFont = MakeFont(28, FontStyle.Bold);
        using var songSubFont = MakeFont(21, FontStyle.Regular);
        using var countFont = MakeFont(26, FontStyle.Bold);
        using var whiteBrush = new SolidBrush(Color.FromArgb(250, 248, 251, 255));
        using var mutedBrush = new SolidBrush(Color.FromArgb(172, 210, 224, 246));

        g.DrawString(input.TopSongsHeading, sectionFont, whiteBrush, x + 44, y + 32);

        var rowY = y + headerH;
        var sfEllipsis = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };

        for (var i = 0; i < count; i++)
        {
            var song = songs[i];
            var rankColor = RankMedalColor(i + 1);
            using var rankBrush = new SolidBrush(rankColor);
            g.DrawString((i + 1).ToString(), rankFont, rankBrush, new RectangleF(x + 36, rowY + 38, 52, 54),
                new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });

            var coverRect = new Rectangle(x + 100, rowY + 14, 112, 112);
            DrawRoundedImage(g, song.CoverPath, coverRect, 18, Color.FromArgb(52, 112, 200));

            var textX = x + 236;
            var textW = width - 236 - 170;
            g.DrawString(song.Title, songTitleFont, whiteBrush, new RectangleF(textX, rowY + 30, textW, 42), sfEllipsis);
            g.DrawString(string.IsNullOrWhiteSpace(song.Artist) ? "—" : song.Artist, songSubFont, mutedBrush,
                new RectangleF(textX, rowY + 78, textW, 34), sfEllipsis);

            var playsText = string.Format(input.PlaysUnitFormat, song.Plays);
            g.DrawString(playsText, countFont, mutedBrush, new RectangleF(x + width - 190, rowY + 36, 146, 56), sfRight);

            rowY += rowH;
        }

        return y + cardH;
    }

    private static int DrawTopArtistsCard(Graphics g, PosterInput input, int x, int y, int width, Color dominant)
    {
        var artists = input.TopArtists;
        var count = Math.Min(3, artists.Count);
        const int headerH = 82;
        const int rowH = 112;
        var cardH = headerH + Math.Max(1, count) * rowH + 24;
        var cardRect = new Rectangle(x, y, width, cardH);
        DrawGlassCard(g, cardRect, 28);

        using var sectionFont = MakeFont(26, FontStyle.Bold);
        using var rankFont = MakeFont(28, FontStyle.Bold);
        using var nameFont = MakeFont(26, FontStyle.Bold);
        using var countFont = MakeFont(22, FontStyle.Regular);
        using var whiteBrush = new SolidBrush(Color.FromArgb(250, 248, 251, 255));
        using var mutedBrush = new SolidBrush(Color.FromArgb(172, 210, 224, 246));

        g.DrawString(input.TopArtistsHeading, sectionFont, whiteBrush, x + 44, y + 32);

        var maxPlays = count > 0 ? Math.Max(1, artists[0].Plays) : 1;
        var rowY = y + headerH;
        var sfEllipsis = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        var sfRight = new StringFormat { Alignment = StringAlignment.Far };

        for (var i = 0; i < count; i++)
        {
            var artist = artists[i];
            using var rankBrush = new SolidBrush(RankMedalColor(i + 1));
            g.DrawString((i + 1).ToString(), rankFont, rankBrush, new RectangleF(x + 36, rowY + 8, 48, 40),
                new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });

            var nameX = x + 98;
            var barW = width - 98 - 44;
            g.DrawString(artist.Name, nameFont, whiteBrush, new RectangleF(nameX, rowY + 8, barW - 150, 38), sfEllipsis);
            g.DrawString(string.Format(input.PlaysUnitFormat, artist.Plays), countFont, mutedBrush,
                new RectangleF(nameX + barW - 160, rowY + 12, 160, 34), sfRight);

            // Track background + aurora gradient fill (10px rounded bar at 1080p)
            var trackRect = new Rectangle(nameX, rowY + 62, barW, 10);
            using (var trackPath = RoundedRect(trackRect, 5))
            using (var trackBrush = new SolidBrush(Color.FromArgb(32, 255, 255, 255)))
            {
                g.FillPath(trackBrush, trackPath);
            }
            var ratio = Math.Clamp((double)artist.Plays / maxPlays, 0.08, 1.0);
            var fillW = Math.Max(16, (int)Math.Round(barW * ratio));
            var fillRect = new Rectangle(nameX, rowY + 62, fillW, 10);
            using (var fillPath = RoundedRect(fillRect, 5))
            using (var fillBrush = new LinearGradientBrush(fillRect,
                Blend(Color.FromArgb(46, 134, 240), dominant, 0.25f),
                Color.FromArgb(106, 214, 255), 0f))
            {
                g.FillPath(fillBrush, fillPath);
            }

            rowY += rowH;
        }

        return y + cardH;
    }

    private static void DrawFooter(Graphics g, PosterInput input, int margin)
    {
        using var font = MakeFont(21, FontStyle.Regular);
        using var brush = new SolidBrush(Color.FromArgb(135, 200, 216, 240));
        var y = PosterHeight - 86;
        g.DrawString("Aurora Music", font, brush, margin + 8, y);
        var sfRight = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(input.DateLabel, font, brush, new RectangleF(PosterWidth - margin - 260, y, 252, 34), sfRight);
    }

    private static void DrawGlassCard(Graphics g, Rectangle rect, int radius)
    {
        using var path = RoundedRect(rect, radius);
        using var bg = new SolidBrush(Color.FromArgb(30, 220, 236, 255));
        using var border = new Pen(Color.FromArgb(46, 255, 255, 255), 1.5f);
        g.FillPath(bg, path);
        g.DrawPath(border, path);
    }

    private static void DrawRoundedImage(Graphics g, string? path, Rectangle rect, int radius, Color fallback)
    {
        using var clip = RoundedRect(rect, radius);
        var state = g.Save();
        g.SetClip(clip);
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                using var img = Image.FromFile(path);
                DrawCenterCropped(g, img, rect);
                return;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Diag("ListeningPoster.Cover", $"Failed to draw cover image: {ex.Message}");
        }
        finally
        {
            g.Restore(state);
        }

        using var fbBrush = new SolidBrush(Color.FromArgb(90, fallback.R, fallback.G, fallback.B));
        g.FillPath(fbBrush, clip);
        using var noteFont = MakeFont(34, FontStyle.Bold);
        using var noteBrush = new SolidBrush(Color.FromArgb(180, 255, 255, 255));
        g.DrawString("♪", noteFont, noteBrush, rect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
    }

    private static void DrawCircularImage(Graphics g, string? path, Rectangle rect, Color fallback, string monogram)
    {
        using var clip = new GraphicsPath();
        clip.AddEllipse(rect);
        var state = g.Save();
        g.SetClip(clip);
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                using var img = Image.FromFile(path);
                DrawCenterCropped(g, img, rect);
                g.Restore(state);
                using var ring = new Pen(Color.FromArgb(90, 255, 255, 255), 2f);
                g.DrawEllipse(ring, rect);
                return;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Diag("ListeningPoster.Logo", $"Failed to draw logo image: {ex.Message}");
        }
        g.Restore(state);

        using var fb = new SolidBrush(fallback);
        g.FillEllipse(fb, rect);
        using var monoFont = MakeFont(34, FontStyle.Bold);
        using var white = new SolidBrush(Color.White);
        g.DrawString(monogram, monoFont, white, rect, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
    }

    private static void DrawCenterCropped(Graphics g, Image img, Rectangle dest)
    {
        var scale = Math.Max((double)dest.Width / img.Width, (double)dest.Height / img.Height);
        var srcW = (float)(dest.Width / scale);
        var srcH = (float)(dest.Height / scale);
        var srcX = (img.Width - srcW) / 2f;
        var srcY = (img.Height - srcH) / 2f;
        g.DrawImage(img, dest, new RectangleF(srcX, srcY, srcW, srcH), GraphicsUnit.Pixel);
    }

    private static Color? ExtractDominantColor(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return null;
        try
        {
            using var img = Image.FromFile(imagePath);
            using var small = new Bitmap(24, 24);
            using (var sg = Graphics.FromImage(small))
            {
                sg.InterpolationMode = InterpolationMode.Bilinear;
                sg.DrawImage(img, 0, 0, 24, 24);
            }
            long rSum = 0, gSum = 0, bSum = 0, weight = 0;
            for (var y = 0; y < 24; y++)
            {
                for (var x = 0; x < 24; x++)
                {
                    var px = small.GetPixel(x, y);
                    var max = Math.Max(px.R, Math.Max(px.G, px.B));
                    var min = Math.Min(px.R, Math.Min(px.G, px.B));
                    var sat = max > 0 ? (max - min) * 255 / max : 0;
                    var w = 1 + sat / 32;
                    rSum += px.R * w;
                    gSum += px.G * w;
                    bSum += px.B * w;
                    weight += w;
                }
            }
            if (weight <= 0) return null;
            return Color.FromArgb(
                (int)Math.Clamp(rSum / weight, 24, 220),
                (int)Math.Clamp(gSum / weight, 24, 220),
                (int)Math.Clamp(bSum / weight, 36, 235));
        }
        catch
        {
            return null;
        }
    }

    private static Color RankMedalColor(int rank) => rank switch
    {
        1 => Color.FromArgb(255, 245, 196, 81),  // Gold
        2 => Color.FromArgb(255, 188, 200, 218), // Silver
        3 => Color.FromArgb(255, 212, 140, 88),  // Bronze
        _ => Color.FromArgb(180, 200, 214, 236),
    };

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb(
        255,
        (int)Math.Clamp(a.R + (b.R - a.R) * t, 0, 255),
        (int)Math.Clamp(a.G + (b.G - a.G) * t, 0, 255),
        (int)Math.Clamp(a.B + (b.B - a.B) * t, 0, 255));

    private static Font MakeFont(float sizePx, FontStyle style)
    {
        try { return new Font("Microsoft YaHei UI", sizePx, style, GraphicsUnit.Pixel); }
        catch { return new Font("Segoe UI", sizePx, style, GraphicsUnit.Pixel); }
    }

    private static GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(2, radius * 2);
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
