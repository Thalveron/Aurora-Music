using System;
using System.Collections.Generic;
using System.Text.Json;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

public sealed class RadioStationDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string ArtworkUrl { get; init; } = "";
    public string Tags { get; init; } = "";
    public string Homepage { get; init; } = "";
    public string Language { get; init; } = "";
    public string Codec { get; init; } = "";
    public int Bitrate { get; init; }

    public static RadioStationDto From(JsonElement element) => new()
    {
        Id = Text(element, "id"),
        Name = Text(element, "name"),
        Url = Text(element, "url"),
        ArtworkUrl = Text(element, "artworkUrl"),
        Tags = Text(element, "tags"),
        Homepage = Text(element, "homepage"),
        Language = Text(element, "language"),
        Codec = Text(element, "codec"),
        Bitrate = Int(element, "bitrate"),
    };

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
}

public sealed class PodcastShowDto
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public string ArtworkUrl { get; init; } = "";
    public string FeedUrl { get; init; } = "";
    public string Genre { get; init; } = "";
    public string Category { get; init; } = "";
    public int EpisodeCount { get; init; }

    public static PodcastShowDto From(JsonElement element) => new()
    {
        Id = Text(element, "id"),
        Title = Text(element, "title"),
        Author = Text(element, "author"),
        Description = Text(element, "description"),
        ArtworkUrl = Text(element, "artworkUrl"),
        FeedUrl = Text(element, "feedUrl"),
        Genre = Text(element, "genre"),
        Category = Text(element, "category"),
        EpisodeCount = Int(element, "episodeCount"),
    };

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
}

public sealed class PodcastEpisodeDto
{
    public string Id { get; init; } = "";
    public string ShowId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string AudioUrl { get; init; } = "";
    public string ArtworkUrl { get; init; } = "";
    public long PublishedAt { get; init; }
    public long DurationMs { get; init; }

    public static PodcastEpisodeDto From(JsonElement element) => new()
    {
        Id = Text(element, "id"),
        ShowId = Text(element, "showId"),
        Title = Text(element, "title"),
        Description = Text(element, "description"),
        AudioUrl = Text(element, "audioUrl"),
        ArtworkUrl = Text(element, "artworkUrl"),
        PublishedAt = Long(element, "publishedAt"),
        DurationMs = Long(element, "durationMs"),
    };

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;
}

public sealed class ServerRadioDto
{
    public string Account { get; init; } = "";
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Homepage { get; init; } = "";
}

public sealed class ServerPlaylistDto
{
    public string Account { get; init; } = "";
    public string AccountName { get; init; } = "";
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public bool IsPublic { get; init; }
    public IReadOnlyList<string> CoverKeys { get; init; } = Array.Empty<string>();
}

public sealed class RadioPayload
{
    public IReadOnlyList<RadioStationDto> Stations { get; init; } = Array.Empty<RadioStationDto>();
    public IReadOnlyList<PodcastShowDto> Podcasts { get; init; } = Array.Empty<PodcastShowDto>();
    public IReadOnlyList<PodcastEpisodeDto> Episodes { get; init; } = Array.Empty<PodcastEpisodeDto>();
    public string Error { get; init; } = "";
    public int ImportedCount { get; init; }

    public static RadioPayload From(JsonElement root)
    {
        var stations = new List<RadioStationDto>();
        if (root.TryGetProperty("stations", out var stationArray) && stationArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in stationArray.EnumerateArray()) stations.Add(RadioStationDto.From(element));
        }
        var podcasts = new List<PodcastShowDto>();
        if (root.TryGetProperty("podcasts", out var podcastArray) && podcastArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in podcastArray.EnumerateArray()) podcasts.Add(PodcastShowDto.From(element));
        }
        var episodes = new List<PodcastEpisodeDto>();
        if (root.TryGetProperty("episodes", out var episodeArray) && episodeArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in episodeArray.EnumerateArray()) episodes.Add(PodcastEpisodeDto.From(element));
        }
        var error = root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String
            ? errEl.GetString() ?? ""
            : "";
        var importedCount = root.TryGetProperty("importedCount", out var impEl) && impEl.TryGetInt32(out var impVal)
            ? impVal
            : 0;
        return new RadioPayload
        {
            Stations = stations,
            Podcasts = podcasts,
            Episodes = episodes,
            Error = error,
            ImportedCount = importedCount,
        };
    }
}
