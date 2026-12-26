using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Shell;
using AuroraWinUI.Features.Together;

namespace AuroraWinUI.Core;

public sealed class TrackVersionInfo
{
    public string Key { get; init; } = "";
    public string Tier { get; init; } = "";
    public string Format { get; init; } = "";
    public int SamplingRate { get; init; }
    public int BitDepth { get; init; }
    public int ChannelCount { get; init; }
    public int BitRate { get; init; }
    public long FileBytes { get; init; }
    public string FilePath { get; init; } = "";
    public string Disambiguator { get; init; } = "";
    public bool NeedsDisambiguator { get; init; }
    public string Source { get; init; } = "";
    public bool Current { get; init; }
}

public sealed class TrackInfo
{
    public string Id { get; init; } = "";
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string ArtistId { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public long DurationMs { get; init; }
    public string Source { get; init; } = "";
    public string SourceKind { get; init; } = "";
    public string PluginId { get; init; } = "";
    public string PluginName { get; init; } = "";
    public string Format { get; init; } = "";
    public string Tier { get; init; } = "";
    public int SamplingRate { get; init; }
    public int BitDepth { get; init; }
    public int ChannelCount { get; init; }
    public int BitRate { get; init; }
    public long FileBytes { get; init; }
    public string FilePath { get; init; } = "";
    public bool IsFavorite { get; set; }
    public int UserRating { get; set; }
    public bool CanRate { get; init; }
    public IReadOnlyList<TrackVersionInfo> Versions { get; init; } = Array.Empty<TrackVersionInfo>();
}

public sealed class QueueItem
{
    public int Index { get; init; }
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string ArtistId { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public long DurationMs { get; init; }
}

public sealed class AccountInfo
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Label { get; init; } = "";
    public string Address { get; init; } = "";
    public string PublicAddress { get; init; } = "";
    public string User { get; init; } = "";
    public string Protocol { get; init; } = "";
    public string ServerType { get; init; } = "";
    public string ServerVersion { get; init; } = "";
    public string ApiVersion { get; init; } = "";
    public bool OpenSubsonic { get; init; }
    public string Note { get; init; } = "";
    public bool Enabled { get; init; }
    public string Status { get; init; } = "CONNECTING";
    public string Error { get; init; } = "";
    public int SongCount { get; init; }
    public int AlbumCount { get; init; }
    public bool Scanning { get; init; }
}

public sealed class PlaylistInfo
{
    public string Name { get; init; } = "";
    public int Count { get; init; }
    public bool IsPublic { get; init; }
    public IReadOnlyList<string> CoverKeys { get; init; } = Array.Empty<string>();
}

/// <summary>One catalogue row returned by the tracks request.</summary>
public sealed class TrackDto
{
    public string Id { get; init; } = "";
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string ArtistId { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public long DurationMs { get; init; }
    public string Source { get; init; } = "";
    public string SourceKind { get; init; } = "";
    public string PluginId { get; init; } = "";
    public string PluginName { get; init; } = "";
    public string MergedSources { get; init; } = "";
    public string CoverId { get; init; } = "";
    public string Format { get; init; } = "";
    public string Tier { get; init; } = "";
    public int SamplingRate { get; init; }
    public int BitDepth { get; init; }
    public int ChannelCount { get; init; }
    public int BitRate { get; init; }
    public long FileBytes { get; init; }
    public string FilePath { get; init; } = "";
    public int PlayCount { get; init; }
    public bool PlayCountServer { get; init; }
    public bool IsFavorite { get; set; }
    public int UserRating { get; set; }
    public bool CanRate { get; init; }
    public long PlayedAt { get; init; }
    public string UnavailableReason { get; init; } = "";

    public bool IsUnavailable => !string.IsNullOrEmpty(UnavailableReason);

    public bool IsPlugin =>
        string.Equals(SourceKind, "PLUGIN", StringComparison.OrdinalIgnoreCase)
        || Source.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase);

    public bool IsRadio =>
        !IsPlugin && (
            string.Equals(SourceKind, "RADIO", StringComparison.OrdinalIgnoreCase)
            || Source is "radio" or "radio-browser" or "server-radio" or "podcast" or "Radio");

    public bool IsLocal =>
        !IsPlugin && !IsRadio && (
            string.Equals(SourceKind, "LOCAL", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(Source));

    public bool IsServer => !IsLocal && !IsPlugin && !IsRadio;

    public static TrackDto From(JsonElement element) => new()
    {
        Id = Text(element, "id"),
        Key = Text(element, "key"),
        Title = Text(element, "title"),
        Artist = Text(element, "artist"),
        ArtistId = Text(element, "artistId"),
        Album = Text(element, "album"),
        AlbumArtist = Text(element, "albumArtist"),
        DurationMs = Long(element, "durationMs"),
        Source = Text(element, "source"),
        SourceKind = Text(element, "sourceKind"),
        PluginId = Text(element, "pluginId"),
        PluginName = Text(element, "pluginName"),
        MergedSources = Text(element, "mergedSources"),
        CoverId = Text(element, "coverId"),
        Format = Text(element, "format"),
        Tier = Text(element, "tier"),
        SamplingRate = Int(element, "samplingRate"),
        BitDepth = Int(element, "bitDepth"),
        ChannelCount = Int(element, "channelCount"),
        BitRate = Int(element, "bitRate"),
        FileBytes = Long(element, "fileBytes"),
        FilePath = Text(element, "filePath"),
        PlayCount = Int(element, "playCount"),
        PlayCountServer = Bool(element, "playCountServer"),
        IsFavorite = Bool(element, "favorite"),
        UserRating = Math.Clamp(Int(element, "userRating"), 0, 5),
        CanRate = Bool(element, "canRate"),
        PlayedAt = Long(element, "playedAt"),
        UnavailableReason = Text(element, "unavailableReason"),
    };

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    internal static IReadOnlyList<TrackVersionInfo> ReadVersions(JsonElement trackElement)
    {
        if (!trackElement.TryGetProperty("versions", out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<TrackVersionInfo>();
        }
        var list = new List<TrackVersionInfo>();
        foreach (var v in arr.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Object) continue;
            list.Add(new TrackVersionInfo
            {
                Key = Text(v, "key"),
                Tier = Text(v, "tier"),
                Format = Text(v, "format"),
                SamplingRate = Int(v, "samplingRate"),
                BitDepth = Int(v, "bitDepth"),
                ChannelCount = Int(v, "channelCount"),
                BitRate = Int(v, "bitRate"),
                FileBytes = Long(v, "fileBytes"),
                FilePath = Text(v, "filePath"),
                Disambiguator = Text(v, "disambiguator"),
                NeedsDisambiguator = Bool(v, "needsDisambiguator"),
                Source = Text(v, "source"),
                Current = Bool(v, "current"),
            });
        }
        return list;
    }
}

public sealed class TopSongStatDto
{
    public required TrackDto Track { get; init; }
    public int PeriodPlays { get; init; }
    public long PeriodDurationMs { get; init; }
}

public sealed class TopArtistStatDto
{
    public string Name { get; init; } = "";
    public int Plays { get; init; }
    public long DurationMs { get; init; }
    public int TrackCount { get; init; }
    public string CoverKey { get; init; } = "";
}

public sealed class ListeningStatsDto
{
    public string Period { get; init; } = "all";
    public string StatsSource { get; init; } = "merged";
    public int TotalPlays { get; init; }
    public long TotalDurationMs { get; init; }
    public int UniqueTracks { get; init; }
    public int UniqueArtists { get; init; }
    public IReadOnlyList<TopSongStatDto> TopSongs { get; init; } = Array.Empty<TopSongStatDto>();
    public IReadOnlyList<TopArtistStatDto> TopArtists { get; init; } = Array.Empty<TopArtistStatDto>();
}

public sealed class OfflineItemDto
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string ArtistId { get; init; } = "";
    public string Album { get; init; } = "";
    public string Kind { get; init; } = "cache";
    public string SourceKind { get; init; } = "SERVER";
    public string PluginName { get; init; } = "";
    public string Format { get; init; } = "";
    public string Tier { get; init; } = "";
    public int SamplingRate { get; init; }
    public int BitDepth { get; init; }
    public int ChannelCount { get; init; }
    public int BitRate { get; init; }
    public bool IsRaw { get; init; }
    public bool IsOrphan { get; init; }
    public long SizeBytes { get; init; }
    public long ModifiedAt { get; init; }
    public string FilePath { get; init; } = "";
    public string TrackKey { get; init; } = "";
    public bool Playing { get; init; }
}

public sealed class OfflineSummaryDto
{
    public long TotalBytes { get; init; }
    public long AudioCacheBytes { get; init; }
    public long ArtworkCacheBytes { get; init; }
    public long DownloadBytes { get; init; }
    public int ItemCount { get; init; }
    public int OrphanCount { get; init; }
    public long OrphanBytes { get; init; }
    public string AudioCacheDir { get; init; } = "";
    public string DownloadDir { get; init; } = "";
    public IReadOnlyList<OfflineItemDto> Items { get; init; } = Array.Empty<OfflineItemDto>();
}

public sealed class DownloadProgressDto
{
    public int Req { get; init; }
    public int Index { get; init; }
    public int Total { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public long DownloadedBytes { get; init; }
    public long TotalBytes { get; init; } = -1L;
    public int Percent { get; init; }
}

public sealed class DownloadBatchResult
{
    public int Downloaded { get; init; }
    public int LyricsSaved { get; init; }
    public int Skipped { get; init; }
    public int Failed { get; init; }
    public string Directory { get; init; } = "";
    public string SavedPath { get; init; } = "";
    public string Error { get; init; } = "";
    public string ErrorCode { get; init; } = "";
}

public sealed class NowPlayingEntryDto
{
    public string Account { get; init; } = "";
    public string ServerName { get; init; } = "";
    public string PlayerName { get; init; } = "";
    public string Username { get; init; } = "";
    public int MinutesAgo { get; init; }
    public TrackDto Track { get; init; } = new();
    public string DismissKey => $"{Account}|{PlayerName}|{Track.Id}";
}

public sealed class TrackPage
{
    public IReadOnlyList<TrackDto> Tracks { get; init; } = Array.Empty<TrackDto>();
    public int Total { get; init; }
}

public sealed class WordDto
{
    public long At { get; init; }
    public string Text { get; init; } = "";
}

public sealed class CueDto
{
    public long At { get; init; }
    public string Text { get; init; } = "";
    public IReadOnlyList<WordDto> Words { get; init; } = Array.Empty<WordDto>();
}

public sealed class HomeData
{
    public int Connected { get; init; }
    public int Songs { get; init; }
    public int Albums { get; init; }
    public int Playlists { get; init; }
    public IReadOnlyList<string> Hidden { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, int> AlbumTrackCounts { get; init; } =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, IReadOnlyList<TrackDto>> Sections { get; init; } =
        new Dictionary<string, IReadOnlyList<TrackDto>>();
}

public sealed class JellyfinQuickConnectDto
{
    public string Code { get; init; } = "";
    public string Secret { get; init; } = "";
    public string WebUrl { get; init; } = "";
}

public sealed class PlexAuthStartDto
{
    public string Id { get; init; } = "";
    public string Code { get; init; } = "";
    public string Link { get; init; } = "";
}

public sealed class PlexAuthPollDto
{
    public string Token { get; init; } = "";
    public string Address { get; init; } = "";
    public string PublicAddress { get; init; } = "";
    public string Name { get; init; } = "";
    public bool ServerFound { get; init; }
}

public sealed class LanguageOption
{
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public string Code { get; init; } = "";
}

public sealed class LocalizationPayload
{
    public string Language { get; init; } = "CHINESE";
    public bool AutoUpdateCheck { get; init; }
    public IReadOnlyList<LanguageOption> Languages { get; init; } = Array.Empty<LanguageOption>();
    public IReadOnlyDictionary<string, string> Values { get; init; } =
        new Dictionary<string, string>();
}

public sealed class BackendState
{
    public bool TrackOnlineLyrics { get; init; }
    public bool CanMatchLyrics { get; init; }
    public bool Playing { get; init; }
    public bool VersionSwitch { get; init; }
    public bool StopAfterCurrent { get; init; }
    public int StopAfterCurrentSeq { get; init; }
    public long Position { get; init; }
    public long Length { get; init; }
    public int Volume { get; init; }
    public bool Shuffle { get; init; }
    public string Loop { get; init; } = "OFF";
    public int QueueIndex { get; init; }
    public int QueueOffset { get; init; }
    public int QueueCount { get; init; }
    public int LibraryCount { get; init; }
    public int RemoteCount { get; init; }
    public int ServerPlaylistsCount { get; init; }
    public bool Scanning { get; init; }
    public int FavoritesCount { get; init; }
    public int LibraryRevision { get; init; }
    public int HistoryRevision { get; init; }
    public IReadOnlyList<PlaylistInfo> Playlists { get; init; } = Array.Empty<PlaylistInfo>();
    public IReadOnlyList<string> Folders { get; init; } = Array.Empty<string>();
    public int LocalSongCount { get; init; }
    public IReadOnlyDictionary<string, int> FolderSongCounts { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    public string Version { get; init; } = "";
    public string Message { get; init; } = "";
    public int MessageId { get; init; }
    public string Appearance { get; init; } = "DARK";
    public string Language { get; init; } = "CHINESE";
    public bool AutoUpdateCheck { get; init; }
    public string HoverColor { get; init; } = "";
    public string SelectionColor { get; init; } = "";
    public string HoverColorHex { get; init; } = "";
    public string SelectionColorHex { get; init; } = "";
    public float BackgroundDim { get; init; }
    public float BackgroundBlur { get; init; }
    public string DisplayName { get; init; } = "";
    public IReadOnlyList<string> HiddenPages { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> NavOrder { get; init; } = Array.Empty<string>();
    public string NavOrderText { get; init; } = "";
    public IReadOnlyList<string> HiddenHome { get; init; } = Array.Empty<string>();
    public string SidebarIconStyle { get; init; } = "COLORED";
    public string HiddenPagesText { get; init; } = "";
    public string HiddenHomeText { get; init; } = "";
    public string ThemeFamily { get; init; } = "CLASSIC";
    public string Style { get; init; } = "OCEAN";
    public string AccentColorHex { get; init; } = "";
    public string BackgroundMode { get; init; } = "PLAIN";
    public string BackgroundUrl { get; init; } = "";
    public string BackgroundFile { get; init; } = "";
    public string BackgroundVideoUrl { get; init; } = "";
    public string BackgroundVideoFile { get; init; } = "";
    public string CoverPath { get; init; } = "";
    public int CoverRevision { get; init; }
    public TrackInfo? Track { get; init; }
    public IReadOnlyList<QueueItem> Queue { get; init; } = Array.Empty<QueueItem>();
    public IReadOnlyList<AccountInfo> Accounts { get; init; } = Array.Empty<AccountInfo>();

    public static BackendState FromJson(JsonElement root)
    {
        var track = root.TryGetProperty("track", out var trackElement) && trackElement.ValueKind == JsonValueKind.Object
            ? new TrackInfo
            {
                Id = Text(trackElement, "id"),
                Key = Text(trackElement, "key"),
                Title = Text(trackElement, "title"),
                Artist = Text(trackElement, "artist"),
                ArtistId = Text(trackElement, "artistId"),
                Album = Text(trackElement, "album"),
                AlbumArtist = Text(trackElement, "albumArtist"),
                DurationMs = Long(trackElement, "durationMs"),
                Source = Text(trackElement, "source"),
                SourceKind = Text(trackElement, "sourceKind"),
                PluginId = Text(trackElement, "pluginId"),
                PluginName = Text(trackElement, "pluginName"),
                Format = Text(trackElement, "format"),
                Tier = Text(trackElement, "tier"),
                SamplingRate = Int(trackElement, "samplingRate"),
                BitDepth = Int(trackElement, "bitDepth"),
                ChannelCount = Int(trackElement, "channelCount"),
                BitRate = Int(trackElement, "bitRate"),
                FileBytes = Long(trackElement, "fileBytes"),
                FilePath = Text(trackElement, "filePath"),
                IsFavorite = Bool(trackElement, "favorite"),
                UserRating = Math.Clamp(Int(trackElement, "userRating"), 0, 5),
                CanRate = Bool(trackElement, "canRate"),
                Versions = TrackDto.ReadVersions(trackElement),
            }
            : null;

        var queueOffset = Int(root, "queueOffset");
        var queue = new List<QueueItem>();
        if (root.TryGetProperty("queue", out var queueElement) && queueElement.ValueKind == JsonValueKind.Array)
        {
            var seqIndex = 0;
            foreach (var item in queueElement.EnumerateArray())
            {
                var absIndex = item.TryGetProperty("index", out var idxProp) && idxProp.TryGetInt32(out var parsedIdx)
                    ? parsedIdx
                    : queueOffset + seqIndex;
                queue.Add(new QueueItem
                {
                    Index = absIndex,
                    Key = Text(item, "key"),
                    Title = Text(item, "title"),
                    Artist = Text(item, "artist"),
                    Album = Text(item, "album"),
                    DurationMs = Long(item, "durationMs"),
                });
                seqIndex++;
            }
        }

        var accounts = new List<AccountInfo>();
        if (root.TryGetProperty("accounts", out var accountsElement) && accountsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in accountsElement.EnumerateArray())
            {
                accounts.Add(new AccountInfo
                {
                    Key = Text(item, "key"),
                    Name = Text(item, "name"),
                    DisplayName = Text(item, "displayName"),
                    Label = Text(item, "label"),
                    Address = Text(item, "address"),
                    PublicAddress = Text(item, "publicAddress"),
                    User = Text(item, "user"),
                    Protocol = Text(item, "protocol"),
                    ServerType = Text(item, "serverType"),
                    ServerVersion = Text(item, "serverVersion"),
                    ApiVersion = Text(item, "apiVersion"),
                    OpenSubsonic = Bool(item, "openSubsonic"),
                    Note = Text(item, "note"),
                    Enabled = Bool(item, "enabled"),
                    Status = Text(item, "status"),
                    Error = Text(item, "error"),
                    SongCount = Int(item, "songCount"),
                    AlbumCount = Int(item, "albumCount"),
                    Scanning = Bool(item, "scanning"),
                });
            }
        }

        var playlists = new List<PlaylistInfo>();
        if (root.TryGetProperty("playlists", out var playlistsElement) && playlistsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in playlistsElement.EnumerateArray())
            {
                playlists.Add(new PlaylistInfo
                {
                    Name = Text(item, "name"),
                    Count = Int(item, "count"),
                    IsPublic = Bool(item, "public"),
                    CoverKeys = Strings(item, "coverKeys"),
                });
            }
        }
        var folders = new List<string>();
        if (root.TryGetProperty("folders", out var foldersElement) && foldersElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in foldersElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) folders.Add(item.GetString() ?? "");
            }
        }
        var folderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("folderSongCounts", out var countsElement) && countsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in countsElement.EnumerateObject())
            {
                if (prop.Value.TryGetInt32(out var countVal)) folderCounts[prop.Name] = countVal;
            }
        }

        return new BackendState
        {
            Playing = Bool(root, "playing"),
            StopAfterCurrent = Bool(root, "stopAfterCurrent"),
            StopAfterCurrentSeq = Int(root, "stopAfterCurrentSeq"),
            Position = Long(root, "position"),
            Length = Long(root, "length"),
            Volume = Int(root, "volume"),
            Shuffle = Bool(root, "shuffle"),
            TrackOnlineLyrics = Bool(root, "trackOnlineLyrics"),
            CanMatchLyrics = Bool(root, "canMatchLyrics"),
            VersionSwitch = Bool(root, "versionSwitch"),
            Loop = Text(root, "loop"),
            QueueIndex = Int(root, "queueIndex"),
            QueueOffset = queueOffset,
            QueueCount = Int(root, "queueCount"),
            LibraryCount = Int(root, "libraryCount"),
            RemoteCount = Int(root, "remoteCount"),
            ServerPlaylistsCount = Int(root, "serverPlaylistsCount"),
            Scanning = Bool(root, "scanning"),
            FavoritesCount = Int(root, "favoritesCount"),
            LibraryRevision = Int(root, "libraryRevision"),
            HistoryRevision = Int(root, "historyRevision"),
            Playlists = playlists,
            Folders = folders,
            LocalSongCount = Int(root, "localSongCount"),
            FolderSongCounts = folderCounts,
            Version = Text(root, "version"),
            Message = Text(root, "message"),
            MessageId = Int(root, "messageId"),
            Appearance = Text(root, "appearance"),
            Language = Text(root, "language"),
            AutoUpdateCheck = Bool(root, "autoUpdateCheck"),
            HoverColor = Text(root, "hoverColor"),
            SelectionColor = Text(root, "selectionColor"),
            HoverColorHex = Text(root, "hoverColorHex"),
            SelectionColorHex = Text(root, "selectionColorHex"),
            BackgroundDim = Float(root, "backgroundDim"),
            BackgroundBlur = Float(root, "backgroundBlur"),
            DisplayName = Text(root, "displayName"),
            HiddenPages = Strings(root, "hiddenPages"),
            NavOrder = Strings(root, "navOrder"),
            NavOrderText = Text(root, "navOrderText"),
            HiddenHome = Strings(root, "hiddenHome"),
            SidebarIconStyle = Text(root, "sidebarIconStyle"),
            HiddenPagesText = Text(root, "hiddenPagesText"),
            HiddenHomeText = Text(root, "hiddenHomeText"),
            ThemeFamily = Text(root, "themeFamily"),
            Style = Text(root, "style"),
            AccentColorHex = Text(root, "accentColorHex"),
            BackgroundMode = Text(root, "backgroundMode"),
            BackgroundUrl = Text(root, "backgroundUrl"),
            BackgroundFile = Text(root, "backgroundFile"),
            BackgroundVideoUrl = Text(root, "backgroundVideoUrl"),
            BackgroundVideoFile = Text(root, "backgroundVideoFile"),
            CoverPath = Text(root, "coverPath"),
            CoverRevision = Int(root, "coverRevision"),
            Track = track,
            Queue = queue,
            Accounts = accounts,
        };
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            && value.GetBoolean();

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static float Float(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetSingle(out var number) ? number : 0;

    private static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;

    private static IReadOnlyList<string> Strings(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }
        var values = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String) values.Add(item.GetString() ?? "");
        }
        return values;
    }
}

/// <summary>
/// Owns the headless JVM backend and the newline-delimited JSON channel. The playback engine,
/// servers, library and session file stay in the existing Kotlin process; this client only
/// mirrors state and sends commands.
/// </summary>
public sealed class BackendClient : IDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private int _requestSeed;

    public bool IsRunning => _running && !_disposed && _process is not null;

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
    private Process? _process;
    private IDisposable? _job;
    private volatile bool _running;
    private volatile bool _disposed;

    public event Action<BackendState>? StateReceived;
    public event Action<string>? StatusChanged;
    public event Action<string>? ErrorReceived;
    public event Action<long, long, string>? UpdateDownloadProgress;
    public event Action<DownloadProgressDto>? DownloadProgress;

    public string? Home { get; private set; }

    public static string? FindAuroraHome()
    {
        var baseDir = AppContext.BaseDirectory;
        if (File.Exists(Path.Combine(baseDir, "runtime", "bin", "java.exe"))) return baseDir;
        var current = new DirectoryInfo(baseDir);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "runtime", "bin", "java.exe");
            if (File.Exists(candidate)) return current.FullName;
            current = current.Parent;
        }
        var configured = Environment.GetEnvironmentVariable("AURORA_HOME");
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return configured;
        return null;
    }

    private static void CleanupStaleTempInstallers()
    {
        try
        {
            var tempDir = Path.GetTempPath();
            if (string.IsNullOrWhiteSpace(tempDir) || !Directory.Exists(tempDir)) return;
            var cutoffUtc = DateTime.UtcNow - TimeSpan.FromMinutes(10);
            foreach (var file in Directory.EnumerateFiles(tempDir, "AuroraMusic-update-*.exe"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // Ignore locked/in-use installer files.
                }
            }
        }
        catch
        {
            // Temp cleanup is strictly best-effort.
        }
    }

    public Task<bool> StartAsync()
    {
        var home = FindAuroraHome();
        if (home is null)
        {
            StatusChanged?.Invoke(AuroraWinUI.Core.LocalizationService.Get("Audio engine not found"));
            return Task.FromResult(false);
        }
        Home = home;
        var java = Path.Combine(home, "runtime", "bin", "java.exe");
        var libs = Path.Combine(home, "lib");
        if (!File.Exists(java) || !Directory.Exists(libs))
        {
            StatusChanged?.Invoke(AuroraWinUI.Core.LocalizationService.Get("Audio engine files are incomplete"));
            return Task.FromResult(false);
        }

        var info = new ProcessStartInfo
        {
            FileName = java,
            WorkingDirectory = home,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.ArgumentList.Add("-Xms32m");
        info.ArgumentList.Add("-Xmx384m");
        info.ArgumentList.Add("-XX:+UseSerialGC");
        info.ArgumentList.Add("-XX:MaxMetaspaceSize=128m");
        info.ArgumentList.Add("-XX:ActiveProcessorCount=4");
        info.ArgumentList.Add("-Djava.net.useSystemProxies=true");
        info.ArgumentList.Add("-Daurora.mpv=" + Path.Combine(home, "mpv"));
        foreach (var candidate in new[]
        {
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuroraMusicWindows", "jna"),
            Path.Combine(home, "jna"),
        })
        {
            try
            {
                Directory.CreateDirectory(candidate);
                info.ArgumentList.Add("-Djna.tmpdir=" + candidate);
                break;
            }
            catch
            {
                // Try the next writable location; without one JNA falls back to the
                // process temp directory, which is the documented default.
            }
        }
        info.ArgumentList.Add("-cp");
        info.ArgumentList.Add(Path.Combine(libs, "*"));
        info.ArgumentList.Add("aurora.core.app.MainKt");
        _ = Task.Run(CleanupStaleTempInstallers);
        info.ArgumentList.Add("--backend");

        return Task.Run(() =>
        {
            try
            {
                var process = new Process { StartInfo = info, EnableRaisingEvents = true };
                process.OutputDataReceived += (_, args) =>
                {
                    if (args.Data is null) return;
                    OnLine(args.Data);
                };
                process.ErrorDataReceived += (_, args) =>
                {
                    if (args.Data is { Length: > 0 } line) Debug.WriteLine("[backend] " + AppLogger.Redact(line));
                };
                process.Exited += (_, _) =>
                {
                    if (ReferenceEquals(_process, process))
                    {
                        _running = false;
                        FailPending();
                        if (!_disposed) StatusChanged?.Invoke(AuroraWinUI.Core.LocalizationService.Get("Audio engine stopped"));
                    }
                };
                if (!process.Start())
                {
                    StatusChanged?.Invoke(AuroraWinUI.Core.LocalizationService.Get("Audio engine failed to start"));
                    return false;
                }
                _process = process;
                _running = true;
                _job = ProcessJob.Attach(process);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                StatusChanged?.Invoke(AuroraWinUI.Core.LocalizationService.Get("Connecting to audio engine…"));
                return true;
            }
            catch (Exception ex)
            {
                ErrorReceived?.Invoke(ex.Message);
                StatusChanged?.Invoke(AuroraWinUI.Core.LocalizationService.Get("Audio engine failed to start"));
                return false;
            }
        });
    }


    private void OnLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = root.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            if (type == "state")
            {
                StateReceived?.Invoke(BackendState.FromJson(root));
                return;
            }
            if (type == "updateProgress")
            {
                var downloaded = root.TryGetProperty("downloaded", out var dl) && dl.TryGetInt64(out var dlVal) ? dlVal : 0L;
                var total = root.TryGetProperty("total", out var tot) && tot.TryGetInt64(out var totVal) ? totVal : 0L;
                var route = root.TryGetProperty("route", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
                UpdateDownloadProgress?.Invoke(downloaded, total, route);
                return;
            }
            if (type == "downloadProgress")
            {
                var dto = new DownloadProgressDto
                {
                    Req = Int(root, "req"),
                    Index = Int(root, "index"),
                    Total = Int(root, "total"),
                    Title = root.TryGetProperty("title", out var tProp) && tProp.ValueKind == JsonValueKind.String ? tProp.GetString() ?? "" : "",
                    Artist = root.TryGetProperty("artist", out var aProp) && aProp.ValueKind == JsonValueKind.String ? aProp.GetString() ?? "" : "",
                    DownloadedBytes = root.TryGetProperty("downloadedBytes", out var dlProp) && dlProp.TryGetInt64(out var dlVal) ? dlVal : 0L,
                    TotalBytes = root.TryGetProperty("totalBytes", out var totProp) && totProp.TryGetInt64(out var totVal) ? totVal : -1L,
                    Percent = Int(root, "percent"),
                };
                DownloadProgress?.Invoke(dto);
                return;
            }
            if (root.TryGetProperty("req", out var requestElement) &&
                requestElement.TryGetInt32(out var requestId) &&
                _pending.TryRemove(requestId, out var completion))
            {
                if (type == "commandError")
                {
                    var error = root.TryGetProperty("error", out var detail) && detail.ValueKind == JsonValueKind.String
                        ? detail.GetString() : "Invalid backend response";
                    completion.TrySetException(new InvalidOperationException(error));
                }
                else
                {
                    completion.TrySetResult(root.Clone());
                }
            }
        }
        catch (JsonException ex)
        {
            Debug.WriteLine("[backend] invalid JSON frame");
            AppLogger.Warn("BackendClient", "Received malformed JSON from backend", ex);
        }
        catch (Exception ex)
        {
            AppLogger.Error("BackendClient", "Unhandled error while processing backend message", ex);
        }
    }

    private void FailPending()
    {
        foreach (var pair in _pending)
            if (_pending.TryRemove(pair.Key, out var completion))
                completion.TrySetException(new IOException("Backend stopped"));
    }

    private readonly object _serverRefreshLock = new();
    private Task? _inFlightServerRefresh;

    private async Task WriteFrameAsync(Process process, string json, CancellationToken token)
    {
        await _writeLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (_disposed || !_running || process.HasExited)
            {
                _running = false;
                throw new IOException("Backend unavailable");
            }
            await process.StandardInput.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    private async Task SendPayloadAsync(Dictionary<string, object?> payload, CancellationToken token = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var process = _process;
        // Never touch Process.HasExited or synchronous StandardInput pipe handles on the WinUI STA UI thread
        // (doing so can trigger CoreCLR STA message pumping inside XAML layout/MeasureOverride -> 0xC000027B).
        if (_disposed || !_running || process is null) throw new IOException("Backend unavailable");
        var json = JsonSerializer.Serialize(payload);
        if (json.Length > 4 * 1024 * 1024) throw new InvalidDataException("Command too large");
        try
        {
            await Task.Run(() => WriteFrameAsync(process, json, deadline.Token), deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("BackendClient", "Backend command write failed", ex);
            throw;
        }
    }

    public async Task TrySendBestEffortAsync(string cmd, params (string Key, object? Value)[] args)
    {
        try
        {
            await SendAsync(cmd, args).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Diag("BackendClient.BestEffort", $"Ignored best-effort cmd={cmd} error: {ex.Message}");
        }
    }

    private async Task<JsonElement> RequestAsync(Dictionary<string, object?> payload, int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref _requestSeed);
        payload["req"] = id;
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var startTicks = Stopwatch.GetTimestamp();
        try
        {
            delayCts.CancelAfter(timeoutMs);
            try { await SendPayloadAsync(payload, delayCts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Backend write timed out");
            }
            var delayTask = Task.Delay(Timeout.Infinite, delayCts.Token);
            var finished = await Task.WhenAny(completion.Task, delayTask).ConfigureAwait(false);
            if (finished != completion.Task)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cmdName = payload.GetValueOrDefault("cmd")?.ToString() ?? "unknown";
                AppLogger.Error("BackendClient", $"Backend request timed out after {timeoutMs}ms: cmd={cmdName}");
                throw new TimeoutException("backend request timed out: " + cmdName);
            }
            delayCts.Cancel();
            var elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs > 2000.0)
            {
                var cmdName = payload.GetValueOrDefault("cmd")?.ToString() ?? "unknown";
                AppLogger.Warn("BackendClient", $"Slow backend request cmd={cmdName} took {elapsedMs:0}ms");
            }
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<LocalizationPayload> RequestStringsAsync()
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "strings" }, 30000)
            .ConfigureAwait(false);
        var language = root.TryGetProperty("language", out var languageElement) &&
                       languageElement.ValueKind == JsonValueKind.String
            ? languageElement.GetString() ?? "CHINESE"
            : "CHINESE";
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("strings", out var stringsElement) && stringsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in stringsElement.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    values[property.Name] = property.Value.GetString() ?? "";
                }
            }
        }
        var languages = new List<LanguageOption>();
        if (root.TryGetProperty("languages", out var languageArray) && languageArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in languageArray.EnumerateArray())
            {
                languages.Add(new LanguageOption
                {
                    Name = element.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                    Label = element.TryGetProperty("label", out var label) ? label.GetString() ?? "" : "",
                    Code = element.TryGetProperty("code", out var code) ? code.GetString() ?? "" : "",
                });
            }
        }
        return new LocalizationPayload { Language = language, Languages = languages, Values = values };
    }

    public Task SetInteractionColorAsync(string field, string value) =>
        SendAsync(field, ("value", value));

    public async Task<RadioPayload> RequestRadioDiscoverAsync(
        string category, string query = "", int limit = 40, int timeoutMs = 45000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "discover",
            ["category"] = category,
            ["query"] = query,
            ["limit"] = limit,
        }, timeoutMs).ConfigureAwait(false);
        return RadioPayload.From(root);
    }

    public async Task<RadioPayload> RequestRadioMineAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "mine",
        }, timeoutMs).ConfigureAwait(false);
        return RadioPayload.From(root);
    }

    public async Task<RadioPayload> RequestRadioEpisodesAsync(PodcastShowDto show, int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "episodes",
            ["id"] = show.Id,
            ["title"] = show.Title,
            ["author"] = show.Author,
            ["description"] = show.Description,
            ["artworkUrl"] = show.ArtworkUrl,
            ["feedUrl"] = show.FeedUrl,
            ["genre"] = show.Genre,
            ["episodeCount"] = show.EpisodeCount,
            ["category"] = show.Category,
        }, timeoutMs).ConfigureAwait(false);
        return RadioPayload.From(root);
    }

    public async Task AddRadioStationAsync(string name, string url, string artworkUrl = "", string tags = "")
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "addStation",
            ["name"] = name,
            ["url"] = url,
            ["artworkUrl"] = artworkUrl,
            ["tags"] = tags,
        }, 15000).ConfigureAwait(false);
        ThrowIfError(root);
    }

    public async Task<RadioPayload> EditRadioStationAsync(RadioStationDto station, string name, string url,
        string artworkUrl = "", string tags = "", int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "editStation",
            ["id"] = station.Id,
            ["oldUrl"] = station.Url,
            ["name"] = name,
            ["url"] = url,
            ["artworkUrl"] = artworkUrl,
            ["tags"] = tags,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return RadioPayload.From(root);
    }

    public async Task<IReadOnlyList<RadioSourceDto>> RequestRadioSourcesAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "sources",
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root).RadioSources;
    }

    public async Task<IReadOnlyList<RadioSourceDto>> AddRadioSourceAsync(
        string name,
        string url,
        string type = "RADIO_BROWSER_API",
        string id = "",
        int timeoutMs = 15000)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "addSource",
            ["name"] = name,
            ["url"] = url,
            ["type"] = type,
        };
        if (!string.IsNullOrWhiteSpace(id)) payload["id"] = id.Trim();
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return PlaybackSettingsDto.From(root).RadioSources;
    }

    public async Task<IReadOnlyList<RadioSourceDto>> RemoveRadioSourceAsync(string id, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "removeSource",
            ["id"] = id,
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root).RadioSources;
    }

    public async Task<IReadOnlyList<RadioSourceDto>> ToggleRadioSourceAsync(string id, bool enabled, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "toggleSource",
            ["id"] = id,
            ["enabled"] = enabled,
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root).RadioSources;
    }

    public async Task<(bool Ok, string Message)> TestRadioSourceAsync(
        string name,
        string url,
        string type = "RADIO_BROWSER_API",
        int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "testSource",
            ["name"] = name,
            ["url"] = url,
            ["type"] = type,
        }, timeoutMs).ConfigureAwait(false);
        var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
        var msg = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
            ? msgEl.GetString() ?? ""
            : "";
        return (ok, msg);
    }

    public async Task<RadioPayload> ImportRadioFileAsync(string path, int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "importFile",
            ["path"] = path,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return RadioPayload.From(root);
    }

    public async Task RemoveRadioStationAsync(RadioStationDto station)
    {
        await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "removeStation",
            ["id"] = station.Id,
            ["url"] = station.Url,
        }, 15000).ConfigureAwait(false);
    }

    public Task PlayRadioAsync(string id, string title, string artist, string album, string url,
        string source = "radio", string artworkUrl = "") =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "play",
            ["id"] = id,
            ["title"] = title,
            ["artist"] = artist,
            ["album"] = album,
            ["url"] = url,
            ["source"] = source,
            ["artworkUrl"] = artworkUrl,
        });

    public Task ToggleFavoritePodcastAsync(PodcastShowDto show) =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "radio",
            ["action"] = "favoriteShow",
            ["id"] = show.Id,
            ["title"] = show.Title,
            ["author"] = show.Author,
            ["description"] = show.Description,
            ["artworkUrl"] = show.ArtworkUrl,
            ["feedUrl"] = show.FeedUrl,
            ["genre"] = show.Genre,
            ["episodeCount"] = show.EpisodeCount,
            ["category"] = show.Category,
        });

    public Task SetNicknameAsync(string nickname) =>
        SendAsync("nickname", ("value", nickname));

    public Task SetHiddenPagesAsync(IEnumerable<string> pages) =>
        SendAsync("hiddenPages", ("value", pages.ToArray()));

    public Task SetNavOrderAsync(IEnumerable<string> pages) =>
        SendAsync("navOrder", ("value", pages.ToArray()));

    public Task SetHiddenHomeAsync(IEnumerable<string> sections) =>
        SendAsync("hiddenHome", ("value", sections.ToArray()));

    public Task SetAutoUpdateCheckAsync(bool value) =>
        SendAsync("autoUpdateCheck", ("value", value.ToString().ToLowerInvariant()));

    public Task SetSidebarIconStyleAsync(string value) =>
        SendAsync("sidebarIconStyle", ("value", value));

    public Task SetLanguageAsync(string language) =>
        SendAsync("language", ("value", language));

    public async Task<IReadOnlyList<TrackDto>> RequestHistoryAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "history" }, timeoutMs)
            .ConfigureAwait(false);
        var tracks = new List<TrackDto>();
        if (root.TryGetProperty("tracks", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray()) tracks.Add(TrackDto.From(item));
        }
        return tracks;
    }

    public async Task ClearHistoryAsync(int timeoutMs = 10000)
    {
        await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "clearHistory" }, timeoutMs)
            .ConfigureAwait(false);
    }

    public async Task<OfflineSummaryDto> RequestOfflineSummaryAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "offlineSummary" }, timeoutMs)
            .ConfigureAwait(false);
        var items = new List<OfflineItemDto>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                items.Add(new OfflineItemDto
                {
                    Id = el.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() ?? "" : "",
                    Title = el.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "",
                    Artist = el.TryGetProperty("artist", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "",
                    Album = el.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.String ? al.GetString() ?? "" : "",
                    Kind = el.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() ?? "cache" : "cache",
                    SourceKind = el.TryGetProperty("sourceKind", out var sk) && sk.ValueKind == JsonValueKind.String ? sk.GetString() ?? "SERVER" : "SERVER",
                    PluginName = el.TryGetProperty("pluginName", out var pn) && pn.ValueKind == JsonValueKind.String ? pn.GetString() ?? "" : "",
                    Format = el.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() ?? "" : "",
                    Tier = el.TryGetProperty("tier", out var tr) && tr.ValueKind == JsonValueKind.String ? tr.GetString() ?? "" : "",
                    SamplingRate = el.TryGetProperty("samplingRate", out var sr) && sr.TryGetInt32(out var srv) ? srv : 0,
                    BitDepth = el.TryGetProperty("bitDepth", out var bd) && bd.TryGetInt32(out var bdv) ? bdv : 0,
                    ChannelCount = el.TryGetProperty("channelCount", out var cc) && cc.TryGetInt32(out var ccv) ? ccv : 0,
                    BitRate = el.TryGetProperty("bitRate", out var br) && br.TryGetInt32(out var brv) ? brv : 0,
                    IsRaw = el.TryGetProperty("isRaw", out var ir) && ir.ValueKind == JsonValueKind.True,
                    IsOrphan = el.TryGetProperty("isOrphan", out var io) && io.ValueKind == JsonValueKind.True,
                    SizeBytes = el.TryGetProperty("sizeBytes", out var sb) && sb.TryGetInt64(out var sbv) ? sbv : 0L,
                    ModifiedAt = el.TryGetProperty("modifiedAt", out var ma) && ma.TryGetInt64(out var mav) ? mav : 0L,
                    FilePath = el.TryGetProperty("filePath", out var fp) && fp.ValueKind == JsonValueKind.String ? fp.GetString() ?? "" : "",
                    TrackKey = el.TryGetProperty("trackKey", out var tk) && tk.ValueKind == JsonValueKind.String ? tk.GetString() ?? "" : "",
                    Playing = el.TryGetProperty("playing", out var pl) && pl.ValueKind == JsonValueKind.True,
                });
            }
        }
        return new OfflineSummaryDto
        {
            TotalBytes = root.TryGetProperty("totalBytes", out var tb) && tb.TryGetInt64(out var tbv) ? tbv : 0L,
            AudioCacheBytes = root.TryGetProperty("audioCacheBytes", out var acb) && acb.TryGetInt64(out var acbv) ? acbv : 0L,
            ArtworkCacheBytes = root.TryGetProperty("artworkCacheBytes", out var awb) && awb.TryGetInt64(out var awbv) ? awbv : 0L,
            DownloadBytes = root.TryGetProperty("downloadBytes", out var db) && db.TryGetInt64(out var dbv) ? dbv : 0L,
            ItemCount = root.TryGetProperty("itemCount", out var ic) && ic.TryGetInt32(out var icv) ? icv : items.Count,
            OrphanCount = root.TryGetProperty("orphanCount", out var oc) && oc.TryGetInt32(out var ocv) ? ocv : 0,
            OrphanBytes = root.TryGetProperty("orphanBytes", out var ob) && ob.TryGetInt64(out var obv) ? obv : 0L,
            AudioCacheDir = root.TryGetProperty("audioCacheDir", out var acd) && acd.ValueKind == JsonValueKind.String ? acd.GetString() ?? "" : "",
            DownloadDir = root.TryGetProperty("downloadDir", out var dd) && dd.ValueKind == JsonValueKind.String ? dd.GetString() ?? "" : "",
            Items = items,
        };
    }

    public async Task ClearAudioCacheAsync(int timeoutMs = 15000)
    {
        await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "clearCache" }, timeoutMs)
            .ConfigureAwait(false);
    }

    public async Task ClearArtworkCacheAsync(int timeoutMs = 15000)
    {
        await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "clearArtworkCache" }, timeoutMs)
            .ConfigureAwait(false);
    }

    public async Task ClearOrphanCacheAsync(int timeoutMs = 15000)
    {
        await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "clearOrphanCache" }, timeoutMs)
            .ConfigureAwait(false);
    }

    public async Task<(bool Deleted, string Error)> DeleteOfflineItemAsync(string kind, string filePath, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "deleteOfflineItem",
            ["kind"] = kind,
            ["filePath"] = filePath,
        }, timeoutMs).ConfigureAwait(false);
        var deleted = root.TryGetProperty("deleted", out var d) && d.ValueKind == JsonValueKind.True;
        var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
        return (deleted, error);
    }

    public async Task PlayOfflineItemAsync(OfflineItemDto item, int timeoutMs = 10000)
    {
        await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playOfflineItem",
            ["trackKey"] = item.TrackKey,
            ["filePath"] = item.FilePath,
            ["title"] = item.Title,
            ["artist"] = item.Artist,
            ["album"] = item.Album,
            ["format"] = item.Format,
        }, timeoutMs).ConfigureAwait(false);
    }

    public async Task<ListeningStatsDto> RequestListeningStatsAsync(string period = "all", int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "listeningStats",
            ["period"] = period,
        }, timeoutMs).ConfigureAwait(false);

        var topSongs = new List<TopSongStatDto>();
        if (root.TryGetProperty("topSongs", out var songsArr) && songsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in songsArr.EnumerateArray())
            {
                var track = TrackDto.From(item);
                var periodPlays = item.TryGetProperty("periodPlays", out var pp) && pp.TryGetInt32(out var p) ? p : track.PlayCount;
                var periodDur = item.TryGetProperty("periodDurationMs", out var pd) && pd.TryGetInt64(out var d) ? d : 0L;
                topSongs.Add(new TopSongStatDto
                {
                    Track = track,
                    PeriodPlays = periodPlays,
                    PeriodDurationMs = periodDur,
                });
            }
        }

        var topArtists = new List<TopArtistStatDto>();
        if (root.TryGetProperty("topArtists", out var artistsArr) && artistsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in artistsArr.EnumerateArray())
            {
                topArtists.Add(new TopArtistStatDto
                {
                    Name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
                    Plays = item.TryGetProperty("plays", out var pl) && pl.TryGetInt32(out var p) ? p : 0,
                    DurationMs = item.TryGetProperty("durationMs", out var du) && du.TryGetInt64(out var d) ? d : 0L,
                    TrackCount = item.TryGetProperty("trackCount", out var tc) && tc.TryGetInt32(out var c) ? c : 0,
                    CoverKey = item.TryGetProperty("coverKey", out var ck) && ck.ValueKind == JsonValueKind.String ? ck.GetString() ?? "" : "",
                });
            }
        }

        return new ListeningStatsDto
        {
            Period = root.TryGetProperty("period", out var per) && per.ValueKind == JsonValueKind.String ? per.GetString() ?? period : period,
            StatsSource = root.TryGetProperty("statsSource", out var ss) && ss.ValueKind == JsonValueKind.String ? ss.GetString() ?? "merged" : "merged",
            TotalPlays = root.TryGetProperty("totalPlays", out var tp) && tp.TryGetInt32(out var tpv) ? tpv : 0,
            TotalDurationMs = root.TryGetProperty("totalDurationMs", out var td) && td.TryGetInt64(out var tdv) ? tdv : 0L,
            UniqueTracks = root.TryGetProperty("uniqueTracks", out var ut) && ut.TryGetInt32(out var utv) ? utv : 0,
            UniqueArtists = root.TryGetProperty("uniqueArtists", out var ua) && ua.TryGetInt32(out var uav) ? uav : 0,
            TopSongs = topSongs,
            TopArtists = topArtists,
        };
    }

    public async Task<TrackPage> RequestTracksAsync(
        string scope, string query = "", string playlist = "", int offset = 0, int limit = 400,
        string album = "", string artist = "", int timeoutMs = 30000, CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "tracks",
            ["scope"] = scope,
            ["query"] = query,
            ["playlist"] = playlist,
            ["offset"] = offset,
            ["limit"] = limit,
            ["album"] = album,
            ["artist"] = artist,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var tracks = new List<TrackDto>();
        if (root.TryGetProperty("tracks", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in array.EnumerateArray()) tracks.Add(TrackDto.From(element));
        }
        var total = root.TryGetProperty("total", out var totalElement) && totalElement.TryGetInt32(out var count)
            ? count
            : tracks.Count;
        return new TrackPage { Tracks = tracks, Total = total };
    }

    public Task SetTrackOnlineLyricsAsync(string key, bool enabled) =>
        RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "trackOnlineLyrics", ["key"] = key, ["enabled"] = enabled,
        }, 10000);

    public async Task<IReadOnlyList<CueDto>> RequestLyricsAsync(string key, int timeoutMs = 45000) =>
        (await RequestLyricResultAsync(key, timeoutMs).ConfigureAwait(false)).Cues;

    public async Task<(IReadOnlyList<CueDto> Cues, bool Online)> RequestLyricResultAsync(
        string key, int timeoutMs = 45000, string mode = "auto")
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "lyrics",
            ["key"] = key,
        };
        if (!string.IsNullOrEmpty(mode) && mode != "auto") payload["mode"] = mode;
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        var cues = new List<CueDto>();
        if (root.TryGetProperty("cues", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                var words = new List<WordDto>();
                if (item.TryGetProperty("words", out var wArr) && wArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var w in wArr.EnumerateArray())
                    {
                        words.Add(new WordDto
                        {
                            At = w.TryGetProperty("at", out var wat) && wat.TryGetInt64(out var wv) ? wv : 0,
                            Text = w.TryGetProperty("text", out var wt) ? wt.GetString() ?? "" : "",
                        });
                    }
                }
                cues.Add(new CueDto
                {
                    At = item.TryGetProperty("at", out var at) && at.TryGetInt64(out var value) ? value : 0,
                    Text = item.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "",
                    Words = words,
                });
            }
        }
        return (cues, root.TryGetProperty("online", out var online) && online.ValueKind == JsonValueKind.True);
    }

    public async Task<HomeData> RequestHomeAsync(bool refresh = false, int timeoutMs = 20000, CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?> { ["cmd"] = "home" };
        if (refresh) payload["refresh"] = true;
        var root = await RequestAsync(payload, timeoutMs, cancellationToken)
            .ConfigureAwait(false);
        var sections = new Dictionary<string, IReadOnlyList<TrackDto>>(StringComparer.Ordinal);
        if (root.TryGetProperty("sections", out var sectionObject) && sectionObject.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in sectionObject.EnumerateObject())
            {
                var tracks = new List<TrackDto>();
                if (property.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var element in property.Value.EnumerateArray()) tracks.Add(TrackDto.From(element));
                }
                sections[property.Name] = tracks;
            }
        }
        var hidden = new List<string>();
        if (root.TryGetProperty("hidden", out var hiddenArray) && hiddenArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in hiddenArray.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.String) hidden.Add(element.GetString() ?? "");
            }
        }
        var albumTrackCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("albumTrackCounts", out var countsObj) && countsObj.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in countsObj.EnumerateObject())
            {
                if (property.Value.TryGetInt32(out var cnt) && cnt > 0)
                {
                    albumTrackCounts[property.Name] = cnt;
                }
            }
        }
        return new HomeData
        {
            Connected = Int(root, "connected"),
            Songs = Int(root, "songs"),
            Albums = Int(root, "albums"),
            Playlists = Int(root, "playlists"),
            Hidden = hidden,
            AlbumTrackCounts = albumTrackCounts,
            Sections = sections,
        };
    }

    public async Task<string> RequestCoverAsync(string key, int timeoutMs = 20000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "cover",
            ["key"] = key,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        return root.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String
            ? path.GetString() ?? ""
            : "";
    }

    public async Task<(bool Matched, string Path, string Reason)> RequestMatchCoverAsync(
        string key,
        int timeoutMs = 25000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "matchCover",
            ["key"] = key,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var matched = root.TryGetProperty("matched", out var m) && m.ValueKind == JsonValueKind.True;
        var path = root.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? ""
            : "";
        var reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString() ?? ""
            : (matched ? "ok" : "not_found");
        return (matched, path, reason);
    }

    public async Task<string> DownloadRadioAsync(string url, string name, int timeoutMs = 300000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "downloadRadio",
            ["url"] = url,
            ["name"] = name,
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
        return root.TryGetProperty("path", out var path) ? path.GetString() ?? "" : "";
    }

    public Task SetPlaylistVisibilityAsync(string name, bool value) =>
        SendAsync("playlistVisibility", ("name", name), ("value", value.ToString().ToLowerInvariant()));

    public Task MoveInPlaylistAsync(string name, string key, int index) =>
        SendAsync("playlistMove", ("playlist", name), ("key", key), ("index", index));

    public Task RemoveFromPlaylistAsync(string name, IReadOnlyList<string> keys) =>
        SendAsync("playlistRemove", ("playlist", name), ("keys", keys.ToArray()));

    private string _lastRequestedTrackKey = "";
    private string _lastRequestedSource = "";
    private long _lastRequestedAtTicks;

    internal void NoteRequestedTrack(string? trackKey, string source)
    {
        if (string.IsNullOrWhiteSpace(trackKey)) return;
        _lastRequestedTrackKey = trackKey;
        _lastRequestedSource = source;
        _lastRequestedAtTicks = Stopwatch.GetTimestamp();
    }

    internal void VerifyActualTrack(BackendState state)
    {
        if (string.IsNullOrEmpty(_lastRequestedTrackKey) || _lastRequestedAtTicks <= 0) return;
        var elapsedMs = (Stopwatch.GetTimestamp() - _lastRequestedAtTicks) * 1000.0 / Stopwatch.Frequency;
        var actualKey = state.Track?.Key ?? "";
        if (string.Equals(actualKey, _lastRequestedTrackKey, StringComparison.Ordinal))
        {
            _lastRequestedTrackKey = "";
            _lastRequestedAtTicks = 0;
            return;
        }
        if (elapsedMs >= 1800.0)
        {
            AppLogger.Warn("PlaybackQueue",
                $"Requested trackKey='{_lastRequestedTrackKey}' (source={_lastRequestedSource}) does not match actual playing trackKey='{actualKey}' (title='{state.Track?.Title}', queueIndex={state.QueueIndex}) after {elapsedMs:0}ms");
            _lastRequestedTrackKey = "";
            _lastRequestedAtTicks = 0;
        }
    }

    public Task PlayScopeAsync(string scope, string query = "", string playlist = "", int index = 0,
        string album = "", string artist = "", string? trackKey = null)
    {
        NoteRequestedTrack(trackKey, "playScope:" + scope);
        return SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playScope",
            ["scope"] = scope,
            ["query"] = query,
            ["playlist"] = playlist,
            ["index"] = index,
            ["album"] = album,
            ["artist"] = artist,
            ["trackKey"] = trackKey ?? "",
        });
    }

    public Task PlayListAsync(IReadOnlyList<string> keys, int index, string? trackKey = null)
    {
        var resolvedKey = !string.IsNullOrWhiteSpace(trackKey)
            ? trackKey
            : (index >= 0 && index < keys.Count ? keys[index] : "");
        NoteRequestedTrack(resolvedKey, "playList");
        return SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playList",
            ["keys"] = keys,
            ["index"] = index,
            ["trackKey"] = resolvedKey,
        });
    }

    public async Task<PlaybackSettingsDto> RequestPlaybackSettingsAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "settingsState" }, timeoutMs)
            .ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<PlaybackSettingsDto> SetShortcutAsync(string id, string combo, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "shortcutSet",
            ["id"] = id,
            ["combo"] = combo,
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<string> TestLyricSourceAsync(
        string id,
        string name,
        string url,
        string type,
        string apiKeyHeader = "",
        string? apiKey = null,
        int timeoutMs = 20000)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "testLyricSource",
            ["id"] = id,
            ["name"] = name,
            ["url"] = url,
            ["type"] = type,
            ["apiKeyHeader"] = apiKeyHeader ?? "",
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            payload["apiKey"] = apiKey;
        }
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        return root.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "";
    }

    public async Task<PlaybackSettingsDto> SetLyricSourcesAsync(IEnumerable<LyricSourceDto> sources, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "lyricSourcesSet",
            ["sources"] = sources.Select(s =>
            {
                var item = new Dictionary<string, object?>
                {
                    ["id"] = s.Id,
                    ["name"] = s.Name,
                    ["url"] = s.Url,
                    ["type"] = s.Type,
                    ["enabled"] = s.Enabled,
                    ["builtIn"] = s.BuiltIn,
                    ["apiKeyHeader"] = s.ApiKeyHeader ?? "",
                };
                if (s.ApiKey is not null)
                {
                    item["apiKey"] = s.ApiKey;
                }
                return item;
            }).ToList(),
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<string> TestCoverSourceAsync(
        string id,
        string name,
        string url,
        string type,
        string secondaryUrl = "",
        string apiKeyHeader = "",
        string? apiKey = null,
        int timeoutMs = 20000)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "testCoverSource",
            ["id"] = id,
            ["name"] = name,
            ["url"] = url,
            ["type"] = type,
            ["secondaryUrl"] = secondaryUrl ?? "",
            ["apiKeyHeader"] = apiKeyHeader ?? "",
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            payload["apiKey"] = apiKey;
        }
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        return root.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "";
    }

    public async Task<PlaybackSettingsDto> SetCoverSourcesAsync(IEnumerable<CoverSourceDto> sources, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "coverSourcesSet",
            ["sources"] = sources.Select(s =>
            {
                var item = new Dictionary<string, object?>
                {
                    ["id"] = s.Id,
                    ["name"] = s.Name,
                    ["url"] = s.Url,
                    ["type"] = s.Type,
                    ["enabled"] = s.Enabled,
                    ["secondaryUrl"] = s.SecondaryUrl ?? "",
                    ["apiKeyHeader"] = s.ApiKeyHeader ?? "",
                };
                if (s.ApiKey is not null)
                {
                    item["apiKey"] = s.ApiKey;
                }
                return item;
            }).ToList(),
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<PlaybackSettingsDto> ResetShortcutsAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "shortcutsReset",
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<PlaybackSettingsDto> SetShortcutsBatchAsync(Dictionary<string, string> shortcuts, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "shortcutsBatch",
            ["shortcuts"] = shortcuts,
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<PlaybackSettingsDto> PatchPlaybackSettingsAsync(Dictionary<string, object?> values, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "settingsPatch",
            ["values"] = values,
        }, timeoutMs).ConfigureAwait(false);
        return PlaybackSettingsDto.From(root);
    }

    public async Task<DeviceAuthStartDto> StartDeviceAuthAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "deviceAuthStart" }, timeoutMs)
            .ConfigureAwait(false);
        return new DeviceAuthStartDto
        {
            Code = root.TryGetProperty("code", out var code) ? code.GetString() ?? "" : "",
            Host = root.TryGetProperty("host", out var host) ? host.GetString() ?? "" : "",
            Port = root.TryGetProperty("port", out var port) && port.TryGetInt32(out var p) ? p : 0,
            Invite = root.TryGetProperty("invite", out var invite) ? invite.GetString() ?? "" : "",
        };
    }

    public async Task<IReadOnlyList<PendingPairingDto>> PollDeviceAuthAsync(int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "deviceAuthPoll" }, timeoutMs)
            .ConfigureAwait(false);
        var result = new List<PendingPairingDto>();
        if (root.TryGetProperty("pending", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                var accounts = new List<string>();
                if (item.TryGetProperty("accounts", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var account in list.EnumerateArray())
                    {
                        accounts.Add(account.TryGetProperty("label", out var label)
                            ? label.GetString() ?? ""
                            : "");
                    }
                }
                result.Add(new PendingPairingDto
                {
                    Sas = item.TryGetProperty("sas", out var sas) ? sas.GetString() ?? "" : "",
                    Source = item.TryGetProperty("source", out var source) ? source.GetString() ?? "" : "",
                    RequiresPassword = item.TryGetProperty("requiresPassword", out var requires) &&
                        requires.ValueKind == JsonValueKind.True,
                    Accounts = accounts,
                });
            }
        }
        return result;
    }

    public Task DecideDeviceAuthAsync(string sas, bool approve, bool passwordConsent) =>
        SendAsync("deviceAuthDecision", ("sas", sas), ("approve", approve.ToString().ToLowerInvariant()),
            ("passwordConsent", passwordConsent.ToString().ToLowerInvariant()));

    public Task StopDeviceAuthAsync() => SendAsync("deviceAuthStop");

    public async Task<IReadOnlyList<string>> RequestHiddenSongColumnsAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "songColumns" }, timeoutMs)
            .ConfigureAwait(false);
        var result = new List<string>();
        if (root.TryGetProperty("hidden", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) result.Add(item.GetString() ?? "");
            }
        }
        return result;
    }

    public Task SetSongColumnAsync(string column) =>
        SendAsync("songColumn", ("column", column));

    public async Task<string> RequestDiagnosticsAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "diagnostics" }, timeoutMs)
            .ConfigureAwait(false);
        return root.TryGetProperty("text", out var text) ? text.GetString() ?? "" : "";
    }

    public async Task<LostSongsDto> ScanLostSongsAsync(int timeoutMs = 120000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "scanLostSongs" }, timeoutMs)
            .ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
        return LostSongsDto.From(root);
    }

    public async Task<AudioDevicesDto> RequestAudioDevicesAsync(int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "audioDevices" }, timeoutMs)
            .ConfigureAwait(false);
        return AudioDevicesDto.From(root);
    }

    public Task CancelUpdateDownloadAsync() => SendAsync("cancelUpdateDownload");

    public async Task<string> DownloadUpdateAsync(UpdateCheckDto update, int timeoutMs = 600000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "downloadUpdate",
            ["name"] = update.AssetName,
            ["url"] = update.AssetUrl,
            ["sha256"] = update.AssetSha256,
            ["bytes"] = update.AssetBytes,
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("cancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True)
            throw new OperationCanceledException("Update download cancelled");
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
        return root.TryGetProperty("path", out var path) ? path.GetString() ?? "" : "";
    }

    public bool CanInPlaceUpdate => ResolveReleaseInstallRoot() is not null;

    private static bool IsPathUnderDirectory(string? filePath, string dirPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(dirPath)) return false;
        try
        {
            var normDir = Path.GetFullPath(dirPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var normFile = Path.GetFullPath(filePath);
            return normFile.StartsWith(normDir, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidReleaseRoot(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!Directory.Exists(full)) return false;
            if (!File.Exists(Path.Combine(full, "lib", "AuroraMusic.jar"))) return false;
            if (File.Exists(Path.Combine(full, "winui", "AuroraWinUI.exe"))) return true;
            var runningExe = Environment.ProcessPath;
            return !string.IsNullOrWhiteSpace(runningExe)
                && File.Exists(runningExe)
                && IsPathUnderDirectory(runningExe, full);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("BackendClient.IsValidReleaseRoot", ex.Message);
            return false;
        }
    }

    private string? ResolveReleaseInstallRoot()
    {
        var candidates = new List<string>();
        void AddWithParents(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var current = new DirectoryInfo(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                for (var depth = 0; depth < 4 && current is not null; depth++, current = current.Parent)
                {
                    candidates.Add(current.FullName);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("BackendClient.ResolveReleaseInstallRoot", ex.Message);
            }
        }

        AddWithParents(AppContext.BaseDirectory);
        AddWithParents(Path.GetDirectoryName(Environment.ProcessPath));
        AddWithParents(Home);
        AddWithParents(Environment.GetEnvironmentVariable("AURORA_HOME"));
        AddWithParents(Environment.CurrentDirectory);

        foreach (var candidate in candidates)
        {
            if (IsValidReleaseRoot(candidate))
            {
                return Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        string? CheckRegistryHive(Microsoft.Win32.RegistryKey hive)
        {
            try
            {
                using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\AuroraMusicWindows");
                var installLocation = key?.GetValue("InstallLocation") as string;
                if (IsValidReleaseRoot(installLocation))
                {
                    var normInstall = Path.GetFullPath(installLocation!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var runningExe = Environment.ProcessPath ?? "";
                    if (IsPathUnderDirectory(runningExe, normInstall) || IsPathUnderDirectory(AppContext.BaseDirectory, normInstall))
                    {
                        return normInstall;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("BackendClient.ResolveReleaseInstallRoot.Registry", ex.Message);
            }
            return null;
        }

        return CheckRegistryHive(Microsoft.Win32.Registry.CurrentUser)
            ?? CheckRegistryHive(Microsoft.Win32.Registry.LocalMachine);
    }

    public sealed class UpdateInstallPermissionException : InvalidOperationException
    {
        public string InstallRoot { get; }
        public string InstallerPath { get; }

        public UpdateInstallPermissionException(string installRoot, string installerPath, string message)
            : base(message)
        {
            InstallRoot = installRoot;
            InstallerPath = installerPath;
        }
    }

    private static bool TryVerifyDirectoryWritable(string dir, out string? error)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".aurora-write-check-{Environment.ProcessId}-{Guid.NewGuid():N}.tmp");
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0);
                fs.Flush();
            }
            File.Delete(probe);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public Task InstallUpdateAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidOperationException("Update installer file not found.");

        // Launch the verified NSIS installer directly from the WinUI host process (NOT from
        // the JVM backend, which lives inside a KILL_ON_JOB_CLOSE Job Object). That way the
        // installer survives when AuroraWinUI exits and waits cleanly for our PID to finish.
        var root = ResolveReleaseInstallRoot();
        if (string.IsNullOrWhiteSpace(root))
        {
            AppLogger.Warn(
                "BackendClient.InstallUpdate",
                $"Release root not detected. baseDir={AppContext.BaseDirectory}, processPath={Environment.ProcessPath}, home={Home}, cwd={Environment.CurrentDirectory}");
            throw new InvalidOperationException(
                AuroraWinUI.Core.LocalizationService.Get("Start the update from the Windows release package"));
        }

        // Probe write permissions in both root and lib\ BEFORE exiting the app or invoking silent /S.
        // Without write access (e.g. Program Files), NSIS /S would silently abort and never relaunch.
        var libDir = Path.Combine(root, "lib");
        string? libErr = null;
        if (!TryVerifyDirectoryWritable(root, out var rootErr) ||
            !TryVerifyDirectoryWritable(libDir, out libErr))
        {
            var reason = rootErr ?? libErr ?? "Access denied";
            AppLogger.Warn(
                "BackendClient.InstallUpdate",
                $"Install directory is not writable; aborting silent update before exit. root='{root}', reason='{reason}'");
            throw new UpdateInstallPermissionException(
                root,
                path,
                AuroraWinUI.Core.LocalizationService.Get(
                    "The current install directory is not writable for silent updates. Please run the verified installer as administrator or overwrite manually."));
        }

        AppLogger.Diag("BackendClient.InstallUpdate", $"Launching update installer for root='{root}', pid={Environment.ProcessId}");
        var psi = new ProcessStartInfo
        {
            FileName = path,
            Arguments = "/S /AURORAUPDATE",
            WorkingDirectory = Path.GetDirectoryName(path) ?? root,
            UseShellExecute = false,
        };
        psi.Environment["AURORA_UPDATE_DIR"] = root;
        psi.Environment["AURORA_UPDATE_PID"] = Environment.ProcessId.ToString();
        var proc = Process.Start(psi);
        if (proc is null)
        {
            AppLogger.Warn("BackendClient.InstallUpdate", $"Process.Start returned null for installer '{path}'");
            throw new InvalidOperationException("Failed to start the update installer.");
        }
        return Task.CompletedTask;
    }

    public async Task<UpdateCheckDto> CheckUpdateAsync(int timeoutMs = 35000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "checkUpdate" }, timeoutMs)
            .ConfigureAwait(false);
        return new UpdateCheckDto
        {
            Kind = root.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "" : "",
            Version = root.TryGetProperty("version", out var version) ? version.GetString() ?? "" : "",
            Notes = root.TryGetProperty("notes", out var notes) ? notes.GetString() ?? "" : "",
            Page = root.TryGetProperty("page", out var page) ? page.GetString() ?? "" : "",
            Error = root.TryGetProperty("error", out var error) ? error.GetString() ?? "" : "",
            AssetUrl = root.TryGetProperty("assetUrl", out var assetUrl) ? assetUrl.GetString() ?? "" : "",
            AssetName = root.TryGetProperty("assetName", out var assetName) ? assetName.GetString() ?? "" : "",
            AssetSha256 = root.TryGetProperty("assetSha256", out var assetSha) ? assetSha.GetString() ?? "" : "",
            AssetBytes = root.TryGetProperty("assetBytes", out var assetBytes) && assetBytes.TryGetInt64(out var size) ? size : 0,
            Route = root.TryGetProperty("route", out var route) ? route.GetString() ?? "" : "",
        };
    }

    public async Task<(bool Detected, string Protocol, string DisplayType, string Address, string Error)> DetectServerTypeAsync(
        string address, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "detectServerType",
            ["address"] = address,
        }, timeoutMs).ConfigureAwait(false);
        var detected = root.TryGetProperty("detected", out var d) && d.ValueKind == JsonValueKind.True;
        var protocol = root.TryGetProperty("protocol", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
        var displayType = root.TryGetProperty("displayType", out var dt) && dt.ValueKind == JsonValueKind.String ? dt.GetString() ?? "" : "";
        var normAddr = root.TryGetProperty("address", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : address;
        var err = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
        return (detected, protocol, displayType, normAddr, err);
    }

    public async Task AddServerAsync(string protocol, string address, string user, string password,
        string label = "", string accountUser = "", string publicAddress = "", int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "addServer",
            ["protocol"] = protocol,
            ["address"] = address,
            ["user"] = user,
            ["password"] = password,
            ["label"] = label,
            ["accountUser"] = accountUser,
            ["publicAddress"] = publicAddress,
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
        {
            throw new InvalidOperationException(error.GetString());
        }
    }

    public async Task<UploadConfigDto> RequestUploadConfigAsync(string account, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "uploadConfigGet",
            ["account"] = account,
        }, timeoutMs).ConfigureAwait(false);
        return new UploadConfigDto
        {
            Kind = JsonText(root, "kind"),
            Url = JsonText(root, "url"),
            LanUrl = JsonText(root, "lanUrl"),
            WanUrl = JsonText(root, "wanUrl"),
            LanHost = JsonText(root, "lanHost"),
            Host = JsonText(root, "host"),
            Port = JsonInt(root, "port"),
            Share = JsonText(root, "share"),
            Domain = JsonText(root, "domain"),
            User = JsonText(root, "user"),
            BasePath = JsonText(root, "basePath"),
            HasPassword = JsonBool(root, "hasPassword"),
            Configured = JsonBool(root, "configured"),
        };
    }

    public async Task SaveUploadConfigAsync(string account, string kind, string url, string lanUrl, string wanUrl,
        string lanHost, string host, int port, string share, string domain, string user, string basePath,
        string password, int timeoutMs = 15000, string fingerprint = "")
    {
        await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "uploadConfigSave",
            ["fingerprint"] = fingerprint,
            ["account"] = account,
            ["kind"] = kind,
            ["url"] = url,
            ["lanUrl"] = lanUrl,
            ["wanUrl"] = wanUrl,
            ["lanHost"] = lanHost,
            ["host"] = host,
            ["port"] = port,
            ["share"] = share,
            ["domain"] = domain,
            ["user"] = user,
            ["basePath"] = basePath,
            ["password"] = password,
        }, timeoutMs).ConfigureAwait(false);
    }

    public async Task<UploadConfigTestDto> TestUploadConfigAsync(string account, string kind, string lanUrl, string wanUrl,
        string lanHost, string host, int port, string share, string domain, string user, string basePath,
        string password, int timeoutMs = 45000, string fingerprint = "")
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "uploadConfigTest",
            ["fingerprint"] = fingerprint,
            ["account"] = account,
            ["kind"] = kind,
            ["lanUrl"] = lanUrl,
            ["wanUrl"] = wanUrl,
            ["lanHost"] = lanHost,
            ["host"] = host,
            ["port"] = port,
            ["share"] = share,
            ["domain"] = domain,
            ["user"] = user,
            ["basePath"] = basePath,
            ["password"] = password,
        }, timeoutMs).ConfigureAwait(false);
        return new UploadConfigTestDto
        {
            Ok = JsonBool(root, "ok"),
            RouteLabel = JsonText(root, "routeLabel"),
            Endpoint = JsonText(root, "endpoint"),
            Warning = JsonText(root, "warning"),
            Error = JsonText(root, "error"),
        };
    }

    public async Task<IReadOnlyList<UploadTaskDto>> RequestUploadTasksAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "uploadTasks" }, timeoutMs)
            .ConfigureAwait(false);
        var result = new List<UploadTaskDto>();
        if (root.TryGetProperty("tasks", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                result.Add(new UploadTaskDto
                {
                    Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Name = item.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                    Status = item.TryGetProperty("status", out var status) ? status.GetString() ?? "" : "",
                    Sent = item.TryGetProperty("sent", out var sent) && sent.TryGetInt64(out var s) ? s : 0,
                    Size = item.TryGetProperty("size", out var size) && size.TryGetInt64(out var z) ? z : 0,
                    Speed = item.TryGetProperty("speed", out var speed) && speed.TryGetDouble(out var v) ? v : 0,
                    Error = item.TryGetProperty("error", out var error) ? error.GetString() ?? "" : "",
                    ServerLabel = item.TryGetProperty("serverLabel", out var sl) ? sl.GetString() ?? "" : "",
                    AccountLabel = item.TryGetProperty("accountLabel", out var al) ? al.GetString() ?? "" : "",
                    RemoteDir = item.TryGetProperty("remoteDir", out var rd) ? rd.GetString() ?? "" : "",
                    Kind = item.TryGetProperty("kind", out var kd) ? kd.GetString() ?? "" : "",
                    RouteLabel = item.TryGetProperty("routeLabel", out var rl) ? rl.GetString() ?? "" : "",
                });
            }
        }
        return result;
    }

    public Task CancelUploadAsync(string id) => SendAsync("uploadCancel", ("id", id));
    public Task PauseUploadAsync(string id) => SendAsync("uploadPause", ("id", id));
    public Task ResumeUploadAsync(string id) => SendAsync("uploadResume", ("id", id));
    public Task RetryUploadAsync(string id) => SendAsync("uploadRetry", ("id", id));

    public Task ClearFinishedUploadsAsync() => SendAsync("uploadClear");

    public async Task<(string RouteLabel, string Warning)> UploadFileAsync(string path, string account, string url, string user, string password,
        string remoteDir, string kind = "webdav", string host = "", int port = 0, string share = "",
        string domain = "", string? remoteName = null, string lanUrl = "", string wanUrl = "", string lanHost = "",
        int timeoutMs = 60000, int lyricCodePage = 0)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "uploadFile",
            ["lyricCodePage"] = lyricCodePage,
            ["path"] = path,
            ["account"] = account,
            ["url"] = url,
            ["lanUrl"] = lanUrl,
            ["wanUrl"] = wanUrl,
            ["lanHost"] = lanHost,
            ["user"] = user,
            ["password"] = password,
            ["remoteDir"] = remoteDir,
            ["kind"] = kind,
            ["host"] = host,
            ["port"] = port,
            ["share"] = share,
            ["domain"] = domain,
        };
        if (!string.IsNullOrWhiteSpace(remoteName))
        {
            payload["remoteName"] = remoteName;
        }
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
        return (JsonText(root, "routeLabel"), JsonText(root, "warning"));
    }

    public Task ToggleServerAsync(string key, bool enabled) =>
        SendAsync("toggleServer", ("key", key), ("enabled", enabled.ToString().ToLowerInvariant()));

    public Task RemoveServerAsync(string key) => SendAsync("removeServer", ("key", key));

    public Task ReconnectServerAsync() => SendAsync("reconnectServer");

    public async Task<IReadOnlyList<ServerRadioDto>> RequestServerRadiosAsync(int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "serverRadios" }, timeoutMs)
            .ConfigureAwait(false);
        var result = new List<ServerRadioDto>();
        if (root.TryGetProperty("radios", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                result.Add(new ServerRadioDto
                {
                    Account = item.TryGetProperty("account", out var account) ? account.GetString() ?? "" : "",
                    Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Name = item.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                    Url = item.TryGetProperty("url", out var url) ? url.GetString() ?? "" : "",
                    Homepage = item.TryGetProperty("homepage", out var homepage) ? homepage.GetString() ?? "" : "",
                });
            }
        }
        return result;
    }

    public async Task<JellyfinQuickConnectDto> StartJellyfinQuickConnectAsync(string address,
        int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "jellyfinQuickConnectStart",
            ["address"] = address,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return new JellyfinQuickConnectDto
        {
            Code = JsonText(root, "code"),
            Secret = JsonText(root, "secret"),
            WebUrl = JsonText(root, "webUrl"),
        };
    }

    public async Task<string> PollJellyfinQuickConnectAsync(string address, string secret,
        int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "jellyfinQuickConnectPoll",
            ["address"] = address,
            ["secret"] = secret,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return JsonText(root, "token");
    }

    public async Task<PlexAuthStartDto> StartPlexAuthAsync(int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plexAuthStart",
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return new PlexAuthStartDto
        {
            Id = JsonText(root, "id"),
            Code = JsonText(root, "code"),
            Link = JsonText(root, "link"),
        };
    }

    public async Task<PlexAuthPollDto> PollPlexAuthAsync(string id, int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plexAuthPoll",
            ["id"] = id,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return new PlexAuthPollDto
        {
            Token = JsonText(root, "token"),
            Address = JsonText(root, "address"),
            PublicAddress = JsonText(root, "publicAddress"),
            Name = JsonText(root, "name"),
            ServerFound = JsonBool(root, "serverFound"),
        };
    }

    private static void ThrowIfError(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(error.GetString()))
        {
            throw new InvalidOperationException(error.GetString());
        }
    }

    public async Task<IReadOnlyList<AccountInfo>> RequestServerAccountsAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "serverAccounts" }, timeoutMs)
            .ConfigureAwait(false);
        var result = new List<AccountInfo>();
        if (root.TryGetProperty("accounts", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                result.Add(new AccountInfo
                {
                    Key = JsonText(item, "key"),
                    Name = JsonText(item, "name"),
                    DisplayName = JsonText(item, "displayName"),
                    Label = JsonText(item, "label"),
                    Address = JsonText(item, "address"),
                    PublicAddress = JsonText(item, "publicAddress"),
                    User = JsonText(item, "user"),
                    Protocol = JsonText(item, "protocol"),
                    ServerType = JsonText(item, "serverType"),
                    ServerVersion = JsonText(item, "serverVersion"),
                    ApiVersion = JsonText(item, "apiVersion"),
                    OpenSubsonic = JsonBool(item, "openSubsonic"),
                    Note = JsonText(item, "note"),
                    Enabled = JsonBool(item, "enabled"),
                    Status = JsonText(item, "status"),
                    Error = JsonText(item, "error"),
                });
            }
        }
        return result;
    }

    public Task RenameServerAsync(string key, string label) =>
        SendAsync("renameServer", ("key", key), ("label", label));

    public async Task UpdateServerAsync(string key, string label, string address, string user,
        string password, string publicAddress = "", int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "updateServer",
            ["key"] = key,
            ["label"] = label,
            ["address"] = address,
            ["publicAddress"] = publicAddress,
            ["user"] = user,
            ["password"] = password,
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
        {
            throw new InvalidOperationException(error.GetString());
        }
    }

    public async Task<ArtistInfoDto> RequestArtistInfoAsync(
        string artist,
        string artistId = "",
        string source = "",
        int timeoutMs = 15000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "artistInfo",
            ["artist"] = artist ?? "",
            ["artistId"] = artistId ?? "",
            ["source"] = source ?? "",
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var similar = new List<string>();
        if (root.TryGetProperty("similarArtists", out var simArr) && simArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in simArr.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String)
                {
                    var name = (el.GetString() ?? "").Trim();
                    if (name.Length > 0) similar.Add(name);
                }
            }
        }
        return new ArtistInfoDto
        {
            Biography = JsonText(root, "biography"),
            ImageUrl = JsonText(root, "imageUrl"),
            MediumImageUrl = JsonText(root, "mediumImageUrl"),
            LargeImageUrl = JsonText(root, "largeImageUrl"),
            SimilarArtists = similar,
        };
    }

    public async Task<ServerDetailsDto> RequestServerDetailsAsync(string key, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "serverDetails",
            ["key"] = key,
        }, timeoutMs).ConfigureAwait(false);
        if (!root.TryGetProperty("key", out _))
        {
            ThrowIfError(root);
        }
        var extensions = new List<OpenSubsonicExtensionDto>();
        if (root.TryGetProperty("openSubsonicExtensions", out var extArray) && extArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var extEl in extArray.EnumerateArray())
            {
                var name = JsonText(extEl, "name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var vers = new List<int>();
                if (extEl.TryGetProperty("versions", out var vArr) && vArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var vEl in vArr.EnumerateArray())
                    {
                        if (vEl.TryGetInt32(out var vInt)) vers.Add(vInt);
                    }
                }
                extensions.Add(new OpenSubsonicExtensionDto { Name = name, Versions = vers });
            }
        }
        return new ServerDetailsDto
        {
            Key = JsonText(root, "key"),
            Address = JsonText(root, "address"),
            PublicAddress = JsonText(root, "publicAddress"),
            User = JsonText(root, "user"),
            Protocol = JsonText(root, "protocol"),
            ServerType = JsonText(root, "serverType"),
            ServerVersion = JsonText(root, "serverVersion"),
            ApiVersion = JsonText(root, "apiVersion"),
            OpenSubsonic = JsonBool(root, "openSubsonic"),
            OpenSubsonicExtensions = extensions,
            Note = JsonText(root, "note"),
            Status = JsonText(root, "status"),
            Error = JsonText(root, "error"),
            LatencyMs = root.TryGetProperty("latencyMs", out var lm) && lm.TryGetInt64(out var lmv) ? lmv : -1,
            SongCount = JsonInt(root, "songCount"),
            AlbumCount = JsonInt(root, "albumCount"),
        };
    }

    public async Task<IReadOnlyList<ServerPlaylistDto>> RequestServerPlaylistsAsync(int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "serverPlaylists" }, timeoutMs)
            .ConfigureAwait(false);
        ThrowIfError(root);
        var result = new List<ServerPlaylistDto>();
        if (root.TryGetProperty("playlists", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                var coverKeys = new List<string>();
                if (item.TryGetProperty("coverKeys", out var ckArray) && ckArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var ck in ckArray.EnumerateArray())
                    {
                        if (ck.ValueKind == JsonValueKind.String) coverKeys.Add(ck.GetString() ?? "");
                    }
                }
                result.Add(new ServerPlaylistDto
                {
                    Account = item.TryGetProperty("account", out var account) ? account.GetString() ?? "" : "",
                    AccountName = item.TryGetProperty("accountName", out var accountName) ? accountName.GetString() ?? "" : "",
                    Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Name = item.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                    Subtitle = item.TryGetProperty("subtitle", out var subtitle) ? subtitle.GetString() ?? "" : "",
                    IsPublic = item.TryGetProperty("public", out var isPublic) && isPublic.ValueKind == JsonValueKind.True,
                    CoverKeys = coverKeys,
                });
            }
        }
        return result;
    }

    public async Task CreateServerPlaylistAsync(string account, string name, int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "serverPlaylistCreate",
            ["account"] = account,
            ["name"] = name,
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
    }

    public async Task AddToServerPlaylistAsync(string account, string playlistId, string trackKey,
        int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "serverPlaylistAdd",
            ["account"] = account,
            ["playlist"] = playlistId,
            ["track"] = trackKey,
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
    }

    public async Task EditServerPlaylistAsync(string account, string id, string action, string name = "",
        int index = -1, bool isPublic = false, int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "serverPlaylistEdit",
            ["account"] = account,
            ["id"] = id,
            ["action"] = action,
            ["name"] = name,
            ["index"] = index,
            ["public"] = isPublic.ToString().ToLowerInvariant(),
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
    }

    public async Task ReorderServerPlaylistAsync(string account, string id, string name,
        IReadOnlyList<string> songIds, int currentCount, int timeoutMs = 45000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "serverPlaylistEdit",
            ["account"] = account,
            ["id"] = id,
            ["action"] = "reorder",
            ["name"] = name,
            ["currentCount"] = currentCount,
            ["songIds"] = songIds.ToList(),
        }, timeoutMs).ConfigureAwait(false);
        if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            throw new InvalidOperationException(error.GetString());
    }

    public async Task<IReadOnlyList<string>> RequestServerPlaylistCoversAsync(string account, string id, int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "serverPlaylistCovers",
            ["account"] = account,
            ["id"] = id,
        }, timeoutMs).ConfigureAwait(false);
        var keys = new List<string>();
        if (root.TryGetProperty("coverKeys", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) keys.Add(item.GetString() ?? "");
            }
        }
        return keys;
    }

    public async Task<IReadOnlyList<NowPlayingEntryDto>> RequestNowPlayingAsync(
        int timeoutMs = 10000, CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "nowPlaying",
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var list = new List<NowPlayingEntryDto>();
        if (root.TryGetProperty("entries", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (!item.TryGetProperty("track", out var trackEl) || trackEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                var track = TrackDto.From(trackEl);
                if (string.IsNullOrWhiteSpace(track.Key)) continue;
                list.Add(new NowPlayingEntryDto
                {
                    Account = item.TryGetProperty("account", out var ac) ? ac.GetString() ?? "" : "",
                    ServerName = item.TryGetProperty("serverName", out var sn) ? sn.GetString() ?? "" : "",
                    PlayerName = item.TryGetProperty("playerName", out var pn) ? pn.GetString() ?? "" : "",
                    Username = item.TryGetProperty("username", out var un) ? un.GetString() ?? "" : "",
                    MinutesAgo = item.TryGetProperty("minutesAgo", out var ma) && ma.TryGetInt32(out var mv) ? Math.Max(0, mv) : 0,
                    Track = track,
                });
            }
        }
        return list;
    }

    public async Task PlayHandoffAsync(string trackKey, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playHandoff",
            ["key"] = trackKey,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
    }

    public async Task<(string Url, string Id)> CreateShareAsync(
        string trackKey,
        long? expiresMs = null,
        string? shareBaseUrl = null,
        bool savePublicAddress = false,
        int timeoutMs = 20000)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "createShare",
            ["key"] = trackKey,
        };
        if (expiresMs is > 0) payload["expiresMs"] = expiresMs.Value;
        if (!string.IsNullOrWhiteSpace(shareBaseUrl)) payload["shareBaseUrl"] = shareBaseUrl.Trim();
        if (savePublicAddress) payload["savePublicAddress"] = true;
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        var url = JsonText(root, "url");
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException(AuroraWinUI.Core.LocalizationService.Get("Share failed"));
        }
        return (url, JsonText(root, "id"));
    }

    public async Task<int> SetRatingAsync(string trackKey, int rating, int timeoutMs = 15000)
    {
        if (rating < 0 || rating > 5)
            throw new ArgumentOutOfRangeException(nameof(rating), "Rating must be between 0 and 5.");
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "setRating",
            ["key"] = trackKey,
            ["rating"] = rating,
        };
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return Math.Clamp(Int(root, "rating"), 0, 5);
    }

    public async Task<TrackPage> RequestServerPlaylistTracksAsync(string account, string id, bool refresh = false, int timeoutMs = 30000)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "serverPlaylistTracks",
            ["account"] = account,
            ["id"] = id,
        };
        if (refresh) payload["refresh"] = true;
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        var tracks = new List<TrackDto>();
        if (root.TryGetProperty("tracks", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in array.EnumerateArray()) tracks.Add(TrackDto.From(element));
        }
        var total = root.TryGetProperty("total", out var totalElement) && totalElement.TryGetInt32(out var count)
            ? count : tracks.Count;
        return new TrackPage { Tracks = tracks, Total = total };
    }

    public Task MovePlaylistSongAsync(string name, int from, int to) =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playlistMove",
            ["name"] = name,
            ["from"] = from,
            ["to"] = to,
        });

    public Task EditPlaylistAsync(string action, string name, string newName = "") =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playlistEdit",
            ["action"] = action,
            ["name"] = name,
            ["newName"] = newName,
        });

    public async Task<IReadOnlyList<PlaylistInfo>> RequestPlaylistsAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "playlists" }, timeoutMs)
            .ConfigureAwait(false);
        var result = new List<PlaylistInfo>();
        if (root.TryGetProperty("playlists", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                result.Add(new PlaylistInfo
                {
                    Name = item.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? "" : "",
                    Count = item.TryGetProperty("count", out var countElement) && countElement.TryGetInt32(out var count) ? count : 0,
                });
            }
        }
        return result;
    }

    public Task AddToPlaylistAsync(string playlist, IReadOnlyList<string> keys) =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playlistAdd",
            ["playlist"] = playlist,
            ["keys"] = keys,
        });

    public Task ToggleFavoriteAsync(string key) => SendAsync("favorite", ("key", key));

    public async Task<(int Added, int Skipped)> FavoriteBatchAsync(IReadOnlyList<string> keys, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "favoriteBatch",
            ["keys"] = keys.ToArray(),
        }, timeoutMs);
        return (Int(root, "added"), Int(root, "skipped"));
    }

    public async Task<int> UnfavoriteBatchAsync(IReadOnlyList<string> keys, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "unfavoriteBatch",
            ["keys"] = keys.ToArray(),
        }, timeoutMs);
        return Int(root, "removed");
    }

    public async Task<IReadOnlyList<TrackVersionInfo>> GetTrackDownloadVersionsAsync(
        string key, int timeoutMs = 10000, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return Array.Empty<TrackVersionInfo>();
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "trackDownloadVersions",
            ["key"] = key,
        }, timeoutMs, cancellationToken);
        return TrackDto.ReadVersions(root);
    }

    public async Task<DownloadBatchResult> DownloadBatchDetailedAsync(
        IReadOnlyList<string> keys, string? quality = null, int timeoutMs = 600000, CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "downloadBatch",
            ["keys"] = keys.ToArray(),
        };
        if (!string.IsNullOrWhiteSpace(quality))
        {
            payload["quality"] = quality.Trim();
        }
        var root = await RequestAsync(payload, timeoutMs, cancellationToken);
        return new DownloadBatchResult
        {
            Downloaded = Int(root, "downloaded"),
            LyricsSaved = Int(root, "lyricsSaved"),
            Skipped = Int(root, "skipped"),
            Failed = Int(root, "failed"),
            Directory = root.TryGetProperty("directory", out var dirProp) && dirProp.ValueKind == JsonValueKind.String ? dirProp.GetString() ?? "" : "",
            SavedPath = root.TryGetProperty("savedPath", out var savedProp) && savedProp.ValueKind == JsonValueKind.String ? savedProp.GetString() ?? "" : "",
            Error = root.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String ? errProp.GetString() ?? "" : "",
            ErrorCode = root.TryGetProperty("errorCode", out var codeProp) && codeProp.ValueKind == JsonValueKind.String ? codeProp.GetString() ?? "" : "",
        };
    }

    public async Task<(int Downloaded, int LyricsSaved, int Skipped, int Failed, string Directory, string Error)> DownloadBatchAsync(
        IReadOnlyList<string> keys, int timeoutMs = 600000)
    {
        var r = await DownloadBatchDetailedAsync(keys, null, timeoutMs);
        return (r.Downloaded, r.LyricsSaved, r.Skipped, r.Failed, r.Directory, r.Error);
    }

    public Task PlayNextAsync(string key) =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "playNext",
            ["key"] = key,
            ["trackKey"] = key,
        });

    public Task SwitchVersionAsync(string key) =>
        SendPayloadAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "switchVersion",
            ["key"] = key,
        });

    public Task MoveQueueAsync(int from, int to, string? trackKey = null) =>
        SendAsync("queueMove", ("from", from), ("to", to), ("trackKey", trackKey ?? ""));

    public Task RemoveQueueAsync(int index, string? trackKey = null) =>
        SendAsync("queueRemove", ("index", index), ("trackKey", trackKey ?? ""));

    public Task ClearQueueAsync() => SendAsync("queueClear");

    public Task SetVolumeAsync(int value) =>
        SendAsync("volume", ("value", Math.Clamp(value, 0, 100)));

    public async Task AddFolderAsync(string path)
    {
        await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "addFolder",
            ["path"] = path,
        }, 180000).ConfigureAwait(false);
    }

    public Task RemoveFolderAsync(string path) => SendAsync("removeFolder", ("path", path));

    public Task RestoreDefaultsAsync() => SendAsync("restoreDefaults");

    public Task ClearCacheAsync() => SendAsync("clearCache");

    public async Task<TogetherPayload> RequestTogetherStateAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "state",
        }, timeoutMs).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherSetDiscoveryAsync(bool active, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "discover",
            ["active"] = active,
        }, timeoutMs).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherSetServerAsync(string serverUrl, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "setServer",
            ["serverUrl"] = serverUrl,
        }, timeoutMs).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherServerTestResult> TogetherTestServerAsync(string serverUrl, int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "testServer",
            ["serverUrl"] = serverUrl,
        }, timeoutMs).ConfigureAwait(false);
        return TogetherServerTestResult.From(root);
    }

    public async Task<TogetherPayload> TogetherCreateAsync(
        string roomName,
        string nickname,
        int maxMembers,
        string ttlMode,
        string preset,
        string mode = "lan",
        int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "create",
            ["roomName"] = roomName,
            ["nickname"] = nickname,
            ["maxMembers"] = maxMembers,
            ["ttlMode"] = ttlMode,
            ["preset"] = preset,
            ["mode"] = mode,
        }, timeoutMs).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherJoinAsync(
        string invite,
        string nickname,
        string mode = "",
        string lanAddress = "",
        int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "join",
            ["invite"] = invite,
            ["nickname"] = nickname,
            ["mode"] = mode,
            ["lanAddress"] = lanAddress,
        }, timeoutMs).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherLeaveAsync()
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "leave",
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherDissolveAsync()
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "dissolve",
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherResetInviteAsync()
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "resetInvite",
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherSetPermissionsAsync(
        string? preset,
        TogetherRolePermissionsDto? memberPerms = null,
        TogetherRolePermissionsDto? guestPerms = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "setPermissions",
        };
        if (!string.IsNullOrWhiteSpace(preset)) payload["preset"] = preset;
        if (memberPerms is not null) payload["member"] = memberPerms.ToMap();
        if (guestPerms is not null) payload["guest"] = guestPerms.ToMap();
        var root = await RequestAsync(payload, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherKickAsync(string memberId)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "kick",
            ["memberId"] = memberId,
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherTransferHostAsync(string memberId)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "transferHost",
            ["memberId"] = memberId,
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherControlAsync(string kind, long? position = null, int? index = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "control",
            ["kind"] = kind,
        };
        if (position.HasValue) payload["position"] = position.Value.ToString();
        if (index.HasValue) payload["index"] = index.Value;
        var root = await RequestAsync(payload, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherAddTrackAsync(string trackKey, bool playNow = false)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "addTrack",
            ["trackKey"] = trackKey,
            ["playNow"] = playNow,
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherRemoveTrackAsync(int index)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "removeTrack",
            ["index"] = index,
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherSwitchRadioAsync(
        string sourceType,
        string title,
        string subsonicId = "",
        string coverArtId = "",
        string publicStreamUrl = "")
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "switchRadio",
            ["sourceType"] = sourceType,
            ["title"] = title,
            ["subsonicId"] = subsonicId,
            ["coverArtId"] = coverArtId,
            ["publicStreamUrl"] = publicStreamUrl,
        }, 15000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<TogetherPayload> TogetherSendReactionAsync(string text)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "reaction",
            ["text"] = text,
        }, 10000).ConfigureAwait(false);
        return TogetherPayload.From(root);
    }

    public async Task<IReadOnlyList<TogetherTrackPickDto>> TogetherSearchTracksAsync(string query)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = "searchTracks",
            ["query"] = query,
        }, 15000).ConfigureAwait(false);
        var list = new List<TogetherTrackPickDto>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
                list.Add(TogetherTrackPickDto.From(item));
        }
        return list;
    }

    public async Task<IReadOnlyList<TogetherRadioOptionDto>> TogetherGetRadiosAsync(bool serverRadios)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "together",
            ["action"] = serverRadios ? "serverRadios" : "clientRadios",
        }, 15000).ConfigureAwait(false);
        var list = new List<TogetherRadioOptionDto>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
                list.Add(TogetherRadioOptionDto.From(item));
        }
        return list;
    }

    public Task PlayQueueIndexAsync(int index, string? trackKey = null)
    {
        NoteRequestedTrack(trackKey, "queuePlay");
        return SendAsync("queuePlay", ("index", index), ("trackKey", trackKey ?? ""));
    }

    public async Task ScanFoldersAsync()
    {
        await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "scanFolders" }, 120000).ConfigureAwait(false);
    }

    public Task RefreshServerAsync(int timeoutMs = 90000)
    {
        lock (_serverRefreshLock)
        {
            if (_inFlightServerRefresh is { IsCompleted: false } existing)
            {
                return existing;
            }
            var task = RunRefreshServerCoreAsync(timeoutMs);
            _inFlightServerRefresh = task;
            return task;
        }
    }

    private async Task RunRefreshServerCoreAsync(int timeoutMs)
    {
        try
        {
            var root = await RequestAsync(new Dictionary<string, object?> { ["cmd"] = "refreshServer" }, timeoutMs)
                .ConfigureAwait(false);
            ThrowIfError(root);
        }
        finally
        {
            lock (_serverRefreshLock)
            {
                if (_inFlightServerRefresh is { IsCompleted: true })
                {
                    _inFlightServerRefresh = null;
                }
            }
        }
    }

    public async Task<(int Songs, int Albums, long ServerCount)> ScanServerAccountAsync(string key, int timeoutMs = 120000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "scanServerAccount",
            ["key"] = key,
        }, timeoutMs).ConfigureAwait(false);
        ThrowIfError(root);
        return (JsonInt(root, "songs"), JsonInt(root, "albums"), JsonLong(root, "serverCount", -1L));
    }

    public Task TriggerServerSyncCheckAsync(string reason = "poll", bool includePlaylists = false, bool force = false) =>
        SendAsync(
            "checkServerSync",
            ("reason", reason),
            ("includePlaylists", includePlaylists ? "true" : "false"),
            ("force", force ? "true" : "false"));

    // ------------------------------------------------------------------ plugins

    public async Task<PluginsStatePayload> RequestPluginsStateAsync(int timeoutMs = 15000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "list",
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> ImportPluginFileAsync(string path, int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "importFile",
            ["path"] = path,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> ImportPluginFilesAsync(IReadOnlyList<string> paths, int timeoutMs = 45000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "importFiles",
            ["paths"] = paths,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> ExportPluginsBackupAsync(string path, int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "exportBackup",
            ["path"] = path,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> ImportPluginUrlAsync(string url, int timeoutMs = 30000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "importUrl",
            ["url"] = url,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> RefreshPluginSubscriptionsAsync(int timeoutMs = 90000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "refreshSubscriptions",
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> CheckPluginUpdateAsync(string pluginId, int timeoutMs = 25000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "checkUpdate",
            ["pluginId"] = pluginId,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginTestResponse> TestPluginAsync(string pluginId, int timeoutMs = 20000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "test",
            ["pluginId"] = pluginId,
        }, timeoutMs).ConfigureAwait(false);
        return PluginTestResponse.From(root);
    }

    public async Task<PluginsStatePayload> SetPluginEnabledAsync(string pluginId, bool enabled, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "setEnabled",
            ["pluginId"] = pluginId,
            ["enabled"] = enabled,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> MovePluginAsync(string pluginId, int direction, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "move",
            ["pluginId"] = pluginId,
            ["direction"] = direction,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> RemovePluginAsync(string pluginId, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "remove",
            ["pluginId"] = pluginId,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> RemovePluginSubscriptionAsync(string url, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "removeSubscription",
            ["url"] = url,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginsStatePayload> SetAutoResolveWithLxAsync(bool enabled, int timeoutMs = 10000)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "setAutoResolveLx",
            ["enabled"] = enabled,
        }, timeoutMs).ConfigureAwait(false);
        return PluginsStatePayload.From(root);
    }

    public async Task<PluginSearchResponse> SearchPluginsAsync(
        string pluginId,
        string query,
        int page = 1,
        string searchType = "music",
        int timeoutMs = 25000,
        int? pluginTimeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "search",
            ["pluginId"] = pluginId,
            ["query"] = query,
            ["page"] = page,
            ["searchType"] = searchType,
        };
        if (pluginTimeoutMs.HasValue && pluginTimeoutMs.Value > 0)
        {
            payload["timeoutMs"] = pluginTimeoutMs.Value;
        }
        var root = await RequestAsync(payload, timeoutMs, cancellationToken).ConfigureAwait(false);
        return PluginSearchResponse.From(root);
    }

    public async Task<IReadOnlyList<PluginTrackDto>> RequestPluginHotTracksAsync(
        bool force = false,
        int limit = 24,
        int timeoutMs = 9000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "hotTracks",
            ["force"] = force,
            ["limit"] = limit,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var items = new List<PluginTrackDto>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray()) items.Add(PluginTrackDto.From(el));
        }
        return items;
    }

    public async Task<IReadOnlyList<PluginTopListDto>> RequestPluginTopListsAsync(
        string pluginId,
        int timeoutMs = 8000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "topLists",
            ["pluginId"] = pluginId,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var items = new List<PluginTopListDto>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray()) items.Add(PluginTopListDto.From(el));
        }
        return items;
    }

    public async Task<IReadOnlyList<PluginTrackDto>> RequestPluginTopListDetailAsync(
        string pluginId,
        PluginTopListDto topList,
        int page = 1,
        int timeoutMs = 9000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "topListDetail",
            ["pluginId"] = pluginId,
            ["topListId"] = topList.Id,
            ["title"] = topList.Title,
            ["rawJson"] = topList.RawJson,
            ["page"] = page,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        var items = new List<PluginTrackDto>();
        if (root.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray()) items.Add(PluginTrackDto.From(el));
        }
        return items;
    }

    public async Task<PluginDownloadResponse> DownloadPluginTrackAsync(
        PluginTrackDto track,
        string quality = "standard",
        int timeoutMs = 120000,
        CancellationToken cancellationToken = default)
    {
        var root = await RequestAsync(new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "download",
            ["pluginId"] = track.PluginId,
            ["pluginName"] = track.PluginName,
            ["trackId"] = track.Id,
            ["trackKey"] = track.Key,
            ["title"] = track.Title,
            ["artist"] = track.Artist,
            ["album"] = track.Album,
            ["artworkUrl"] = track.ArtworkUrl,
            ["durationMs"] = track.DurationMs,
            ["sourceHint"] = track.SourceHint,
            ["rawJson"] = track.RawJson,
            ["quality"] = quality,
        }, timeoutMs, cancellationToken).ConfigureAwait(false);
        return PluginDownloadResponse.From(root);
    }

    public async Task<PluginPlayResponse> PlayPluginTrackAsync(
        PluginTrackDto track,
        IReadOnlyList<PluginTrackDto>? queue = null,
        string quality = "standard",
        int timeoutMs = 25000)
    {
        var payload = new Dictionary<string, object?>
        {
            ["cmd"] = "plugins",
            ["action"] = "play",
            ["pluginId"] = track.PluginId,
            ["pluginName"] = track.PluginName,
            ["trackId"] = track.Id,
            ["trackKey"] = track.Key,
            ["title"] = track.Title,
            ["artist"] = track.Artist,
            ["album"] = track.Album,
            ["artworkUrl"] = track.ArtworkUrl,
            ["durationMs"] = track.DurationMs,
            ["sourceHint"] = track.SourceHint,
            ["rawJson"] = track.RawJson,
            ["quality"] = quality,
        };
        if (queue is not null && queue.Count > 0)
        {
            payload["queue"] = queue.Take(100).Select(t => new Dictionary<string, object?> { ["key"] = t.Key }).ToArray();
        }
        var root = await RequestAsync(payload, timeoutMs).ConfigureAwait(false);
        return PluginPlayResponse.From(root);
    }

    private static string JsonText(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static int JsonInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    private static long JsonLong(JsonElement root, string name, long fallback = 0L) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : fallback;

    private static bool JsonBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public Task SendAsync(string command, params (string Name, object? Value)[] arguments)
    {
        var payload = new Dictionary<string, object?> { ["cmd"] = command };
        foreach (var (name, value) in arguments) payload[name] = value;
        return SendPayloadAsync(payload);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _running = false;
        FailPending();
        var process = _process;
        _process = null;
        var job = _job;
        _job = null;
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    using var deadline = new CancellationTokenSource(750);
                    var token = deadline.Token;
                    var quit = Task.Run(() => WriteFrameAsync(process, "{\"cmd\":\"shutdown\"}", token));
                    if (!quit.Wait(800)) deadline.Cancel();
                    if (!process.WaitForExit(2000)) process.Kill();
                }
            }
            catch
            {
                try { process.Kill(); } catch { }
            }
            process.Dispose();
        }
        job?.Dispose();
    }
}
