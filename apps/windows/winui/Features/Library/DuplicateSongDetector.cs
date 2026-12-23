using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

public enum DuplicateMatchMode
{
    Strict,
    SameTitle,
    CrossAccount,
}

public sealed record DuplicateSongItem(
    TrackDto Track,
    bool IsHighDuplicate);

public sealed record DuplicateSongGroup(
    string DisplayTitle,
    string DisplayArtist,
    bool HasHighDuplicate,
    IReadOnlyList<DuplicateSongItem> Items);

public sealed record DuplicateDetectionResult(
    DuplicateMatchMode Mode,
    int TotalScanned,
    IReadOnlyList<DuplicateSongGroup> Groups)
{
    public int GroupCount => Groups.Count;
    public int TotalDuplicateSongs => Groups.Sum(g => g.Items.Count);
}

/// <summary>
/// Pure duplicate song detector supporting strict matching (normalized title + normalized artist +
/// duration delta &lt;= 2s), suspected same-title matching, and cross-account matching (same server
/// host across different accounts), plus high-duplicate flagging and plain-text report export.
/// </summary>
public static class DuplicateSongDetector
{
    public const long StrictDurationToleranceMs = 2000L;

    private static readonly Regex TrailingBracketSuffixRegex = new(
        @"\s*(?:\([^()]*\)|\[[^\[\]]*\])\s*$",
        RegexOptions.Compiled);

    private static readonly Regex WhitespaceRunRegex = new(
        @"\s+",
        RegexOptions.Compiled);

    /// <summary>
    /// Normalizes a song title or artist: trims, converts full-width characters and common CJK
    /// punctuation to half-width ASCII equivalents, collapses whitespace, and lowercases.
    /// </summary>
    public static string NormalizeText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var nfkc = raw.Trim().Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(nfkc.Length);
        foreach (var ch in nfkc)
        {
            sb.Append(ch switch
            {
                '\u2018' or '\u2019' or '\u02BC' or '\uFF07' => '\'',
                '\u201C' or '\u201D' or '\u300C' or '\u300D' or '\u300E' or '\u300F' => '"',
                '\u2013' or '\u2014' or '\u2015' or '\u2212' => '-',
                '\u3001' or '\uFF0C' => ',',
                '\u3002' => '.',
                '\u3010' => '[',
                '\u3011' => ']',
                '\u300A' => '<',
                '\u300B' => '>',
                '\u00B7' or '\u30FB' or '\u2022' => ' ',
                _ => ch,
            });
        }
        return WhitespaceRunRegex.Replace(sb.ToString().Trim(), " ").ToLowerInvariant();
    }

    public static string NormalizeTitle(string? raw) => NormalizeText(raw);

    /// <summary>
    /// Normalizes a title for suspected same-title matching: strips trailing parenthetical or
    /// bracketed version/edition suffixes (e.g. "(Hi-Res)", "(Live)", "[24bit]") when a non-empty
    /// base title remains.
    /// </summary>
    public static string NormalizeTitleLoose(string? raw)
    {
        var strict = NormalizeTitle(raw);
        if (strict.Length == 0) return "";
        var current = strict;
        while (true)
        {
            var next = TrailingBracketSuffixRegex.Replace(current, "").Trim();
            if (next.Length == 0 || next.Length == current.Length) break;
            current = next;
        }
        return current;
    }

    public static string NormalizeArtist(string? raw)
    {
        if (TrackFormatters.IsPlaceholderMeta(raw)) return "";
        var trimmed = raw!.Trim();
        if (trimmed.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        return NormalizeText(trimmed);
    }

    public static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return path.Trim().Replace('\\', '/');
    }

    /// <summary>
    /// Extracts the normalized server base URL / host from a Track.Source string of the form
    /// "https://host:port/path#account".
    /// </summary>
    public static string ExtractServerHostKey(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "";
        var trimmed = source.Trim();
        var hash = trimmed.LastIndexOf('#');
        var basePart = (hash >= 0 ? trimmed[..hash] : trimmed).Trim();
        if (basePart.Length == 0) return "";
        if (Uri.TryCreate(basePart, UriKind.Absolute, out var uri))
        {
            var host = uri.Host.ToLowerInvariant();
            var port = uri.IsDefaultPort ? "" : $":{uri.Port}";
            var path = uri.AbsolutePath.TrimEnd('/');
            return $"{uri.Scheme.ToLowerInvariant()}://{host}{port}{path}".TrimEnd('/');
        }
        return basePart.TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>
    /// Extracts the account name suffix after '#' from a Track.Source string (e.g. "FamMusic").
    /// </summary>
    public static string ExtractAccountName(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return "";
        var trimmed = source.Trim();
        var hash = trimmed.LastIndexOf('#');
        if (hash < 0 || hash + 1 >= trimmed.Length) return "";
        return trimmed[(hash + 1)..].Trim();
    }

    /// <summary>
    /// Returns true if the supplied track set contains tracks from at least 2 distinct accounts
    /// sharing the same normalized server host/baseUrl.
    /// </summary>
    public static bool HasMultipleAccountsOnSameServer(IReadOnlyList<TrackDto> tracks)
    {
        var accountsByHost = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var track in tracks)
        {
            if (!track.IsServer) continue;
            var host = ExtractServerHostKey(track.Source);
            var account = ExtractAccountName(track.Source);
            if (host.Length == 0 || account.Length == 0) continue;
            if (!accountsByHost.TryGetValue(host, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                accountsByHost[host] = set;
            }
            set.Add(account);
            if (set.Count >= 2) return true;
        }
        return false;
    }

    public static DuplicateDetectionResult Detect(
        IReadOnlyList<TrackDto> tracks,
        DuplicateMatchMode mode = DuplicateMatchMode.Strict)
    {
        if (tracks.Count < 2)
        {
            return new DuplicateDetectionResult(mode, tracks.Count, Array.Empty<DuplicateSongGroup>());
        }

        var groups = mode switch
        {
            DuplicateMatchMode.Strict => DetectStrict(tracks),
            DuplicateMatchMode.SameTitle => DetectSameTitle(tracks),
            DuplicateMatchMode.CrossAccount => DetectCrossAccount(tracks),
            _ => DetectStrict(tracks),
        };

        return new DuplicateDetectionResult(mode, tracks.Count, groups);
    }

    private static IReadOnlyList<DuplicateSongGroup> DetectStrict(IReadOnlyList<TrackDto> tracks)
    {
        var buckets = new Dictionary<(string Title, string Artist), List<TrackDto>>();
        foreach (var track in tracks)
        {
            var normTitle = NormalizeTitle(track.Title);
            if (normTitle.Length == 0) continue;
            var normArtist = NormalizeArtist(track.Artist);
            var key = (normTitle, normArtist);
            if (!buckets.TryGetValue(key, out var list))
            {
                list = new List<TrackDto>();
                buckets[key] = list;
            }
            list.Add(track);
        }

        var result = new List<DuplicateSongGroup>();
        foreach (var bucket in buckets.Values)
        {
            if (bucket.Count < 2) continue;

            bucket.Sort((a, b) => a.DurationMs.CompareTo(b.DurationMs));
            var i = 0;
            while (i < bucket.Count)
            {
                var anchorDuration = bucket[i].DurationMs;
                var cluster = new List<TrackDto> { bucket[i] };
                var j = i + 1;
                while (j < bucket.Count && Math.Abs(bucket[j].DurationMs - anchorDuration) <= StrictDurationToleranceMs)
                {
                    cluster.Add(bucket[j]);
                    j++;
                }
                if (cluster.Count >= 2)
                {
                    result.Add(BuildGroup(cluster));
                }
                i = j;
            }
        }

        SortGroups(result);
        return result;
    }

    private static IReadOnlyList<DuplicateSongGroup> DetectSameTitle(IReadOnlyList<TrackDto> tracks)
    {
        var buckets = new Dictionary<string, List<TrackDto>>(StringComparer.Ordinal);
        foreach (var track in tracks)
        {
            var normTitle = NormalizeTitleLoose(track.Title);
            if (normTitle.Length == 0) continue;
            if (!buckets.TryGetValue(normTitle, out var list))
            {
                list = new List<TrackDto>();
                buckets[normTitle] = list;
            }
            list.Add(track);
        }

        var result = new List<DuplicateSongGroup>();
        foreach (var bucket in buckets.Values)
        {
            if (bucket.Count < 2) continue;
            result.Add(BuildGroup(bucket));
        }

        SortGroups(result);
        return result;
    }

    private static IReadOnlyList<DuplicateSongGroup> DetectCrossAccount(IReadOnlyList<TrackDto> tracks)
    {
        var buckets = new Dictionary<(string Host, string Title, string Artist), List<TrackDto>>();
        foreach (var track in tracks)
        {
            if (!track.IsServer) continue;
            var host = ExtractServerHostKey(track.Source);
            var account = ExtractAccountName(track.Source);
            if (host.Length == 0 || account.Length == 0) continue;
            var normTitle = NormalizeTitle(track.Title);
            if (normTitle.Length == 0) continue;
            var normArtist = NormalizeArtist(track.Artist);
            var key = (host, normTitle, normArtist);
            if (!buckets.TryGetValue(key, out var list))
            {
                list = new List<TrackDto>();
                buckets[key] = list;
            }
            list.Add(track);
        }

        var result = new List<DuplicateSongGroup>();
        foreach (var bucket in buckets.Values)
        {
            if (bucket.Count < 2) continue;
            bucket.Sort((a, b) => a.DurationMs.CompareTo(b.DurationMs));
            var i = 0;
            while (i < bucket.Count)
            {
                var anchorDuration = bucket[i].DurationMs;
                var cluster = new List<TrackDto> { bucket[i] };
                var j = i + 1;
                while (j < bucket.Count && Math.Abs(bucket[j].DurationMs - anchorDuration) <= StrictDurationToleranceMs)
                {
                    cluster.Add(bucket[j]);
                    j++;
                }
                if (cluster.Count >= 2)
                {
                    var distinctAccounts = cluster
                        .Select(t => ExtractAccountName(t.Source))
                        .Where(a => a.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count();
                    if (distinctAccounts >= 2)
                    {
                        result.Add(BuildGroup(cluster));
                    }
                }
                i = j;
            }
        }

        SortGroups(result);
        return result;
    }

    private static DuplicateSongGroup BuildGroup(List<TrackDto> rawTracks)
    {
        var ordered = rawTracks
            .OrderByDescending(QualityRank)
            .ThenByDescending(t => t.BitDepth)
            .ThenByDescending(t => t.SamplingRate)
            .ThenByDescending(t => t.BitRate)
            .ThenByDescending(t => t.FileBytes)
            .ThenBy(t => ExtractAccountName(t.Source), StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => ResolveDisplayPath(t), StringComparer.OrdinalIgnoreCase)
            .ToList();

        var highFlags = new bool[ordered.Count];
        for (var i = 0; i < ordered.Count; i++)
        {
            for (var j = i + 1; j < ordered.Count; j++)
            {
                if (IsHighDuplicatePair(ordered[i], ordered[j]))
                {
                    highFlags[i] = true;
                    highFlags[j] = true;
                }
            }
        }

        var items = new List<DuplicateSongItem>(ordered.Count);
        var hasHigh = false;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (highFlags[i]) hasHigh = true;
            items.Add(new DuplicateSongItem(ordered[i], highFlags[i]));
        }

        var displayTitle = ordered.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Title))?.Title.Trim() ?? "";
        var distinctArtists = ordered
            .Select(t => TrackFormatters.CleanMeta(t.Artist))
            .Where(a => a.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var displayArtist = distinctArtists.Count switch
        {
            0 => "",
            1 => distinctArtists[0],
            _ => string.Join(" / ", distinctArtists),
        };

        return new DuplicateSongGroup(displayTitle, displayArtist, hasHigh, items);
    }

    public static bool IsHighDuplicatePair(TrackDto a, TrackDto b)
    {
        var pathA = NormalizePath(ResolveDisplayPath(a));
        var pathB = NormalizePath(ResolveDisplayPath(b));
        if (pathA.Length > 0 && pathB.Length > 0 &&
            string.Equals(pathA, pathB, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var fmtA = (a.Format ?? "").Trim();
        var fmtB = (b.Format ?? "").Trim();
        return a.FileBytes > 0
            && a.FileBytes == b.FileBytes
            && a.DurationMs > 0
            && a.DurationMs == b.DurationMs
            && fmtA.Length > 0
            && string.Equals(fmtA, fmtB, StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveDisplayPath(TrackDto track)
    {
        if (!string.IsNullOrWhiteSpace(track.FilePath)) return track.FilePath.Trim();
        if (track.IsLocal && !string.IsNullOrWhiteSpace(track.Id)) return track.Id.Trim();
        return "";
    }

    private static int QualityRank(TrackDto track)
    {
        if (TrackFormatters.IsHiResAudio(track.Format, track.SamplingRate, track.BitDepth)) return 3;
        if (TrackFormatters.IsLosslessFormat(track.Format)) return 2;
        return track.BitRate >= 256 ? 1 : 0;
    }

    private static void SortGroups(List<DuplicateSongGroup> groups)
    {
        groups.Sort((a, b) =>
        {
            var highCmp = b.HasHighDuplicate.CompareTo(a.HasHighDuplicate);
            if (highCmp != 0) return highCmp;
            var countCmp = b.Items.Count.CompareTo(a.Items.Count);
            if (countCmp != 0) return countCmp;
            return StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayTitle, b.DisplayTitle);
        });
    }

    public static string BuildPlainTextReport(
        DuplicateDetectionResult result,
        string scopeLabel,
        string modeLabel,
        string highDuplicateTag)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Aurora Music - {scopeLabel} ({modeLabel})");
        sb.AppendLine($"Groups: {result.GroupCount} | Songs: {result.TotalDuplicateSongs} | Scanned: {result.TotalScanned}");
        sb.AppendLine(new string('-', 60));

        for (var i = 0; i < result.Groups.Count; i++)
        {
            var group = result.Groups[i];
            sb.AppendLine();
            var artistSuffix = string.IsNullOrWhiteSpace(group.DisplayArtist) ? "" : $" - {group.DisplayArtist}";
            sb.AppendLine($"[{i + 1}] {group.DisplayTitle}{artistSuffix} ({group.Items.Count})");
            foreach (var item in group.Items)
            {
                var t = item.Track;
                var badge = TrackFormatters.FormatQualityBadge(t, compact: true).Text;
                var parts = new List<string>(8);
                var account = ExtractAccountName(t.Source);
                if (account.Length > 0) parts.Add($"#{account}");
                if (!string.IsNullOrWhiteSpace(t.Title)) parts.Add(t.Title.Trim());
                var artist = TrackFormatters.CleanMeta(t.Artist);
                if (artist.Length > 0) parts.Add(artist);
                if (!string.IsNullOrWhiteSpace(badge)) parts.Add(badge);
                if (t.BitRate > 0) parts.Add($"{t.BitRate} kbps");
                if (t.FileBytes > 0) parts.Add(TrackFormatters.FormatBytes(t.FileBytes));
                var album = TrackFormatters.CleanMeta(t.Album);
                if (album.Length > 0) parts.Add(album);
                var dur = TrackFormatters.FormatDuration(t.DurationMs);
                if (dur.Length > 0) parts.Add(dur);
                if (item.IsHighDuplicate) parts.Add($"[{highDuplicateTag}]");

                sb.Append("  - ").AppendLine(string.Join(" | ", parts));
                var path = ResolveDisplayPath(t);
                if (path.Length > 0)
                {
                    sb.Append("    Path: ").AppendLine(path);
                }
                if (t.IsServer && !string.IsNullOrWhiteSpace(t.Id))
                {
                    var src = string.IsNullOrWhiteSpace(t.Source) ? "" : $" ({t.Source})";
                    sb.Append("    Server ID: ").Append(t.Id).AppendLine(src);
                }
            }
        }
        return sb.ToString();
    }
}
