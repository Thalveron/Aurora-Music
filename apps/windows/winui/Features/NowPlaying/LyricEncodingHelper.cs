using System;
using System.IO;
using System.Text;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>
/// Strict client-side lyric encoding detector & non-destructive UTF-8 (no BOM) converter
/// for pre-upload validation. Never modifies the user's original local file.
/// </summary>
public static class LyricEncodingHelper
{
    public sealed record InspectionResult(
        string Path,
        string FileName,
        bool IsUtf8,
        string DetectedEncodingName,
        Encoding DetectedEncoding,
        int BomLength);

    public static bool IsLyricFile(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return ext.Equals(".lrc", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".srt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".vtt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);
    }

    public static InspectionResult Inspect(string path)
    {
        var fileName = System.IO.Path.GetFileName(path);
        byte[] bytes;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 4 * 1024 * 1024) throw new InvalidDataException("Lyric file too large");
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        catch
        {
            return new InspectionResult(path, fileName, true, "UTF-8", new UTF8Encoding(false), 0);
        }

        if (bytes.Length == 0)
            return new InspectionResult(path, fileName, true, "UTF-8", new UTF8Encoding(false), 0);

        // 1. BOM checks
        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return new InspectionResult(path, fileName, false, "UTF-32 BE", Encoding.GetEncoding(12001), 4);
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            return new InspectionResult(path, fileName, false, "UTF-32 LE", Encoding.UTF32, 4);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            // UTF-8 BOM: strictly validate payload; still flag so user can normalize to clean UTF-8 without BOM if desired,
            // or treat valid UTF-8 BOM as UTF-8? Wait: Navidrome & players handle UTF-8 BOM fine, but checking strict UTF-8
            // ensures no corrupt bytes. Let's check strict UTF-8 on payload:
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            try
            {
                _ = strictUtf8.GetString(bytes, 3, bytes.Length - 3);
                return new InspectionResult(path, fileName, true, "UTF-8 (BOM)", strictUtf8, 3);
            }
            catch { }
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return new InspectionResult(path, fileName, false, "UTF-16 LE", Encoding.Unicode, 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return new InspectionResult(path, fileName, false, "UTF-16 BE", Encoding.BigEndianUnicode, 2);

        // 2. Strict UTF-8 (throws on any invalid byte sequence — never swallows GBK as U+FFFD)
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            _ = strictUtf8.GetString(bytes);
            return new InspectionResult(path, fileName, true, "UTF-8", strictUtf8, 0);
        }
        catch (DecoderFallbackException)
        {
            // Not valid UTF-8 — probe legacy East Asian & Western codepages.
        }

        // 3. Heuristic scored detection across GB18030 (GBK/GB2312), Big5, Shift_JIS, EUC-KR, Windows-1252
        var candidates = new (string Name, int CodePage, int TieBonus)[]
        {
            ("GB18030 / GBK", 54936, 40),
            ("Big5", 950, 20),
            ("Shift_JIS", 932, 15),
            ("EUC-KR", 51949, 15),
            ("Windows-1252", 1252, 0),
        };

        string bestName = "GB18030 / GBK";
        Encoding bestEnc = SafeGetEncoding(54936, Encoding.Latin1);
        double bestScore = double.NegativeInfinity;

        foreach (var (name, cp, bonus) in candidates)
        {
            Encoding enc;
            try
            {
                enc = Encoding.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            }
            catch
            {
                continue;
            }
            try
            {
                var decoded = enc.GetString(bytes);
                var score = ScoreDecodedText(decoded, cp) + bonus;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestName = name;
                    bestEnc = enc;
                }
            }
            catch (DecoderFallbackException)
            {
                // Invalid sequence for this codepage
            }
        }

        return new InspectionResult(path, fileName, false, bestName, bestEnc, 0);
    }

    private static Encoding SafeGetEncoding(int codePage, Encoding fallback)
    {
        try { return Encoding.GetEncoding(codePage); }
        catch { return fallback; }
    }

    private static double ScoreDecodedText(string text, int cp)
    {
        int cjk = 0, kana = 0, hangul = 0, ascii = 0, bad = 0, puaOrWeird = 0;
        foreach (var ch in text)
        {
            if (ch == '\uFFFD') { bad += 5; continue; }
            if (ch < 0x80)
            {
                if (ch < 0x20 && ch != '\n' && ch != '\r' && ch != '\t') bad += 3;
                else ascii++;
            }
            else if (ch >= 0x4E00 && ch <= 0x9FFF) cjk++;
            else if ((ch >= 0x3040 && ch <= 0x30FF)) kana++;
            else if ((ch >= 0xAC00 && ch <= 0xD7AF)) hangul++;
            else if (ch >= 0x3000 && ch <= 0x303F || ch >= 0xFF00 && ch <= 0xFFEF) cjk++;
            else if (ch >= 0xE000 && ch <= 0xF8FF) puaOrWeird++;
            else if (ch >= 0x80 && ch <= 0x9F) bad += 4;
        }
        double score = ascii * 0.2 + cjk * 3.0 + kana * 4.0 + hangul * 4.0 - bad * 12.0 - puaOrWeird * 6.0;
        if (cp == 932 && kana > 2) score += 80;
        if (cp == 51949 && hangul > 2) score += 80;
        return score;
    }
}
