using System;
using System.Collections.Generic;
using System.Text.Json;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Settings;

public sealed class PlaybackSettingsDto
{
    public bool AutoNextOnError { get; init; }
    public int Bitrate { get; init; }
    public string Format { get; init; } = "opus";
    public bool PlaybackCache { get; init; }
    public int CacheLimitMb { get; init; }
    public int CacheRetentionHours { get; init; }
    public int ScrobblePercent { get; init; }
    public string StatsSource { get; init; } = "merged";
    public bool MergeVersions { get; init; }
    public string VersionPreference { get; init; } = "highest";
    public string LyricAlign { get; init; } = "LEFT";
    public bool AutoScroll { get; init; } = true;
    public bool LyricWaveAnimation { get; init; } = true;
    public bool OnlineLyrics { get; init; }
    public bool OnlineArtwork { get; init; }
    public int PlayerLyricFontSize { get; init; } = 20;
    public int PlayerLyricSpacing { get; init; } = 20;
    public int PlayerLyricSung { get; init; } = -1;
    public int PlayerLyricUnsung { get; init; } = -1;
    public bool PlayerLyricFollowCover { get; init; } = true;
    public bool OverlayLyricFollowCover { get; init; } = true;
    public string PlayerLyricStyle { get; init; } = "LUMINOUS";
    public int Sung { get; init; } = 0xFFFFFF;
    public int Unsung { get; init; } = 0xA8B6C8;
    public bool Overlay { get; init; }
    public int OverlayFontSize { get; init; } = 36;
    public string OverlayLyricsStyle { get; init; } = "TWO_LINES_STAGGERED";
    public float OverlayBackgroundOpacity { get; init; }
    public float OverlayTextOpacity { get; init; }
    public bool OverlayLocked { get; init; }
    public int OverlayX { get; init; }
    public int OverlayY { get; init; }
    public string DownloadDir { get; init; } = "";
    public string DownloadQuality { get; init; } = "highest";
    public bool AskDownloadQuality { get; init; } = true;
    public string CacheDirectory { get; init; } = "";
    public string EffectiveCacheDir { get; init; } = "";
    public long CacheUsedBytes { get; init; }
    public int CheckActiveSec { get; init; } = 3;
    public int CheckIdleSec { get; init; } = 30;
    public int CheckTraySec { get; init; } = 60;
    public string TitleAlign { get; init; } = "LEFT";
    public bool CloseToTray { get; init; } = true;
    public bool CrossfadeEnabled { get; init; }
    public double CrossfadeSeconds { get; init; } = 1.5;
    public bool GlobalCoverBackground { get; init; } = true;
    public string ActiveAudioEngine { get; init; } = "LIBMPV";
    public IReadOnlyList<LyricSourceDto> LyricSources { get; init; } = Array.Empty<LyricSourceDto>();
    public IReadOnlyList<CoverSourceDto> CoverSources { get; init; } = Array.Empty<CoverSourceDto>();
    public IReadOnlyList<RadioSourceDto> RadioSources { get; init; } = Array.Empty<RadioSourceDto>();
    public MpvSettingsDto Mpv { get; init; } = new();
    public IReadOnlyDictionary<string, string> Shortcuts { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> DefaultShortcuts { get; init; } = new Dictionary<string, string>();
    public string Error { get; init; } = "";

    public static PlaybackSettingsDto From(JsonElement root) => new()
    {
        AutoNextOnError = Bool(root, "autoNextOnError"),
        Bitrate = Int(root, "bitrate"),
        Format = Text(root, "format"),
        PlaybackCache = Bool(root, "playbackCache"),
        CacheLimitMb = Int(root, "cacheLimitMb"),
        CacheRetentionHours = Int(root, "cacheRetentionHours"),
        ScrobblePercent = Int(root, "scrobblePercent"),
        StatsSource = string.IsNullOrWhiteSpace(Text(root, "statsSource")) ? "merged" : Text(root, "statsSource"),
        MergeVersions = Bool(root, "mergeVersions"),
        VersionPreference = string.IsNullOrWhiteSpace(Text(root, "versionPreference")) ? "highest" : Text(root, "versionPreference"),
        LyricAlign = string.IsNullOrWhiteSpace(Text(root, "lyricAlign")) ? "LEFT" : Text(root, "lyricAlign"),
        AutoScroll = BoolOrDefault(root, "autoScroll", true),
        LyricWaveAnimation = BoolOrDefault(root, "lyricWaveAnimation", true),
        OnlineLyrics = Bool(root, "onlineLyrics"),
        OnlineArtwork = Bool(root, "onlineArtwork"),
        PlayerLyricFontSize = IntOrDefault(root, "playerLyricFontSize", 20),
        PlayerLyricSpacing = IntOrDefault(root, "playerLyricSpacing", 20),
        PlayerLyricSung = Int(root, "playerLyricSung"),
        PlayerLyricUnsung = Int(root, "playerLyricUnsung"),
        PlayerLyricFollowCover = BoolOrDefault(root, "playerLyricFollowCover", true),
        OverlayLyricFollowCover = BoolOrDefault(root, "overlayLyricFollowCover", true),
        PlayerLyricStyle = string.Equals(Text(root, "playerLyricStyle"), "DEFAULT", StringComparison.OrdinalIgnoreCase) ? "DEFAULT" : "LUMINOUS",
        Sung = Int(root, "sung"),
        Unsung = Int(root, "unsung"),
        Overlay = Bool(root, "overlay"),
        OverlayFontSize = IntOrDefault(root, "overlayFontSize", 36),
        OverlayLyricsStyle = string.IsNullOrWhiteSpace(Text(root, "overlayLyricsStyle")) ? "TWO_LINES_STAGGERED" : Text(root, "overlayLyricsStyle"),
        OverlayBackgroundOpacity = Float(root, "overlayBackgroundOpacity"),
        OverlayTextOpacity = Float(root, "overlayTextOpacity"),
        OverlayLocked = Bool(root, "overlayLocked"),
        OverlayX = Int(root, "overlayX"),
        OverlayY = Int(root, "overlayY"),
        DownloadDir = Text(root, "downloadDir"),
        DownloadQuality = NormalizeDownloadQuality(Text(root, "downloadQuality")),
        AskDownloadQuality = BoolOrDefault(root, "askDownloadQuality", true),
        CacheDirectory = Text(root, "cacheDirectory"),
        EffectiveCacheDir = Text(root, "effectiveCacheDir"),
        CacheUsedBytes = root.TryGetProperty("cacheUsedBytes", out var cb) && cb.TryGetInt64(out var cbv) ? cbv : 0L,
        CheckActiveSec = Int(root, "checkActiveSec"),
        CheckIdleSec = Int(root, "checkIdleSec"),
        CheckTraySec = Int(root, "checkTraySec"),
        TitleAlign = Text(root, "titleAlign"),
        CloseToTray = BoolOrDefault(root, "closeToTray", true),
        CrossfadeEnabled = Bool(root, "crossfadeEnabled"),
        CrossfadeSeconds = root.TryGetProperty("crossfadeSeconds", out var cf) && cf.ValueKind == JsonValueKind.Number && cf.TryGetDouble(out var cfv) ? cfv : 1.5,
        GlobalCoverBackground = BoolOrDefault(root, "globalCoverBackground", true),
        ActiveAudioEngine = Text(root, "activeAudioEngine"),
        LyricSources = ReadLyricSources(root),
        CoverSources = ReadCoverSources(root),
        RadioSources = ReadRadioSources(root),
        Mpv = MpvSettingsDto.From(root),
        Shortcuts = ReadDictionary(root, "shortcuts"),
        DefaultShortcuts = ReadDictionary(root, "defaultShortcuts"),
        Error = Text(root, "error"),
    };

    public static string NormalizeDownloadQuality(string? raw)
    {
        var q = (raw ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(q) || q is "highest" or "original" or "best" or "dsd") return "highest";
        if (q is "spatial" or "atmos" or "surround" or "dolby" or "eac3" or "臻品全景" or "臻品全景声") return "spatial";
        if (q is "master" or "mastertape" or "臻品母带") return "master";
        if (q is "hires" or "hi-res" or "hi_res" or "flac24bit" or "24bit") return "hires";
        if (q is "lossless" or "sq" or "flac" or "alac" or "wav") return "lossless";
        if (q is "standard" or "lossy" or "hq" or "320" or "320k" or "high" or "192" or "192k" or "128" or "128k" or "low" or "mp3") return "standard";
        return "highest";
    }

    private static string Text(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static bool Bool(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    private static bool BoolOrDefault(JsonElement e, string n, bool fallback) =>
        e.TryGetProperty(n, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.ValueKind == JsonValueKind.True
            : fallback;
    private static int Int(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : 0;
    private static int IntOrDefault(JsonElement e, string n, int fallback) =>
        e.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) && i > 0 ? i : fallback;
    private static IReadOnlyDictionary<string, string> ReadDictionary(JsonElement e, string n)
    {
        var result = new Dictionary<string, string>();
        if (e.TryGetProperty(n, out var value) && value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                result[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? ""
                    : property.Value.ToString();
            }
        }
        return result;
    }

    private static IReadOnlyList<LyricSourceDto> ReadLyricSources(JsonElement root)
    {
        var result = new List<LyricSourceDto>();
        if (!root.TryGetProperty("lyricSources", out var array) || array.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var element in array.EnumerateArray())
        {
            result.Add(new LyricSourceDto
            {
                Id = Text(element, "id"),
                Name = Text(element, "name"),
                Url = Text(element, "url"),
                Type = Text(element, "type"),
                Enabled = Bool(element, "enabled"),
                BuiltIn = Bool(element, "builtIn"),
                ApiKeyHeader = Text(element, "apiKeyHeader"),
                HasApiKey = Bool(element, "hasApiKey"),
            });
        }
        return result;
    }

    private static IReadOnlyList<CoverSourceDto> ReadCoverSources(JsonElement root)
    {
        var result = new List<CoverSourceDto>();
        if (!root.TryGetProperty("coverSources", out var array) || array.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var element in array.EnumerateArray())
        {
            result.Add(new CoverSourceDto
            {
                Id = Text(element, "id"),
                Name = Text(element, "name"),
                Url = Text(element, "url"),
                Type = string.IsNullOrWhiteSpace(Text(element, "type")) ? "GENERIC_JSON" : Text(element, "type"),
                Enabled = Bool(element, "enabled"),
                SecondaryUrl = Text(element, "secondaryUrl"),
                ApiKeyHeader = Text(element, "apiKeyHeader"),
                HasApiKey = Bool(element, "hasApiKey"),
            });
        }
        return result;
    }

    private static IReadOnlyList<RadioSourceDto> ReadRadioSources(JsonElement root)
    {
        var result = new List<RadioSourceDto>();
        if (!root.TryGetProperty("radioSources", out var array) || array.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var element in array.EnumerateArray())
        {
            result.Add(new RadioSourceDto
            {
                Id = Text(element, "id"),
                Name = Text(element, "name"),
                Url = Text(element, "url"),
                Type = string.IsNullOrWhiteSpace(Text(element, "type")) ? "RADIO_BROWSER_API" : Text(element, "type"),
                Enabled = Bool(element, "enabled"),
                Priority = Int(element, "priority"),
                StationCount = Int(element, "stationCount"),
            });
        }
        return result;
    }

    private static float Float(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.TryGetSingle(out var f) ? f : 0;
}

public sealed class MpvSettingsDto
{
    public string OutputMode { get; init; } = "shared";
    public string Device { get; init; } = "";
    public string SampleRate { get; init; } = "auto";
    public string AudioFormat { get; init; } = "auto";
    public string Buffer { get; init; } = "balanced";
    public bool Gapless { get; init; } = true;
    public bool EqEnabled { get; init; }
    public string EqPreset { get; init; } = "FLAT";
    public double[] EqBands { get; init; } = new double[10];

    public static MpvSettingsDto From(JsonElement root)
    {
        if (!root.TryGetProperty("mpv", out var mpv) || mpv.ValueKind != JsonValueKind.Object) return new();
        var bands = new double[10];
        if (mpv.TryGetProperty("eqBands", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var el in arr.EnumerateArray())
            {
                if (i >= 10) break;
                if (el.TryGetDouble(out var v) && !double.IsNaN(v) && !double.IsInfinity(v))
                {
                    bands[i] = Math.Clamp(v, -12.0, 12.0);
                }
                i++;
            }
        }
        return new MpvSettingsDto
        {
            OutputMode = Text(mpv, "outputMode"),
            Device = Text(mpv, "device"),
            SampleRate = Text(mpv, "sampleRate"),
            AudioFormat = Text(mpv, "audioFormat"),
            Buffer = Text(mpv, "buffer"),
            Gapless = Bool(mpv, "gapless"),
            EqEnabled = Bool(mpv, "eqEnabled"),
            EqPreset = string.IsNullOrWhiteSpace(Text(mpv, "eqPreset")) ? "FLAT" : Text(mpv, "eqPreset"),
            EqBands = bands,
        };
    }

    public static string NormalizeDownloadQuality(string? raw)
    {
        var q = (raw ?? "").Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(q) || q is "highest" or "original" or "best" or "dsd") return "highest";
        if (q is "spatial" or "atmos" or "surround" or "dolby" or "eac3" or "臻品全景" or "臻品全景声") return "spatial";
        if (q is "master" or "mastertape" or "臻品母带") return "master";
        if (q is "hires" or "hi-res" or "hi_res" or "flac24bit" or "24bit") return "hires";
        if (q is "lossless" or "sq" or "flac" or "alac" or "wav") return "lossless";
        if (q is "standard" or "lossy" or "hq" or "320" or "320k" or "high" or "192" or "192k" or "128" or "128k" or "low" or "mp3") return "standard";
        return "highest";
    }

    private static string Text(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static bool Bool(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    private static bool BoolOrDefault(JsonElement e, string n, bool fallback) =>
        e.TryGetProperty(n, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.ValueKind == JsonValueKind.True
            : fallback;
}

public sealed class LyricSourceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Type { get; set; } = "LRCLIB";
    public bool Enabled { get; set; } = true;
    public bool BuiltIn { get; set; }
    public string ApiKeyHeader { get; set; } = "";
    public bool HasApiKey { get; set; }
    /// <summary>
    /// Optional transient API key update: null = keep existing DPAPI key, "" = clear key, non-empty = store new key.
    /// </summary>
    public string? ApiKey { get; set; }
}

public sealed class CoverSourceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Type { get; set; } = "GENERIC_JSON";
    public bool Enabled { get; set; } = true;
    public string SecondaryUrl { get; set; } = "";
    public string ApiKeyHeader { get; set; } = "";
    public bool HasApiKey { get; set; }
    /// <summary>
    /// Optional transient API key update: null = keep existing DPAPI key, "" = clear key, non-empty = store new key.
    /// </summary>
    public string? ApiKey { get; set; }
}

public sealed class RadioSourceDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Type { get; set; } = "RADIO_BROWSER_API";
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
    public int StationCount { get; set; }
}

public sealed class UpdateCheckDto
{
    public string Kind { get; init; } = "";
    public string Version { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Page { get; init; } = "";
    public string Error { get; init; } = "";
    public string AssetUrl { get; init; } = "";
    public string AssetName { get; init; } = "";
    public string AssetSha256 { get; init; } = "";
    public long AssetBytes { get; init; }
    public string Route { get; init; } = "";
}
public sealed class AudioDeviceDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed class AudioDevicesDto
{
    public IReadOnlyList<AudioDeviceDto> Mpv { get; init; } = Array.Empty<AudioDeviceDto>();

    public static AudioDevicesDto From(JsonElement root) => new()
    {
        Mpv = ReadDevices(root, "mpv"),
    };

    private static IReadOnlyList<AudioDeviceDto> ReadDevices(JsonElement root, string name)
    {
        var result = new List<AudioDeviceDto>();
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in array.EnumerateArray())
        {
            result.Add(new AudioDeviceDto
            {
                Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                Name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
            });
        }
        return result;
    }

}
public sealed class DeviceAuthStartDto
{
    public string Code { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string Invite { get; init; } = "";
}

public sealed class PendingPairingDto
{
    public string Sas { get; init; } = "";
    public string Source { get; init; } = "";
    public bool RequiresPassword { get; init; }
    public IReadOnlyList<string> Accounts { get; init; } = Array.Empty<string>();
}

public sealed class LostSongDto
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
}

public sealed class LostSongsDto
{
    public IReadOnlyList<LostSongDto> Missing { get; init; } = Array.Empty<LostSongDto>();
    public IReadOnlyList<LostSongDto> Inaccessible { get; init; } = Array.Empty<LostSongDto>();

    public static LostSongsDto From(JsonElement root) => new()
    {
        Missing = Read(root, "missing"),
        Inaccessible = Read(root, "inaccessible"),
    };

    private static IReadOnlyList<LostSongDto> Read(JsonElement root, string name)
    {
        var result = new List<LostSongDto>();
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) return result;
        foreach (var item in array.EnumerateArray())
        {
            result.Add(new LostSongDto
            {
                Key = item.TryGetProperty("key", out var key) ? key.GetString() ?? "" : "",
                Title = item.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "",
                Artist = item.TryGetProperty("artist", out var artist) ? artist.GetString() ?? "" : "",
            });
        }
        return result;
    }
}
public sealed class UploadTaskDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Status { get; init; } = "";
    public long Sent { get; init; }
    public long Size { get; init; }
    public double Speed { get; init; }
    public string Error { get; init; } = "";
    public string ServerLabel { get; init; } = "";
    public string AccountLabel { get; init; } = "";
    public string RemoteDir { get; init; } = "";
    public string Kind { get; init; } = "";
    public string RouteLabel { get; init; } = "";
}
public sealed class UploadConfigDto
{
    public string Kind { get; init; } = "webdav";
    public string Url { get; init; } = "";
    public string LanUrl { get; init; } = "";
    public string WanUrl { get; init; } = "";
    public string LanHost { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string Share { get; init; } = "";
    public string Domain { get; init; } = "";
    public string User { get; init; } = "";
    public string BasePath { get; init; } = "/";
    public bool HasPassword { get; init; }
    public bool Configured { get; init; }
}
public sealed class UploadConfigTestDto
{
    public bool Ok { get; init; }
    public string RouteLabel { get; init; } = "";
    public string Endpoint { get; init; } = "";
    public string Warning { get; init; } = "";
    public string Error { get; init; } = "";
}
public sealed class OpenSubsonicExtensionDto
{
    public string Name { get; init; } = "";
    public IReadOnlyList<int> Versions { get; init; } = Array.Empty<int>();
    public string VersionsText
    {
        get
        {
            if (Versions.Count == 0) return "";
            var parts = new string[Versions.Count];
            for (var i = 0; i < Versions.Count; i++) parts[i] = $"v{Versions[i]}";
            return string.Join(", ", parts);
        }
    }
}

public sealed class ServerDetailsDto
{
    public string Key { get; init; } = "";
    public string Address { get; init; } = "";
    public string PublicAddress { get; init; } = "";
    public string User { get; init; } = "";
    public string Protocol { get; init; } = "";
    public string ServerType { get; init; } = "";
    public string ServerVersion { get; init; } = "";
    public string ApiVersion { get; init; } = "";
    public bool OpenSubsonic { get; init; }
    public IReadOnlyList<OpenSubsonicExtensionDto> OpenSubsonicExtensions { get; init; } = Array.Empty<OpenSubsonicExtensionDto>();
    public string Note { get; init; } = "";
    public string Status { get; init; } = "";
    public string Error { get; init; } = "";
    public long LatencyMs { get; init; } = -1;
    public int SongCount { get; init; }
    public int AlbumCount { get; init; }
}

public sealed class ArtistInfoDto
{
    public string Biography { get; init; } = "";
    public string ImageUrl { get; init; } = "";
    public string MediumImageUrl { get; init; } = "";
    public string LargeImageUrl { get; init; } = "";
    public IReadOnlyList<string> SimilarArtists { get; init; } = Array.Empty<string>();
}
