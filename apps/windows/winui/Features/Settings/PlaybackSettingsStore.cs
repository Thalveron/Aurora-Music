using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Settings;

[Flags]
public enum SettingsChangeKind
{
    None = 0,
    General = 1 << 0,
    Playback = 1 << 1,
    Lyrics = 1 << 2,
    LyricSources = 1 << 3,
    Shortcuts = 1 << 4,
    Overlay = 1 << 5,
    Appearance = 1 << 6,
    LibraryView = 1 << 7,
    CoverSources = 1 << 8,
    All = General | Playback | Lyrics | LyricSources | Shortcuts | Overlay | Appearance | LibraryView | CoverSources,
}

/// <summary>
/// Single source of truth for PlaybackSettingsDto in the WinUI client.
/// All settings pages and overlay/player controls mutate through this store so a single
/// broadcast keeps NowPlayingView, Full-Window Playing, DesktopLyricsWindow, Bottom Mini-Lyric,
/// Shortcuts, and Settings Previews in sync.
/// </summary>
public sealed class PlaybackSettingsStore
{
    private BackendClient? _backend;

    public PlaybackSettingsDto? Current { get; private set; }

    public event Action<PlaybackSettingsDto, SettingsChangeKind>? SettingsChanged;

    public void Configure(BackendClient backend)
    {
        _backend = backend;
    }

    public async Task<PlaybackSettingsDto?> LoadAsync(bool force = false, SettingsChangeKind notifyKind = SettingsChangeKind.All)
    {
        if (_backend is null) return Current;
        if (!force && Current is not null) return Current;
        try
        {
            var loaded = await _backend.RequestPlaybackSettingsAsync();
            Publish(loaded, notifyKind);
            return loaded;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.LoadAsync", "Failed loading playback settings", ex);
            return Current;
        }
    }

    public async Task<PlaybackSettingsDto?> PatchAsync(string key, object? value, SettingsChangeKind? kind = null)
    {
        return await PatchAsync(new Dictionary<string, object?> { [key] = value }, kind ?? InferKind(key));
    }

    public async Task<PlaybackSettingsDto?> PatchAsync(Dictionary<string, object?> values, SettingsChangeKind? kind = null)
    {
        if (_backend is null) return Current;
        var resolvedKind = kind ?? InferKind(values.Keys);
        try
        {
            var updated = await _backend.PatchPlaybackSettingsAsync(values);
            Publish(updated, resolvedKind);
            return updated;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.PatchAsync", $"Failed patching [{string.Join(",", values.Keys)}]", ex);
            return Current;
        }
    }

    public async Task<PlaybackSettingsDto?> SetLyricSourcesAsync(List<LyricSourceDto> sources)
    {
        if (_backend is null) return Current;
        try
        {
            var updated = await _backend.SetLyricSourcesAsync(sources);
            Publish(updated, SettingsChangeKind.LyricSources | SettingsChangeKind.Lyrics);
            return updated;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.SetLyricSourcesAsync", "Failed updating lyric sources", ex);
            return Current;
        }
    }

    public async Task<PlaybackSettingsDto?> SetCoverSourcesAsync(List<CoverSourceDto> sources)
    {
        if (_backend is null) return Current;
        try
        {
            var updated = await _backend.SetCoverSourcesAsync(sources);
            Publish(updated, SettingsChangeKind.CoverSources | SettingsChangeKind.Lyrics);
            return updated;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.SetCoverSourcesAsync", "Failed updating cover sources", ex);
            return Current;
        }
    }

    public async Task<PlaybackSettingsDto?> SetShortcutAsync(string id, string combo)
    {
        if (_backend is null) return Current;
        try
        {
            var updated = await _backend.SetShortcutAsync(id, combo);
            Publish(updated, SettingsChangeKind.Shortcuts);
            return updated;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.SetShortcutAsync", $"Failed setting shortcut '{id}'", ex);
            return Current;
        }
    }

    public async Task<PlaybackSettingsDto?> ResetShortcutsAsync()
    {
        if (_backend is null) return Current;
        try
        {
            var updated = await _backend.ResetShortcutsAsync();
            Publish(updated, SettingsChangeKind.Shortcuts);
            return updated;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.ResetShortcutsAsync", "Failed resetting shortcuts", ex);
            return Current;
        }
    }

    public async Task<PlaybackSettingsDto?> SetShortcutsBatchAsync(Dictionary<string, string> shortcuts)
    {
        if (_backend is null) return Current;
        try
        {
            var updated = await _backend.SetShortcutsBatchAsync(shortcuts);
            Publish(updated, SettingsChangeKind.Shortcuts);
            return updated;
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.SetShortcutsBatchAsync", "Failed applying shortcut preset", ex);
            return Current;
        }
    }

    public void Publish(PlaybackSettingsDto settings, SettingsChangeKind kind = SettingsChangeKind.All)
    {
        Current = settings;
        try
        {
            SettingsChanged?.Invoke(settings, kind);
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaybackSettingsStore.Publish", "SettingsChanged subscriber failed", ex);
        }
    }

    private static SettingsChangeKind InferKind(IEnumerable<string> keys)
    {
        var result = SettingsChangeKind.None;
        foreach (var key in keys) result |= InferKind(key);
        return result == SettingsChangeKind.None ? SettingsChangeKind.General : result;
    }

    private static SettingsChangeKind InferKind(string key) => key switch
    {
        "overlay" or "overlayLocked" or "overlayFontSize" or "overlayLyricsStyle"
            or "overlayBackgroundOpacity" or "overlayTextOpacity" or "overlayX" or "overlayY"
            or "overlayLyricFollowCover" or "sung" or "unsung"
            => SettingsChangeKind.Overlay | SettingsChangeKind.Lyrics,
        "playerLyricStyle" or "autoScroll" or "lyricWaveAnimation" or "lyricAlign" or "playerLyricFontSize"
            or "playerLyricSpacing" or "playerLyricSung" or "playerLyricUnsung"
            or "playerLyricFollowCover" or "onlineLyrics" or "onlineArtwork"
            => SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay,
        "crossfadeEnabled" or "crossfadeSeconds" or "audioDevice" or "outputMode"
            or "exclusive" or "mpv"
            => SettingsChangeKind.Playback,
        "globalCoverBackground"
            => SettingsChangeKind.Appearance,
        "mergeVersions" or "versionPreference"
            => SettingsChangeKind.LibraryView,
        _ => SettingsChangeKind.General,
    };
}
