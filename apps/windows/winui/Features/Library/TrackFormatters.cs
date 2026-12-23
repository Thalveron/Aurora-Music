using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Shared track formatting, placeholder metadata filtering, quality badge mapping,
/// source badge formatting, and visual-tree lookup helpers consolidated across WinUI views.
/// </summary>
public static class TrackFormatters
{
    private static readonly HashSet<string> LosslessFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "FLAC", "ALAC", "WAV", "AIFF", "AIF", "APE", "WV", "WAVPACK", "PCM", "DSD", "DSF", "DFF", "TAK", "TTA",
    };

    public enum QualityVisualStyle
    {
        Neutral,
        Lossless,
        Premium,
    }

    public readonly record struct QualityBadgeInfo(
        string Text,
        string Tooltip,
        bool IsHiRes,
        QualityVisualStyle Style = QualityVisualStyle.Neutral,
        string TierId = "");

    private static readonly HashSet<string> DsdFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "DSD", "DSF", "DFF",
    };

    private static readonly HashSet<string> SpatialFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "EAC3", "EC3", "TRUEHD", "MLP",
    };

    public static bool IsLosslessFormat(string? rawFormat)
    {
        var fmt = (rawFormat ?? "").Trim().ToUpperInvariant();
        return fmt.Length > 0 && LosslessFormats.Contains(fmt);
    }

    public static bool IsHiResAudio(string? rawFormat, int samplingRate, int bitDepth) =>
        IsLosslessFormat(rawFormat) && (bitDepth >= 24 || samplingRate > 48000);

    public static string ResolveTierKey(
        string? explicitTier,
        string? rawFormat,
        int samplingRate,
        int bitDepth,
        int channelCount,
        int bitRate,
        string? filePath = null,
        string? title = null)
    {
        var tier = (explicitTier ?? "").Trim().ToLowerInvariant();
        if (tier is "dsd" or "master" or "spatial" or "hires" or "lossless" or "hq" or "standard")
        {
            return tier;
        }
        if (tier == "lossy")
        {
            return bitRate >= 256 ? "hq" : "standard";
        }

        var fmt = (rawFormat ?? "").Trim().ToUpperInvariant();
        var pathLower = (filePath ?? "").Trim().Replace('\\', '/').ToLowerInvariant();
        var titleLower = (title ?? "").Trim().ToLowerInvariant();
        var combined = $"{pathLower}\n{titleLower}";
        var fileName = pathLower.Contains('/') ? pathLower[(pathLower.LastIndexOf('/') + 1)..] : pathLower;
        var ext = fileName.Contains('.') ? fileName[(fileName.LastIndexOf('.') + 1)..] : "";

        if (ext is "dsf" or "dff" || DsdFormats.Contains(fmt) || combined.Contains("dsd"))
        {
            return "dsd";
        }
        if (combined.Contains("母带") || combined.Contains("mastertape") || combined.Contains("/master/") || combined.StartsWith("master/"))
        {
            return "master";
        }
        if (combined.Contains("spatial") || combined.Contains("atmos") || combined.Contains("surround") || combined.Contains("全景声")
            || fileName.Contains("_eg.") || titleLower.EndsWith("_eg")
            || channelCount > 2 || SpatialFormats.Contains(fmt))
        {
            return "spatial";
        }

        var isLossless = IsLosslessFormat(fmt) || ext is "flac" or "alac" or "wav" or "ape" or "wv" or "aiff" or "aif";
        if (isLossless && samplingRate >= 176400)
        {
            return "master";
        }
        if (combined.Contains("hi-res") || combined.Contains("hires") || combined.Contains("hi_res")
            || combined.Contains("高解析") || fileName.Contains("_hr.") || titleLower.EndsWith("_hr"))
        {
            return "hires";
        }
        if (isLossless && (bitDepth >= 24 || samplingRate > 48000))
        {
            return "hires";
        }
        if (isLossless)
        {
            return "lossless";
        }
        if (bitRate >= 256)
        {
            return "hq";
        }
        return "standard";
    }

    public static readonly IReadOnlyList<string> StandardFilterTierOrder = new[]
    {
        "master", "spatial", "hires", "lossless", "hq", "standard",
    };

    public sealed record QualityTierCount(string TierKey, string DisplayName, int Count);

    public static string ResolveTrackTierKey(TrackDto track) =>
        ResolveTierKey(
            track.Tier,
            track.Format,
            track.SamplingRate,
            track.BitDepth,
            track.ChannelCount,
            track.BitRate,
            track.FilePath,
            track.Title);

    public static bool MatchesQualityFilter(TrackDto track, string? qualityTierFilter)
    {
        if (string.IsNullOrWhiteSpace(qualityTierFilter)) return true;
        return string.Equals(ResolveTrackTierKey(track), qualityTierFilter, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<QualityTierCount> ComputeQualityTierCounts(IEnumerable<TrackDto> tracks)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["master"] = 0,
            ["spatial"] = 0,
            ["hires"] = 0,
            ["lossless"] = 0,
            ["hq"] = 0,
            ["standard"] = 0,
            ["dsd"] = 0,
        };
        foreach (var track in tracks)
        {
            var key = ResolveTrackTierKey(track);
            counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
        }

        var result = new List<QualityTierCount>(7);
        foreach (var key in StandardFilterTierOrder)
        {
            result.Add(new QualityTierCount(key, FormatTierDisplayName(key), counts[key]));
        }
        if (counts["dsd"] > 0)
        {
            result.Add(new QualityTierCount("dsd", FormatTierDisplayName("dsd"), counts["dsd"]));
        }
        return result;
    }

    public static QualityVisualStyle VisualStyleForTier(string tierKey) => tierKey switch
    {
        "dsd" or "master" or "spatial" or "hires" => QualityVisualStyle.Premium,
        "lossless" => QualityVisualStyle.Lossless,
        _ => QualityVisualStyle.Neutral,
    };

    public static string FormatTierDisplayName(string tierKey) => tierKey switch
    {
        "dsd" => "DSD",
        "master" => LocalizationService.Get("Master"),
        "spatial" => LocalizationService.Get("Spatial Audio"),
        "hires" => "Hi-Res",
        "lossless" => LocalizationService.Get("SQ Lossless"),
        "hq" => LocalizationService.Get("HQ"),
        "standard" => LocalizationService.Get("Standard"),
        _ => LocalizationService.Get("Standard"),
    };

    public static string FormatTierDescription(string tierKey) => tierKey switch
    {
        "dsd" => LocalizationService.Get("Direct Stream Digital master"),
        "master" => LocalizationService.Get("Restores studio detail"),
        "spatial" => LocalizationService.Get("Immersive spatial soundstage"),
        "hires" => LocalizationService.Get("High-resolution lossless"),
        "lossless" => LocalizationService.Get("CD-grade lossless audio"),
        "hq" => LocalizationService.Get("High-bitrate audio"),
        _ => LocalizationService.Get("Standard audio quality"),
    };

    public static QualityBadgeInfo FormatQualityBadge(TrackInfo? track, bool compact = false)
    {
        if (track is null) return new QualityBadgeInfo("", "", false);
        var sourceLabel = FormatSourceLabel(track.Source, track.SourceKind, track.PluginId, track.PluginName);
        return FormatQualityBadge(
            track.Format,
            track.SamplingRate,
            track.BitDepth,
            track.ChannelCount,
            track.BitRate,
            sourceLabel,
            track.FileBytes,
            compact,
            track.Tier,
            track.FilePath,
            track.Title);
    }

    public static QualityBadgeInfo FormatQualityBadge(TrackDto? track, bool compact = true)
    {
        if (track is null) return new QualityBadgeInfo("", "", false);
        var sourceLabel = FormatSourceBadge(track);
        return FormatQualityBadge(
            track.Format,
            track.SamplingRate,
            track.BitDepth,
            track.ChannelCount,
            track.BitRate,
            sourceLabel,
            track.FileBytes,
            compact,
            track.Tier,
            track.FilePath,
            track.Title);
    }

    public static QualityBadgeInfo FormatQualityBadge(
        string? rawFormat,
        int samplingRate,
        int bitDepth,
        int channelCount,
        int bitRate,
        string? sourceLabel = null,
        long fileBytes = 0,
        bool compact = false,
        string? explicitTier = null,
        string? filePath = null,
        string? title = null)
    {
        _ = compact;
        var fmt = (rawFormat ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(explicitTier) && fmt.Length == 0 && samplingRate <= 0 && bitDepth <= 0 && bitRate <= 0)
        {
            return new QualityBadgeInfo("", "", false);
        }

        var tierKey = ResolveTierKey(explicitTier, fmt, samplingRate, bitDepth, channelCount, bitRate, filePath, title);
        var badge = FormatTierDisplayName(tierKey);
        var style = VisualStyleForTier(tierKey);
        var isPremium = style == QualityVisualStyle.Premium;

        var tooltipParts = new List<string>(8);
        tooltipParts.Add(badge);
        if (fmt.Length > 0 && !string.Equals(fmt, badge, StringComparison.OrdinalIgnoreCase))
        {
            tooltipParts.Add(fmt);
        }
        if (bitDepth > 0) tooltipParts.Add($"{bitDepth} bit");
        if (samplingRate > 0) tooltipParts.Add(FormatSampleRateWithUnit(samplingRate));
        if (channelCount > 0) tooltipParts.Add(FormatChannelDetail(channelCount));
        if (bitRate > 0) tooltipParts.Add($"{bitRate} kbps");
        if (fileBytes > 0) tooltipParts.Add(FormatBytes(fileBytes));
        if (!string.IsNullOrWhiteSpace(sourceLabel)) tooltipParts.Add(sourceLabel.Trim());

        var tooltip = string.Join(" · ", tooltipParts);
        return new QualityBadgeInfo(badge, tooltip, isPremium, style, tierKey);
    }

    public static void ApplyQualityBadgeStyle(Border badge, TextBlock text, bool isHiRes, bool isDark) =>
        ApplyQualityBadgeStyle(badge, text, isHiRes ? QualityVisualStyle.Premium : QualityVisualStyle.Neutral, isDark);

    public static void ApplyQualityBadgeStyle(Border badge, TextBlock text, QualityVisualStyle style, bool isDark)
    {
        switch (style)
        {
            case QualityVisualStyle.Premium:
                text.Foreground = new SolidColorBrush(isDark
                    ? Color.FromArgb(255, 246, 200, 82)
                    : Color.FromArgb(255, 168, 108, 0));
                badge.Background = new SolidColorBrush(isDark
                    ? Color.FromArgb(34, 246, 200, 82)
                    : Color.FromArgb(28, 204, 138, 0));
                badge.BorderBrush = new SolidColorBrush(isDark
                    ? Color.FromArgb(105, 246, 200, 82)
                    : Color.FromArgb(95, 184, 120, 0));
                badge.BorderThickness = new Thickness(1);
                break;
            case QualityVisualStyle.Lossless:
                text.Foreground = new SolidColorBrush(isDark
                    ? Color.FromArgb(255, 77, 212, 232)
                    : Color.FromArgb(255, 11, 122, 148));
                badge.Background = new SolidColorBrush(isDark
                    ? Color.FromArgb(34, 56, 198, 224)
                    : Color.FromArgb(26, 14, 148, 178));
                badge.BorderBrush = new SolidColorBrush(isDark
                    ? Color.FromArgb(102, 56, 198, 224)
                    : Color.FromArgb(92, 14, 148, 178));
                badge.BorderThickness = new Thickness(1);
                break;
            default:
                text.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
                badge.Background = (Brush)Application.Current.Resources["HoverBrush"];
                badge.BorderBrush = new SolidColorBrush(Colors.Transparent);
                badge.BorderThickness = new Thickness(1);
                break;
        }
    }

    public static string FormatQualityTier(
        string? rawFormat,
        int samplingRate,
        int bitDepth,
        int channelCount = 0,
        int bitRate = 0,
        string? explicitTier = null,
        string? filePath = null,
        string? title = null)
    {
        var fmt = (rawFormat ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(explicitTier) && fmt.Length == 0 && samplingRate <= 0 && bitDepth <= 0 && bitRate <= 0)
        {
            return "—";
        }
        var tierKey = ResolveTierKey(explicitTier, fmt, samplingRate, bitDepth, channelCount, bitRate, filePath, title);
        var tierName = FormatTierDisplayName(tierKey);
        return fmt.Length > 0 && !string.Equals(fmt, tierName, StringComparison.OrdinalIgnoreCase)
            ? $"{tierName} · {fmt}"
            : tierName;
    }

    public static string FormatBitDepthAndSampleRate(int bitDepth, int samplingRate)
    {
        var hasBit = bitDepth > 0;
        var hasRate = samplingRate > 0;
        if (hasBit && hasRate) return $"{bitDepth} bit / {FormatSampleRateWithUnit(samplingRate)}";
        if (hasBit) return $"{bitDepth} bit";
        if (hasRate) return FormatSampleRateWithUnit(samplingRate);
        return "—";
    }

    public static string FormatChannelLabel(int channelCount) => channelCount <= 0 ? "—" : FormatChannelDetail(channelCount);

    public static string FormatBitRateLabel(int bitRate) => bitRate > 0 ? $"{bitRate} kbps" : "—";

    public static string FormatFileSizeOrDash(long bytes) => bytes > 0 ? FormatBytes(bytes) : "—";

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024L) return $"{bytes} B";
        if (bytes < 1024L * 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} KB", bytes / 1024.0);
        if (bytes < 1024L * 1024L * 1024L) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", bytes / (1024.0 * 1024.0));
        return string.Format(CultureInfo.InvariantCulture, "{0:0.00} GB", bytes / (1024.0 * 1024.0 * 1024.0));
    }

    public static string FormatVersionTechSpec(TrackVersionInfo version)
    {
        var tierKey = ResolveTierKey(version.Tier, version.Format, version.SamplingRate, version.BitDepth, version.ChannelCount, version.BitRate, version.FilePath);
        var fmt = (version.Format ?? "").Trim().ToUpperInvariant();
        var parts = new List<string>(4);
        if (fmt.Length > 0) parts.Add(fmt);

        if (tierKey is "hq" or "standard")
        {
            if (version.BitRate > 0) parts.Add($"{version.BitRate}k");
            else if (version.SamplingRate > 0) parts.Add(FormatSampleRateWithUnit(version.SamplingRate).Replace(" ", ""));
        }
        else
        {
            var rateShort = FormatSampleRateShort(version.SamplingRate);
            if (version.BitDepth > 0 && rateShort.Length > 0) parts.Add($"{version.BitDepth}/{rateShort}");
            else if (version.BitDepth > 0) parts.Add($"{version.BitDepth}bit");
            else if (rateShort.Length > 0) parts.Add(FormatSampleRateWithUnit(version.SamplingRate).Replace(" ", ""));

            var chTag = FormatMultichannelTag(version.ChannelCount);
            if (chTag.Length > 0) parts.Add(chTag);
            if (version.BitRate > 0) parts.Add($"{version.BitRate}k");
        }

        return string.Join(" · ", parts);
    }

    public static Flyout BuildQualitySwitcherFlyout(
        TrackInfo track,
        Action<string> onSelect)
    {
        var dark = AuroraWinUI.Core.ThemedDialogs.IsAppDark;
        var flyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top,
        };

        var versions = track.Versions.Count >= 2
            ? track.Versions
            : new[]
            {
                new TrackVersionInfo
                {
                    Key = track.Key,
                    Tier = ResolveTierKey(track.Tier, track.Format, track.SamplingRate, track.BitDepth, track.ChannelCount, track.BitRate, track.FilePath, track.Title),
                    Format = track.Format,
                    SamplingRate = track.SamplingRate,
                    BitDepth = track.BitDepth,
                    ChannelCount = track.ChannelCount,
                    BitRate = track.BitRate,
                    FileBytes = track.FileBytes,
                    FilePath = track.FilePath,
                    Source = track.Source,
                    Current = true,
                },
            };

        var highSpec = new List<TrackVersionInfo>();
        var regular = new List<TrackVersionInfo>();
        foreach (var v in versions)
        {
            var tk = ResolveTierKey(v.Tier, v.Format, v.SamplingRate, v.BitDepth, v.ChannelCount, v.BitRate, v.FilePath);
            if (VisualStyleForTier(tk) == QualityVisualStyle.Premium) highSpec.Add(v);
            else regular.Add(v);
        }

        var primaryFg = AuroraWinUI.Core.ThemedDialogs.PrimaryTextBrush(dark);
        var secondaryFg = AuroraWinUI.Core.ThemedDialogs.SecondaryTextBrush(dark);
        var goldFg = new SolidColorBrush(dark ? Color.FromArgb(255, 246, 200, 82) : Color.FromArgb(255, 168, 108, 0));
        var goldBg = new SolidColorBrush(dark ? Color.FromArgb(30, 246, 200, 82) : Color.FromArgb(24, 204, 138, 0));
        var goldBorder = new SolidColorBrush(dark ? Color.FromArgb(145, 246, 200, 82) : Color.FromArgb(135, 184, 120, 0));
        var cyanFg = new SolidColorBrush(dark ? Color.FromArgb(255, 77, 212, 232) : Color.FromArgb(255, 11, 122, 148));
        var cyanBg = new SolidColorBrush(dark ? Color.FromArgb(26, 56, 198, 224) : Color.FromArgb(20, 14, 148, 178));
        var cyanBorder = new SolidColorBrush(dark ? Color.FromArgb(120, 56, 198, 224) : Color.FromArgb(110, 14, 148, 178));
        var cardIdleBg = new SolidColorBrush(dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(12, 16, 37, 72));
        var cardIdleBorder = new SolidColorBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(26, 16, 37, 72));
        var cardHoverBg = new SolidColorBrush(dark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(22, 16, 37, 72));
        var dividerBrush = new SolidColorBrush(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(24, 16, 37, 72));

        var root = new StackPanel
        {
            Spacing = 6,
            Width = 268,
            Padding = new Thickness(2, 0, 2, 0),
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
        };

        root.Children.Add(new TextBlock
        {
            Text = versions.Count >= 2
                ? LocalizationService.Get("Switch quality")
                : LocalizationService.Get("Audio quality"),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = secondaryFg,
            Margin = new Thickness(2, 0, 2, 2),
        });

        Border BuildRow(TrackVersionInfo v, bool isCard)
        {
            var tk = ResolveTierKey(v.Tier, v.Format, v.SamplingRate, v.BitDepth, v.ChannelCount, v.BitRate, v.FilePath);
            var isCurrent = v.Current || string.Equals(v.Key, track.Key, StringComparison.Ordinal);
            var isSq = tk == "lossless";
            var tierName = FormatTierDisplayName(tk);
            var techSpec = FormatVersionTechSpec(v);
            var sizeText = v.FileBytes > 0 ? FormatBytes(v.FileBytes) : "";

            var accentFg = isCard ? goldFg : (isSq ? cyanFg : primaryFg);

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(new TextBlock
            {
                Text = tierName,
                FontSize = 13,
                FontWeight = (isCard || isCurrent) ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = isCurrent ? accentFg : primaryFg,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (v.NeedsDisambiguator && !string.IsNullOrWhiteSpace(v.Disambiguator))
            {
                titleRow.Children.Add(new TextBlock
                {
                    Text = v.Disambiguator.Trim(),
                    FontSize = 11,
                    Foreground = secondaryFg,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 84,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            left.Children.Add(titleRow);

            if (techSpec.Length > 0)
            {
                left.Children.Add(new TextBlock
                {
                    Text = techSpec,
                    FontSize = 11.5,
                    Foreground = secondaryFg,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (sizeText.Length > 0)
            {
                right.Children.Add(new TextBlock
                {
                    Text = sizeText,
                    FontSize = 11.5,
                    Foreground = secondaryFg,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            if (isCurrent)
            {
                right.Children.Add(new TextBlock
                {
                    Text = "✓",
                    FontSize = 13,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = accentFg,
                    TextWrapping = TextWrapping.NoWrap,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            Brush idleBg;
            Brush borderBrush;
            if (isCard)
            {
                idleBg = isCurrent ? goldBg : cardIdleBg;
                borderBrush = isCurrent ? goldBorder : cardIdleBorder;
            }
            else
            {
                idleBg = isCurrent ? (isSq ? cyanBg : cardIdleBg) : new SolidColorBrush(Colors.Transparent);
                borderBrush = isCurrent ? (isSq ? cyanBorder : cardIdleBorder) : new SolidColorBrush(Colors.Transparent);
            }

            var container = new Border
            {
                CornerRadius = new CornerRadius(isCard ? 9 : 8),
                Padding = isCard ? new Thickness(11, 8, 11, 8) : new Thickness(10, 7, 10, 7),
                Background = idleBg,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(isCard && isCurrent ? 1.2 : 1),
                Child = grid,
            };
            if (!isCurrent && !string.IsNullOrWhiteSpace(v.Key))
            {
                var capturedKey = v.Key;
                container.PointerEntered += (_, _) => container.Background = cardHoverBg;
                container.PointerExited += (_, _) => container.Background = idleBg;
                container.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    flyout.Hide();
                    onSelect(capturedKey);
                };
            }
            return container;
        }

        if (highSpec.Count > 0)
        {
            var cardsStack = new StackPanel { Spacing = 6 };
            foreach (var v in highSpec) cardsStack.Children.Add(BuildRow(v, isCard: true));
            root.Children.Add(cardsStack);
        }

        if (highSpec.Count > 0 && regular.Count > 0)
        {
            root.Children.Add(new Border
            {
                Height = 1,
                Background = dividerBrush,
                Margin = new Thickness(2, 1, 2, 1),
            });
        }

        if (regular.Count > 0)
        {
            var listStack = new StackPanel { Spacing = 4 };
            foreach (var v in regular) listStack.Children.Add(BuildRow(v, isCard: false));
            root.Children.Add(listStack);
        }

        flyout.Content = root;
        return AuroraWinUI.Core.ThemedDialogs.ApplyFlyoutTheme(flyout);
    }

    private static string FormatSampleRateShort(int samplingRateHz)
    {
        if (samplingRateHz <= 0) return "";
        if (samplingRateHz >= 1_000_000)
        {
            var mhz = samplingRateHz / 1_000_000.0;
            return mhz.ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }
        var khz = samplingRateHz / 1000.0;
        return khz.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string FormatSampleRateWithUnit(int samplingRateHz)
    {
        if (samplingRateHz <= 0) return "";
        if (samplingRateHz >= 1_000_000)
        {
            var mhz = samplingRateHz / 1_000_000.0;
            return mhz.ToString("0.##", CultureInfo.InvariantCulture) + " MHz";
        }
        var khz = samplingRateHz / 1000.0;
        return khz.ToString("0.#", CultureInfo.InvariantCulture) + " kHz";
    }

    private static string FormatMultichannelTag(int channelCount) => channelCount switch
    {
        <= 2 => "",
        6 => "5.1",
        8 => "7.1",
        _ => $"{channelCount}ch",
    };

    private static string FormatChannelDetail(int channelCount) => channelCount switch
    {
        1 => LocalizationService.Get("Mono (1ch)"),
        2 => LocalizationService.Get("Stereo (2ch)"),
        6 => "5.1 (6ch)",
        8 => "7.1 (8ch)",
        _ => $"{channelCount}ch",
    };

    private static string FormatSourceLabel(string source, string sourceKind, string pluginId, string pluginName)
    {
        var isPlugin = string.Equals(sourceKind, "PLUGIN", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase);
        if (isPlugin)
        {
            if (!string.IsNullOrWhiteSpace(pluginName)) return pluginName.Trim();
            if (!string.IsNullOrWhiteSpace(pluginId) && pluginId.Length <= 20 && !pluginId.Contains(':'))
            {
                return pluginId.Trim();
            }
            return LocalizationService.Get("Source plugin");
        }
        var isRadio = string.Equals(sourceKind, "RADIO", StringComparison.OrdinalIgnoreCase)
            || source is "radio" or "radio-browser" or "server-radio" or "podcast" or "Radio";
        if (isRadio) return LocalizationService.Get("Source radio");
        var isLocal = string.Equals(sourceKind, "LOCAL", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(source);
        return isLocal ? LocalizationService.Get("Source local") : LocalizationService.Get("Source server");
    }

    /// <summary>
    /// Unified source badge label across Recent Plays and other views.
    /// For plugin tracks, displays the concrete plugin name when available (e.g. "B站" / plugin name),
    /// falling back to generic "Plugin" only when metadata is genuinely missing.
    /// </summary>
    public static string FormatSourceBadge(TrackDto track)
    {
        if (track.IsPlugin)
        {
            if (!string.IsNullOrWhiteSpace(track.PluginName))
            {
                return track.PluginName.Trim();
            }
            if (!string.IsNullOrWhiteSpace(track.PluginId) &&
                track.PluginId.Length <= 20 &&
                !track.PluginId.Contains(':'))
            {
                return track.PluginId.Trim();
            }
            return LocalizationService.Get("Source plugin");
        }
        if (track.IsRadio) return LocalizationService.Get("Source radio");
        if (track.IsServer) return LocalizationService.Get("Source server");
        return LocalizationService.Get("Source local");
    }

    public static string FormatDuration(long milliseconds)
    {
        if (milliseconds <= 0) return "";
        var total = TimeSpan.FromMilliseconds(milliseconds);
        return total.TotalHours >= 1
            ? $"{(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00}"
            : $"{total.Minutes}:{total.Seconds:00}";
    }

    public static bool IsPlaceholderMeta(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var trimmed = value.Trim();
        return trimmed.Equals("未知艺人", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("未知歌手", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("未知专辑", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
    }

    public static string CleanMeta(string? value) => IsPlaceholderMeta(value) ? "" : value!.Trim();

    public static string QualityBadge(string? quality)
    {
        var q = (quality ?? "").Trim().ToLowerInvariant();
        if (q.Contains("master") || q.Contains("atmos") || q.Contains("hires") || q.Contains("hi-res")) return "HR";
        if (q.Contains("flac") || q.Contains("lossless") || q.Contains("sq") || q.Contains("ape") || q.Contains("wav")) return "SQ";
        if (q.Contains("320") || q.Contains("high") || q.Contains("hq")) return "HQ";
        return "";
    }

    public static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}
