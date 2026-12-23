using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Single source of truth for the 8-column song table geometry and toggleable column state.
/// Both the fixed table header in CollectionView and every SongRow in TableMode read their
/// ColumnDefinitions from here so columns stay pixel-aligned as columns are toggled.
/// </summary>
public static class SongTableColumns
{
    public const string Index = "index";
    public const string Title = "title";
    public const string Artist = "artist";
    public const string Album = "album";
    public const string Format = "format";
    public const string Plays = "plays";
    public const string Duration = "duration";
    public const string Favorite = "favorite";

    public sealed record Definition(string Key, string Label, string EnLabel, bool CanHide, GridLength Width)
    {
        public string LocalizedLabel()
        {
            if (EnLabel == "#") return "#";
            var translated = LocalizationService.Get(EnLabel);
            if (!string.Equals(translated, EnLabel, StringComparison.Ordinal)) return translated;
            return LocalizationService.IsChinese ? Label : EnLabel;
        }
    }

    public static readonly IReadOnlyList<Definition> All = new Definition[]
    {
        new(Index, "#", "#", false, new GridLength(40, GridUnitType.Pixel)),
        new(Title, "歌名", "Title", false, new GridLength(2.5, GridUnitType.Star)),
        new(Artist, "艺人", "Artist", true, new GridLength(1.25, GridUnitType.Star)),
        new(Album, "专辑", "Album", true, new GridLength(1.35, GridUnitType.Star)),
        new(Format, "格式", "Format", true, new GridLength(108, GridUnitType.Pixel)),
        new(Plays, "播放次数", "Plays", true, new GridLength(76, GridUnitType.Pixel)),
        new(Duration, "时长", "Duration", true, new GridLength(60, GridUnitType.Pixel)),
        new(Favorite, "收藏", "Favorite", true, new GridLength(48, GridUnitType.Pixel)),
    };

    /// <summary>Broadcasts column preference changes so every cached CollectionView stays in sync.</summary>
    public static event Action<IReadOnlyCollection<string>>? Changed;

    public static void NotifyChanged(IReadOnlyCollection<string> hiddenColumns) =>
        Changed?.Invoke(hiddenColumns);

    public static bool IsVisible(string key, IReadOnlySet<string> hidden) =>
        key is Index or Title || !hidden.Contains(key);

    /// <summary>Applies shared widths to an 8-column Grid, collapsing hidden columns to 0px.</summary>
    public static void ApplyWidths(Grid grid, IReadOnlySet<string> hidden)
    {
        if (grid.ColumnDefinitions.Count != All.Count) return;
        for (var i = 0; i < All.Count; i++)
        {
            var col = All[i];
            grid.ColumnDefinitions[i].Width = IsVisible(col.Key, hidden)
                ? col.Width
                : new GridLength(0, GridUnitType.Pixel);
        }
    }
}
