using System;
using System.Collections.Generic;
using System.Text.Json;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

public sealed class PluginInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public string SrcUrl { get; init; } = "";
    public string Homepage { get; init; } = "";
    public string Protocol { get; init; } = "UNKNOWN";
    public bool SupportsSearch { get; init; }
    public IReadOnlyList<string> SupportedSearchTypes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SupportedQualities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SupportedSources { get; init; } = Array.Empty<string>();
    public bool Enabled { get; init; }
    public int Priority { get; init; }
    public string SubscriptionUrl { get; init; } = "";
    public string LastError { get; set; } = "";
    public long LastUpdatedAt { get; init; }

    public bool IsLxMusic => string.Equals(Protocol, "LX_MUSIC", StringComparison.OrdinalIgnoreCase);
    public bool IsMusicFree => string.Equals(Protocol, "MUSICFREE", StringComparison.OrdinalIgnoreCase);
    public string ProtocolBadge => IsLxMusic ? "LX" : (IsMusicFree ? "MusicFree" : Protocol);

    public static PluginInfo From(JsonElement el) => new()
    {
        Id = Str(el, "id"),
        Name = Str(el, "name"),
        Version = Str(el, "version"),
        Author = Str(el, "author"),
        Description = Str(el, "description"),
        SrcUrl = Str(el, "srcUrl"),
        Homepage = Str(el, "homepage"),
        Protocol = Str(el, "protocol"),
        SupportsSearch = Bool(el, "supportsSearch"),
        SupportedSearchTypes = StrList(el, "supportedSearchTypes"),
        SupportedQualities = StrList(el, "supportedQualities"),
        SupportedSources = StrList(el, "supportedSources"),
        Enabled = Bool(el, "enabled"),
        Priority = Int(el, "priority"),
        SubscriptionUrl = Str(el, "subscriptionUrl"),
        LastError = Str(el, "lastError"),
        LastUpdatedAt = Long(el, "lastUpdatedAt"),
    };

    internal static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static bool Bool(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static int Int(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;

    internal static long Long(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;

    internal static IReadOnlyList<string> StrList(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                list.Add(s);
        }
        return list;
    }
}

public sealed class PluginSubscriptionInfo
{
    public string Url { get; init; } = "";
    public string Name { get; init; } = "";
    public long LastRefreshedAt { get; init; }
    public int PluginCount { get; init; }
    public string LastError { get; init; } = "";

    public static PluginSubscriptionInfo From(JsonElement el) => new()
    {
        Url = PluginInfo.Str(el, "url"),
        Name = PluginInfo.Str(el, "name"),
        LastRefreshedAt = PluginInfo.Long(el, "lastRefreshedAt"),
        PluginCount = PluginInfo.Int(el, "pluginCount"),
        LastError = PluginInfo.Str(el, "lastError"),
    };
}

public sealed class PluginImportOutcomeInfo
{
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Skipped { get; init; }
    public IReadOnlyList<string> Failed { get; init; } = Array.Empty<string>();
    public bool IsSubscription { get; init; }
    public string SubscriptionUrl { get; init; } = "";
    public bool IsBackup { get; init; }

    public static PluginImportOutcomeInfo? From(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        return new PluginImportOutcomeInfo
        {
            Added = PluginInfo.Int(el, "added"),
            Updated = PluginInfo.Int(el, "updated"),
            Skipped = PluginInfo.Int(el, "skipped"),
            Failed = PluginInfo.StrList(el, "failed"),
            IsSubscription = PluginInfo.Bool(el, "isSubscription"),
            SubscriptionUrl = PluginInfo.Str(el, "subscriptionUrl"),
            IsBackup = PluginInfo.Bool(el, "isBackup"),
        };
    }
}

public sealed class PluginsStatePayload
{
    public bool AutoResolveWithLx { get; init; } = true;
    public string Message { get; init; } = "";
    public string Error { get; init; } = "";
    public IReadOnlyList<PluginInfo> Plugins { get; init; } = Array.Empty<PluginInfo>();
    public IReadOnlyList<PluginSubscriptionInfo> Subscriptions { get; init; } = Array.Empty<PluginSubscriptionInfo>();
    public PluginImportOutcomeInfo? ImportOutcome { get; init; }

    public static PluginsStatePayload From(JsonElement root)
    {
        var plugins = new List<PluginInfo>();
        if (root.TryGetProperty("plugins", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in pArr.EnumerateArray()) plugins.Add(PluginInfo.From(item));
        }
        var subs = new List<PluginSubscriptionInfo>();
        if (root.TryGetProperty("subscriptions", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sArr.EnumerateArray()) subs.Add(PluginSubscriptionInfo.From(item));
        }
        PluginImportOutcomeInfo? outcome = null;
        if (root.TryGetProperty("importOutcome", out var outEl))
        {
            outcome = PluginImportOutcomeInfo.From(outEl);
        }
        return new PluginsStatePayload
        {
            AutoResolveWithLx = !root.TryGetProperty("autoResolveWithLx", out var lx) || lx.ValueKind != JsonValueKind.False,
            Message = PluginInfo.Str(root, "message"),
            Error = PluginInfo.Str(root, "error"),
            Plugins = plugins,
            Subscriptions = subs,
            ImportOutcome = outcome,
        };
    }
}

public sealed class PluginTrackDto
{
    public string Id { get; init; } = "";
    public string Key { get; init; } = "";
    public string PluginId { get; init; } = "";
    public string PluginName { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string ArtworkUrl { get; init; } = "";
    public long DurationMs { get; init; }
    public IReadOnlyList<string> Qualities { get; init; } = Array.Empty<string>();
    public string SourceHint { get; init; } = "";
    public string RawJson { get; init; } = "{}";
    public bool IsFavorite { get; init; }
    public bool IsDownloaded { get; init; }

    public static PluginTrackDto From(JsonElement el) => new()
    {
        Id = PluginInfo.Str(el, "id"),
        Key = PluginInfo.Str(el, "key"),
        PluginId = PluginInfo.Str(el, "pluginId"),
        PluginName = PluginInfo.Str(el, "pluginName"),
        Title = PluginInfo.Str(el, "title"),
        Artist = PluginInfo.Str(el, "artist"),
        Album = PluginInfo.Str(el, "album"),
        ArtworkUrl = PluginInfo.Str(el, "artworkUrl"),
        DurationMs = PluginInfo.Long(el, "durationMs"),
        Qualities = PluginInfo.StrList(el, "qualities"),
        SourceHint = PluginInfo.Str(el, "sourceHint"),
        RawJson = PluginInfo.Str(el, "rawJson"),
        IsFavorite = PluginInfo.Bool(el, "favorite"),
        IsDownloaded = PluginInfo.Bool(el, "downloaded"),
    };
}

public sealed class PluginSearchGroupDto
{
    public string PluginId { get; init; } = "";
    public string PluginName { get; init; } = "";
    public bool IsEnd { get; init; } = true;
    public string Error { get; init; } = "";
    public IReadOnlyList<PluginTrackDto> Items { get; init; } = Array.Empty<PluginTrackDto>();

    public static PluginSearchGroupDto From(JsonElement el)
    {
        var items = new List<PluginTrackDto>();
        if (el.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray()) items.Add(PluginTrackDto.From(item));
        }
        return new PluginSearchGroupDto
        {
            PluginId = PluginInfo.Str(el, "pluginId"),
            PluginName = PluginInfo.Str(el, "pluginName"),
            IsEnd = !el.TryGetProperty("isEnd", out var ie) || ie.ValueKind != JsonValueKind.False,
            Error = PluginInfo.Str(el, "error"),
            Items = items,
        };
    }
}

public sealed class PluginSearchResponse
{
    public string Query { get; init; } = "";
    public string PluginId { get; init; } = "";
    public int Page { get; init; } = 1;
    public IReadOnlyList<PluginSearchGroupDto> Results { get; init; } = Array.Empty<PluginSearchGroupDto>();

    public static PluginSearchResponse From(JsonElement root)
    {
        var groups = new List<PluginSearchGroupDto>();
        if (root.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray()) groups.Add(PluginSearchGroupDto.From(item));
        }
        return new PluginSearchResponse
        {
            Query = PluginInfo.Str(root, "query"),
            PluginId = PluginInfo.Str(root, "pluginId"),
            Page = Math.Max(1, PluginInfo.Int(root, "page")),
            Results = groups,
        };
    }
}

public sealed class PluginPlayResponse
{
    public bool Ok { get; init; }
    public string TrackKey { get; init; } = "";
    public string ResolvedBy { get; init; } = "";
    public string ErrorKind { get; init; } = "";
    public string Error { get; init; } = "";

    public static PluginPlayResponse From(JsonElement root) => new()
    {
        Ok = PluginInfo.Bool(root, "ok"),
        TrackKey = PluginInfo.Str(root, "trackKey"),
        ResolvedBy = PluginInfo.Str(root, "resolvedBy"),
        ErrorKind = PluginInfo.Str(root, "errorKind"),
        Error = PluginInfo.Str(root, "error"),
    };
}

public sealed class PluginDownloadResponse
{
    public bool Ok { get; init; }
    public string Path { get; init; } = "";
    public string Directory { get; init; } = "";
    public bool LyricsSaved { get; init; }
    public string Error { get; init; } = "";
    public string ErrorCode { get; init; } = "";

    public static PluginDownloadResponse From(JsonElement root) => new()
    {
        Ok = PluginInfo.Bool(root, "ok"),
        Path = PluginInfo.Str(root, "path"),
        Directory = PluginInfo.Str(root, "directory"),
        LyricsSaved = PluginInfo.Bool(root, "lyricsSaved"),
        Error = PluginInfo.Str(root, "error"),
        ErrorCode = PluginInfo.Str(root, "errorCode"),
    };
}

public sealed class PluginTopListDto
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string CoverImg { get; init; } = "";
    public string RawJson { get; init; } = "{}";

    public static PluginTopListDto From(JsonElement el) => new()
    {
        Id = PluginInfo.Str(el, "id"),
        Title = PluginInfo.Str(el, "title"),
        Description = PluginInfo.Str(el, "description"),
        CoverImg = PluginInfo.Str(el, "coverImg"),
        RawJson = PluginInfo.Str(el, "rawJson"),
    };
}

public sealed class PluginTestResponse
{
    public string PluginId { get; init; } = "";
    public bool Available { get; init; }
    public string Protocol { get; init; } = "";
    public string Detail { get; init; } = "";
    public long LatencyMs { get; init; }
    public bool RemoteChecked { get; init; }

    public static PluginTestResponse From(JsonElement root) => new()
    {
        PluginId = PluginInfo.Str(root, "pluginId"),
        Available = PluginInfo.Bool(root, "available"),
        Protocol = PluginInfo.Str(root, "protocol"),
        Detail = PluginInfo.Str(root, "detail"),
        LatencyMs = PluginInfo.Long(root, "latencyMs"),
        RemoteChecked = PluginInfo.Bool(root, "remoteChecked"),
    };
}
