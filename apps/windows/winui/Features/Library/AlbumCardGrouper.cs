using System;
using System.Collections.Generic;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Home;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Shared album-card normalization, deduplication, and track-count helpers used by
/// HomeView and CollectionView so every album grid follows identical grouping &amp; merge-count rules.
/// </summary>
public static class AlbumCardGrouper
{
    public static string CleanMeta(string? raw)
    {
        var s = raw?.Trim() ?? "";
        if (s.Length == 0
            || s.Equals("[Unknown Album]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
            || s.Equals("未知专辑", StringComparison.Ordinal)
            || s.Equals("未知艺术家", StringComparison.Ordinal)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        return s;
    }

    public static string EffectiveArtist(TrackDto track)
    {
        var albumArtist = CleanMeta(track.AlbumArtist);
        return albumArtist.Length > 0 ? albumArtist : CleanMeta(track.Artist);
    }

    public static (string ArtistKey, string RawAlbumKey, string DisplayAlbumKey) GroupKey(TrackDto track)
    {
        var artist = EffectiveArtist(track);
        var rawAlbum = CleanMeta(track.Album);
        var displayAlbum = rawAlbum.Length > 0 ? rawAlbum : (track.Title?.Trim() ?? "");
        return (artist.ToLowerInvariant(), rawAlbum.ToLowerInvariant(), displayAlbum.ToLowerInvariant());
    }

    public static string CountKey(string rawAlbum, string artist) =>
        $"{rawAlbum.Trim().ToLowerInvariant()}|{artist.Trim().ToLowerInvariant()}";

    public static int ResolveDisplayTrackCount(
        string rawAlbum,
        string artist,
        int fallbackGroupCount,
        IReadOnlyDictionary<string, int>? albumTrackCounts)
    {
        if (rawAlbum.Length > 0 && albumTrackCounts is not null
            && albumTrackCounts.TryGetValue(CountKey(rawAlbum, artist), out var exactCount)
            && exactCount > 0)
        {
            return exactCount;
        }
        return fallbackGroupCount;
    }
}
