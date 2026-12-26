using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.NowPlaying;

namespace Aurora.WinUI.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Run("Strict mode detects true duplicate with full-width punctuation, case, whitespace and <=2s diff", TestStrictTrueDuplicate);
        Run("Strict mode excludes same title with different artist", TestStrictExcludesDifferentArtist);
        Run("Strict mode excludes same title and artist when duration diff > 2s", TestStrictExcludesDurationOverTwoSeconds);
        Run("Same-title mode groups different artists and version suffixes", TestSameTitleIncludesDifferentArtistsAndSuffixes);
        Run("High-duplicate flag triggers for identical path or identical size+duration+format", TestHighDuplicateFlagging);
        Run("Cross-account mode matches same server host across different accounts and excludes single-account or different hosts", TestCrossAccountDetection);
        Run("Plain-text report includes group stats, quality badge, path, and server ID", TestPlainTextReport);
        Run("Quality filter counts sum to full collection total and omit DSD when absent", TestQualityFilterCountsFullCollection);
        Run("Quality filter includes DSD when present and matches each tier accurately", TestQualityFilterWithDsdAndMatching);
        Run("Every Application.Current.Resources lookup in WinUI C# references a defined resource key", TestAllWinUiResourceKeysExist);
        Run("Desktop lyrics two-line slot allocation alternates top/bottom by parity and handles boundaries", TestDesktopLyricsParitySlotAllocation);

        Console.WriteLine($"DuplicateSongDetectorTests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"  [PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine($"  [FAIL] {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static TrackDto MakeTrack(
        string id,
        string title,
        string artist,
        long durationMs,
        string format = "FLAC",
        int samplingRate = 44100,
        int bitDepth = 16,
        int bitRate = 950,
        long fileBytes = 28_000_000,
        string filePath = "",
        string source = "",
        string sourceKind = "LOCAL",
        string album = "Test Album") => new()
        {
            Id = id,
            Key = $"{sourceKind}:{id}",
            Title = title,
            Artist = artist,
            Album = album,
            DurationMs = durationMs,
            Format = format,
            SamplingRate = samplingRate,
            BitDepth = bitDepth,
            BitRate = bitRate,
            FileBytes = fileBytes,
            FilePath = filePath,
            Source = source,
            SourceKind = sourceKind,
        };

    private static void TestStrictTrueDuplicate()
    {
        var tracks = new[]
        {
            MakeTrack("1", "  Hello, World！ ", "Jay Chou", 240_000, format: "FLAC", samplingRate: 96000, bitDepth: 24, fileBytes: 85_000_000, filePath: @"D:\Music\HiRes\hello.flac"),
            MakeTrack("2", "hello, world!", "  jay chou ", 241_900, format: "MP3", samplingRate: 44100, bitDepth: 0, bitRate: 320, fileBytes: 9_600_000, filePath: @"D:\Music\MP3\hello.mp3"),
        };

        var result = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.Strict);
        Assert(result.GroupCount == 1, $"Expected 1 strict group, got {result.GroupCount}");
        Assert(result.TotalDuplicateSongs == 2, $"Expected 2 songs, got {result.TotalDuplicateSongs}");
        Assert(result.Groups[0].Items[0].Track.Id == "1", "Expected Hi-Res version ordered first");
        Assert(!result.Groups[0].HasHighDuplicate, "Different format/size/path should not be flagged as high duplicate");
    }

    private static void TestStrictExcludesDifferentArtist()
    {
        var tracks = new[]
        {
            MakeTrack("1", "晴天", "周杰伦", 269_000, filePath: @"D:\Music\a.flac"),
            MakeTrack("2", "晴天", "翻唱歌手", 269_500, filePath: @"D:\Music\b.flac"),
        };

        var strict = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.Strict);
        Assert(strict.GroupCount == 0, $"Expected 0 strict groups for different artists, got {strict.GroupCount}");
    }

    private static void TestStrictExcludesDurationOverTwoSeconds()
    {
        var tracks = new[]
        {
            MakeTrack("1", "夜曲", "周杰伦", 226_000, filePath: @"D:\Music\studio.flac"),
            MakeTrack("2", "夜曲", "周杰伦", 228_001, filePath: @"D:\Music\alt.flac"),
            MakeTrack("3", "夜曲", "周杰伦", 295_000, filePath: @"D:\Music\live.flac"),
        };

        var strict = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.Strict);
        Assert(strict.GroupCount == 0, $"Expected 0 strict groups when duration diff > 2000ms, got {strict.GroupCount}");

        // Boundary check: exactly 2000ms MUST match.
        var boundaryTracks = new[]
        {
            MakeTrack("1", "夜曲", "周杰伦", 226_000, filePath: @"D:\Music\studio.flac"),
            MakeTrack("2", "夜曲", "周杰伦", 228_000, filePath: @"D:\Music\alt.flac"),
        };
        var boundary = DuplicateSongDetector.Detect(boundaryTracks, DuplicateMatchMode.Strict);
        Assert(boundary.GroupCount == 1, $"Expected 1 strict group at exact 2000ms boundary, got {boundary.GroupCount}");
    }

    private static void TestSameTitleIncludesDifferentArtistsAndSuffixes()
    {
        var tracks = new[]
        {
            MakeTrack("1", "稻香", "周杰伦", 223_000, filePath: @"D:\Music\1.flac"),
            MakeTrack("2", "稻香 (Hi-Res)", "Jay Chou", 225_500, filePath: @"D:\Music\2.flac"),
            MakeTrack("3", "稻香 [Live]", "周杰伦", 280_000, filePath: @"D:\Music\3.flac"),
        };

        var strict = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.Strict);
        Assert(strict.GroupCount == 0, $"Expected 0 strict groups, got {strict.GroupCount}");

        var loose = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.SameTitle);
        Assert(loose.GroupCount == 1, $"Expected 1 same-title group, got {loose.GroupCount}");
        Assert(loose.TotalDuplicateSongs == 3, $"Expected 3 songs in same-title group, got {loose.TotalDuplicateSongs}");
    }

    private static void TestHighDuplicateFlagging()
    {
        // Case A: identical file size + duration + format (different paths)
        var sameMeta = new[]
        {
            MakeTrack("1", "七里香", "周杰伦", 299_000, format: "FLAC", fileBytes: 35_123_456, filePath: @"D:\Music\A\qilixiang.flac"),
            MakeTrack("2", "七里香", "周杰伦", 299_000, format: "flac", fileBytes: 35_123_456, filePath: @"D:\Music\B\qilixiang.flac"),
            MakeTrack("3", "七里香", "周杰伦", 299_500, format: "MP3", fileBytes: 11_000_000, filePath: @"D:\Music\C\qilixiang.mp3"),
        };
        var resA = DuplicateSongDetector.Detect(sameMeta, DuplicateMatchMode.Strict);
        Assert(resA.GroupCount == 1, "Expected 1 group in Case A");
        Assert(resA.Groups[0].HasHighDuplicate, "Expected HasHighDuplicate=true in Case A");
        var highIds = resA.Groups[0].Items.Where(i => i.IsHighDuplicate).Select(i => i.Track.Id).OrderBy(x => x).ToList();
        Assert(highIds.SequenceEqual(new[] { "1", "2" }), "Expected only tracks 1 & 2 flagged as high duplicate");

        // Case B: identical path (slash normalization)
        var samePath = new[]
        {
            MakeTrack("s1", "花海", "周杰伦", 264_000, format: "FLAC", fileBytes: 0, filePath: "Music/Jay/Huahai.flac", source: "Navidrome", sourceKind: "SUBSONIC"),
            MakeTrack("s2", "花海", "周杰伦", 264_000, format: "FLAC", fileBytes: 0, filePath: @"Music\Jay\Huahai.flac", source: "Navidrome", sourceKind: "SUBSONIC"),
        };
        var resB = DuplicateSongDetector.Detect(samePath, DuplicateMatchMode.Strict);
        Assert(resB.GroupCount == 1 && resB.Groups[0].HasHighDuplicate, "Expected identical normalized path to flag high duplicate");
    }

    private static void TestCrossAccountDetection()
    {
        // Same normalized host (with/without trailing slash & case differences), two different accounts (#FamMusic vs #GuestUser)
        var tracks = new[]
        {
            MakeTrack("a1", "告白气球", "周杰伦", 215_000, format: "FLAC", samplingRate: 48000, bitDepth: 24, fileBytes: 52_000_000,
                filePath: "Hi-Res/Jay/gaobai.flac", source: "https://Music.Example.com/#FamMusic", sourceKind: "SUBSONIC"),
            MakeTrack("b1", "告白气球", "周杰伦", 215_500, format: "FLAC", samplingRate: 44100, bitDepth: 16, fileBytes: 28_000_000,
                filePath: "Lossless/Jay/gaobai.flac", source: "https://music.example.com#GuestUser", sourceKind: "SUBSONIC"),
            // Same account duplicate only -> must NOT be reported in CrossAccount mode
            MakeTrack("c1", "简单爱", "周杰伦", 270_000, filePath: "A/1.flac", source: "https://music.example.com#FamMusic", sourceKind: "SUBSONIC"),
            MakeTrack("c2", "简单爱", "周杰伦", 270_000, filePath: "B/1.flac", source: "https://music.example.com#FamMusic", sourceKind: "SUBSONIC"),
            // Different server host -> must NOT be grouped in CrossAccount mode
            MakeTrack("d1", "青花瓷", "周杰伦", 239_000, filePath: "1.flac", source: "https://server-a.example.com#FamMusic", sourceKind: "SUBSONIC"),
            MakeTrack("d2", "青花瓷", "周杰伦", 239_000, filePath: "2.flac", source: "https://server-b.example.com#GuestUser", sourceKind: "SUBSONIC"),
        };

        Assert(DuplicateSongDetector.HasMultipleAccountsOnSameServer(tracks), "Should detect multiple accounts on same server");
        Assert(DuplicateSongDetector.ExtractServerHostKey("https://Music.Example.com/#FamMusic") == "https://music.example.com", "Host key should strip #account and trailing slash");
        Assert(DuplicateSongDetector.ExtractAccountName("https://Music.Example.com/#FamMusic") == "FamMusic", "Account name should be extracted after #");

        var cross = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.CrossAccount);
        Assert(cross.GroupCount == 1, $"Expected 1 cross-account group, got {cross.GroupCount}");
        Assert(cross.Groups[0].DisplayTitle == "告白气球", $"Unexpected group title: {cross.Groups[0].DisplayTitle}");
        var accounts = cross.Groups[0].Items
            .Select(i => DuplicateSongDetector.ExtractAccountName(i.Track.Source))
            .OrderBy(x => x)
            .ToList();
        Assert(accounts.SequenceEqual(new[] { "FamMusic", "GuestUser" }), "Expected both FamMusic and GuestUser accounts in group");

        // Single-account server check
        var singleAccountOnly = new[]
        {
            MakeTrack("s1", "简单爱", "周杰伦", 270_000, filePath: "A/1.flac", source: "https://music.example.com#FamMusic", sourceKind: "SUBSONIC"),
            MakeTrack("s2", "简单爱", "周杰伦", 270_000, filePath: "B/1.flac", source: "https://music.example.com#FamMusic", sourceKind: "SUBSONIC"),
        };
        Assert(!DuplicateSongDetector.HasMultipleAccountsOnSameServer(singleAccountOnly), "Single account should return false");
        Assert(DuplicateSongDetector.Detect(singleAccountOnly, DuplicateMatchMode.CrossAccount).GroupCount == 0, "Single account should have 0 cross-account groups");
    }

    private static void TestPlainTextReport()
    {
        var tracks = new[]
        {
            MakeTrack("srv-101", "以父之名", "周杰伦", 342_000, format: "FLAC", samplingRate: 48000, bitDepth: 24, bitRate: 1620, fileBytes: 68_000_000, filePath: "Hi-Res/Jay/yifuzhiming.flac", source: "Navidrome", sourceKind: "SUBSONIC"),
            MakeTrack("srv-102", "以父之名", "周杰伦", 342_000, format: "FLAC", samplingRate: 48000, bitDepth: 24, bitRate: 1620, fileBytes: 68_000_000, filePath: "Backup/Jay/yifuzhiming.flac", source: "Navidrome", sourceKind: "SUBSONIC"),
        };
        var res = DuplicateSongDetector.Detect(tracks, DuplicateMatchMode.Strict);
        var report = DuplicateSongDetector.BuildPlainTextReport(res, "Music servers", "Strict duplicates", "High duplicate");
        Assert(report.Contains("Groups: 1 | Songs: 2"), "Report should contain group/song counts");
        Assert(report.Contains("Hi-Res"), "Report should contain quality badge");
        Assert(report.Contains("srv-101") && report.Contains("srv-102"), "Report should contain server IDs");
        Assert(report.Contains("[High duplicate]"), "Report should contain high duplicate tag");
    }

    private static void TestQualityFilterCountsFullCollection()
    {
        var tracks = new List<TrackDto>();
        for (var i = 0; i < 180; i++)
            tracks.Add(MakeTrack($"m-{i}", $"Master {i}", "A", 200_000, format: "FLAC", samplingRate: 192000, bitDepth: 24));
        for (var i = 0; i < 40; i++)
            tracks.Add(MakeTrack($"sp-{i}", $"Spatial {i}", "A", 200_000, format: "EAC3", samplingRate: 48000, bitDepth: 16));
        for (var i = 0; i < 120; i++)
            tracks.Add(MakeTrack($"hr-{i}", $"HiRes {i}", "A", 200_000, format: "FLAC", samplingRate: 96000, bitDepth: 24));
        for (var i = 0; i < 150; i++)
            tracks.Add(MakeTrack($"sq-{i}", $"SQ {i}", "A", 200_000, format: "FLAC", samplingRate: 44100, bitDepth: 16));
        for (var i = 0; i < 50; i++)
            tracks.Add(MakeTrack($"hq-{i}", $"HQ {i}", "A", 200_000, format: "MP3", samplingRate: 44100, bitDepth: 0, bitRate: 320));
        for (var i = 0; i < 28; i++)
            tracks.Add(MakeTrack($"st-{i}", $"Std {i}", "A", 200_000, format: "MP3", samplingRate: 44100, bitDepth: 0, bitRate: 128));

        Assert(tracks.Count == 568, $"Expected 568 total tracks, got {tracks.Count}");
        var counts = TrackFormatters.ComputeQualityTierCounts(tracks);
        Assert(counts.Count == 6, $"Expected 6 standard tiers without DSD, got {counts.Count}");
        Assert(counts.Sum(c => c.Count) == 568, $"Tier counts sum must equal 568, got {counts.Sum(c => c.Count)}");
        Assert(counts.First(c => c.TierKey == "master").Count == 180, "Master count mismatch");
        Assert(counts.First(c => c.TierKey == "spatial").Count == 40, "Spatial count mismatch");
        Assert(counts.First(c => c.TierKey == "hires").Count == 120, "Hi-Res count mismatch");
        Assert(counts.First(c => c.TierKey == "lossless").Count == 150, "SQ count mismatch");
        Assert(counts.First(c => c.TierKey == "hq").Count == 50, "HQ count mismatch");
        Assert(counts.First(c => c.TierKey == "standard").Count == 28, "Standard count mismatch");
    }

    private static void TestQualityFilterWithDsdAndMatching()
    {
        var dsdTrack = MakeTrack("d1", "DSD Track", "A", 200_000, format: "DSF", samplingRate: 2822400, bitDepth: 1, filePath: @"D:\Music\t.dsf");
        var flacTrack = MakeTrack("f1", "FLAC Track", "A", 200_000, format: "FLAC", samplingRate: 44100, bitDepth: 16);
        var tracks = new[] { dsdTrack, flacTrack };

        var counts = TrackFormatters.ComputeQualityTierCounts(tracks);
        Assert(counts.Count == 7, $"Expected 7 tiers when DSD exists, got {counts.Count}");
        Assert(counts.Any(c => c.TierKey == "dsd" && c.Count == 1), "Expected DSD tier with count 1");
        Assert(counts.Sum(c => c.Count) == tracks.Length, "Sum of tier counts must match total");

        Assert(TrackFormatters.MatchesQualityFilter(dsdTrack, ""), "Empty filter must match all");
        Assert(TrackFormatters.MatchesQualityFilter(dsdTrack, "dsd"), "DSD filter must match DSD track");
        Assert(!TrackFormatters.MatchesQualityFilter(flacTrack, "dsd"), "DSD filter must exclude FLAC track");
        Assert(TrackFormatters.MatchesQualityFilter(flacTrack, "lossless"), "Lossless filter must match 16/44.1 FLAC");
    }

    private static void TestAllWinUiResourceKeysExist()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        DirectoryInfo? winuiDir = null;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "winui");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "Aurora.WinUI.csproj")))
            {
                winuiDir = new DirectoryInfo(candidate);
                break;
            }
            dir = dir.Parent;
        }
        Assert(winuiDir is not null, "Could not locate apps/windows/winui directory from test base path");

        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        var xamlKeyRegex = new Regex(@"x:Key=""([^""]+)""", RegexOptions.Compiled);
        var csAssignRegex = new Regex(@"Resources\[""([^""]+)""\]\s*=", RegexOptions.Compiled);
        var csLookupRegex = new Regex(@"Application\.Current\.Resources\[""([^""]+)""\]", RegexOptions.Compiled);

        foreach (var file in winuiDir!.EnumerateFiles("*.xaml", SearchOption.AllDirectories))
        {
            if (file.FullName.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Contains("\\publish\\", StringComparison.OrdinalIgnoreCase)) continue;
            var content = File.ReadAllText(file.FullName);
            foreach (Match m in xamlKeyRegex.Matches(content)) definedKeys.Add(m.Groups[1].Value);
        }

        var missing = new List<string>();
        foreach (var file in winuiDir.EnumerateFiles("*.cs", SearchOption.AllDirectories))
        {
            if (file.FullName.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Contains("\\publish\\", StringComparison.OrdinalIgnoreCase)) continue;
            var content = File.ReadAllText(file.FullName);
            foreach (Match m in csAssignRegex.Matches(content)) definedKeys.Add(m.Groups[1].Value);
        }

        foreach (var file in winuiDir.EnumerateFiles("*.cs", SearchOption.AllDirectories))
        {
            if (file.FullName.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Contains("\\publish\\", StringComparison.OrdinalIgnoreCase)) continue;
            var content = File.ReadAllText(file.FullName);
            foreach (Match m in csLookupRegex.Matches(content))
            {
                var key = m.Groups[1].Value;
                if (!definedKeys.Contains(key))
                {
                    missing.Add($"{key} ({Path.GetRelativePath(winuiDir.FullName, file.FullName)})");
                }
            }
        }

        Assert(missing.Count == 0, "Missing Application.Current.Resources keys: " + string.Join(", ", missing));
    }

    private static void TestDesktopLyricsParitySlotAllocation()
    {
        var cues4 = new[]
        {
            new CueDto { At = 1000, Text = "L0" },
            new CueDto { At = 2000, Text = "L1" },
            new CueDto { At = 3000, Text = "L2" },
            new CueDto { At = 4000, Text = "L3" },
        };

        // Even index 0 -> Top active ("L0"), Bottom preview ("L1")
        var s0 = DesktopLyricsWindow.ResolveLineSlots(cues4, 0, singleLine: false, fallbackTitle: "Track A");
        Assert(s0.TopText == "L0" && s0.BottomText == "L1" && s0.ActiveSlot == DesktopLyricActiveSlot.Top,
            $"index 0 mismatch: {s0}");

        // Odd index 1 -> Bottom stays "L1" and becomes active, Top replaces "L0" with preview "L2"
        var s1 = DesktopLyricsWindow.ResolveLineSlots(cues4, 1, singleLine: false, fallbackTitle: "Track A");
        Assert(s1.BottomText == "L1" && s1.TopText == "L2" && s1.ActiveSlot == DesktopLyricActiveSlot.Bottom,
            $"index 1 mismatch: {s1}");

        // Even index 2 -> Top stays "L2" and becomes active, Bottom replaces "L1" with preview "L3"
        var s2 = DesktopLyricsWindow.ResolveLineSlots(cues4, 2, singleLine: false, fallbackTitle: "Track A");
        Assert(s2.TopText == "L2" && s2.BottomText == "L3" && s2.ActiveSlot == DesktopLyricActiveSlot.Top,
            $"index 2 mismatch: {s2}");

        // Odd last line (index 3 of 4) -> Bottom stays "L3" active, Top cleared
        var s3 = DesktopLyricsWindow.ResolveLineSlots(cues4, 3, singleLine: false, fallbackTitle: "Track A");
        Assert(s3.BottomText == "L3" && s3.TopText == "" && s3.ActiveSlot == DesktopLyricActiveSlot.Bottom,
            $"odd last line mismatch: {s3}");

        // Even last line (index 4 of 5) -> Top stays "L4" active, Bottom cleared
        var cues5 = new[]
        {
            new CueDto { At = 1000, Text = "L0" },
            new CueDto { At = 2000, Text = "L1" },
            new CueDto { At = 3000, Text = "L2" },
            new CueDto { At = 4000, Text = "L3" },
            new CueDto { At = 5000, Text = "L4" },
        };
        var s4 = DesktopLyricsWindow.ResolveLineSlots(cues5, 4, singleLine: false, fallbackTitle: "Track A");
        Assert(s4.TopText == "L4" && s4.BottomText == "" && s4.ActiveSlot == DesktopLyricActiveSlot.Top,
            $"even last line mismatch: {s4}");

        // Seek forward (0 -> 3) & seek backward (3 -> 0) land directly on target parity without stale lines
        var seekFwd = DesktopLyricsWindow.ResolveLineSlots(cues5, 3, singleLine: false, fallbackTitle: "Track A");
        Assert(seekFwd.BottomText == "L3" && seekFwd.TopText == "L4" && seekFwd.ActiveSlot == DesktopLyricActiveSlot.Bottom,
            $"seek forward mismatch: {seekFwd}");
        var seekBack = DesktopLyricsWindow.ResolveLineSlots(cues5, 0, singleLine: false, fallbackTitle: "Track A");
        Assert(seekBack.TopText == "L0" && seekBack.BottomText == "L1" && seekBack.ActiveSlot == DesktopLyricActiveSlot.Top,
            $"seek backward mismatch: {seekBack}");

        // Single-line mode keeps active line on Top and bottom always empty regardless of parity
        var singleOdd = DesktopLyricsWindow.ResolveLineSlots(cues4, 1, singleLine: true, fallbackTitle: "Track A");
        Assert(singleOdd.TopText == "L1" && singleOdd.BottomText == "" && singleOdd.ActiveSlot == DesktopLyricActiveSlot.Top,
            $"single-line odd mismatch: {singleOdd}");

        // Track switch / no lyrics clears opposite line completely
        var noLyrics = DesktopLyricsWindow.ResolveLineSlots(Array.Empty<CueDto>(), -1, singleLine: false, fallbackTitle: "Track B");
        Assert(noLyrics.TopText == "Track B" && noLyrics.BottomText == "" && noLyrics.ActiveSlot == DesktopLyricActiveSlot.Top,
            $"no-lyrics mismatch: {noLyrics}");
    }
}
