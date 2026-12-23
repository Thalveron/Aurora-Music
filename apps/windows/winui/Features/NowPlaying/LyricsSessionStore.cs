using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>
/// Single shared lyric color state published by NowPlayingView / LyricsSessionStore
/// and consumed directly by DesktopLyricsWindow so both views always match 1:1.
/// </summary>
public readonly record struct LyricColorState(
    Color ActiveLitColor,
    Color UnsungBaseColor,
    Color HighlightGlowColor,
    Color DesktopLitColor = default,
    Color DesktopUnsungColor = default,
    Color DesktopGlowColor = default)
{
    public Color EffectiveDesktopLit => DesktopLitColor.A > 0 ? DesktopLitColor : ActiveLitColor;
    public Color EffectiveDesktopUnsung => DesktopUnsungColor.A > 0 ? DesktopUnsungColor : UnsungBaseColor;
    public Color EffectiveDesktopGlow => DesktopGlowColor.A > 0 ? DesktopGlowColor : HighlightGlowColor;

    public static LyricColorState Default => new(
        LuminousPalette.Default.SungColor,
        LuminousPalette.Default.UnsungActiveColor,
        LuminousPalette.Default.SweepEdgeColor,
        LuminousPalette.Default.DesktopSungColor,
        LuminousPalette.Default.DesktopUnsungColor,
        LuminousPalette.Default.DesktopGlowColor);

    public static Color DeriveGlow(Color lit)
    {
        static byte Lift(byte c) => (byte)Math.Clamp((int)Math.Round(c + (255 - c) * 0.28), 0, 255);
        return Color.FromArgb(255, Lift(lit.R), Lift(lit.G), Lift(lit.B));
    }

    public static LyricColorState FromRgb(int sungRgb, int unsungRgb)
    {
        var lit = Color.FromArgb(255, (byte)((sungRgb >> 16) & 0xFF), (byte)((sungRgb >> 8) & 0xFF), (byte)(sungRgb & 0xFF));
        var unsung = Color.FromArgb(205, (byte)((unsungRgb >> 16) & 0xFF), (byte)((unsungRgb >> 8) & 0xFF), (byte)(unsungRgb & 0xFF));
        var glow = DeriveGlow(lit);
        return new LyricColorState(lit, unsung, glow, lit, unsung, glow);
    }
}

/// <summary>
/// Single shared source of truth for lyrics across NowPlayingView, Full-Window Playing,
/// the bottom PlayerBar single-line lyric, and DesktopLyricsWindow.
/// Keeps server/local lyrics separate from online-matched lyrics so disabling online matching
/// restores original lyrics in 0ms without re-fetching.
/// </summary>
public sealed class LyricsSessionStore
{
    private BackendClient? _backend;
    private int _trackGen;
    private int _onlineGen;
    private int _colorGen;
    private string _colorCoverKey = "";
    private string _pendingVersionSwitchKey = "";
    private long _lastPosition;
    private long _lastLength;

    public LyricColorState ColorState { get; private set; } = LyricColorState.Default;

    public string TrackKey { get; private set; } = "";
    public IReadOnlyList<CueDto> ServerCues { get; private set; } = Array.Empty<CueDto>();
    public IReadOnlyList<CueDto> OnlineCues { get; private set; } = Array.Empty<CueDto>();
    public bool ServerLoaded { get; private set; }
    public bool OnlineLoaded { get; private set; }
    public bool UseOnline { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsSavingToggle { get; private set; }
    public bool OnlineMatchFailed { get; private set; }
    public bool LoadFailed { get; private set; }
    public int CurrentLineIndex { get; private set; } = -1;

    public IReadOnlyList<CueDto> ActiveCues =>
        UseOnline && OnlineCues.Count > 0 ? OnlineCues : ServerCues;

    public bool ActiveIsOnline => UseOnline && OnlineCues.Count > 0;

    public string CurrentLineText =>
        CurrentLineIndex >= 0 && CurrentLineIndex < ActiveCues.Count
            ? (ActiveCues[CurrentLineIndex].Text?.Trim() ?? "")
            : "";

    /// <summary>Fired when track, cues, online mode, or loading/error state changes.</summary>
    public event Action? CuesChanged;

    /// <summary>Fired when CurrentLineIndex changes.</summary>
    public event Action? LineChanged;

    /// <summary>Fired when the active lyric palette (ActiveLitColor / UnsungBaseColor / HighlightGlowColor) changes.</summary>
    public event Action? ColorsChanged;

    public void UpdateColors(LyricColorState next)
    {
        if (next == ColorState) return;
        ColorState = next;
        ColorsChanged?.Invoke();
    }

    /// <summary>
    /// Ensures ColorState stays synchronized with the active cover and player lyric settings
    /// even when NowPlayingView has not been opened yet.
    /// </summary>
    public async Task SyncColorsFromCoverAsync(string coverKey, string coverPath, PlaybackSettingsDto? settings, bool force = false)
    {
        var follow = settings?.PlayerLyricFollowCover != false;
        var isLuminous = !string.Equals(settings?.PlayerLyricStyle, "DEFAULT", StringComparison.OrdinalIgnoreCase);
        var key = $"{coverKey}|{follow}|{isLuminous}|{settings?.PlayerLyricSung}|{settings?.PlayerLyricUnsung}";
        if (!force && key == _colorCoverKey) return;
        _colorCoverKey = key;
        var gen = ++_colorGen;

        if (!follow)
        {
            var sungRgb = settings?.PlayerLyricSung >= 0 ? settings.PlayerLyricSung : 0xFFFFFF;
            var unsungRgb = settings?.PlayerLyricUnsung >= 0 ? settings.PlayerLyricUnsung : 0xA8B6C8;
            UpdateColors(LyricColorState.FromRgb(sungRgb, unsungRgb));
            return;
        }

        if (isLuminous)
        {
            var pal = await LuminousPaletteExtractor.ExtractAsync(coverPath);
            if (gen != _colorGen) return;
            UpdateColors(new LyricColorState(
                pal.SungColor,
                pal.UnsungActiveColor,
                pal.SweepEdgeColor,
                pal.DesktopSungColor,
                pal.DesktopUnsungColor,
                pal.DesktopGlowColor));
        }
        else
        {
            var pal = await CoverPaletteExtractor.ExtractAsync(coverPath);
            if (gen != _colorGen) return;
            UpdateColors(new LyricColorState(
                pal.LyricSungColor,
                pal.LyricUnsungColor,
                pal.SweepGlowColor ?? LyricColorState.DeriveGlow(pal.LyricSungColor),
                pal.DesktopSungColor,
                pal.DesktopUnsungColor,
                LyricColorState.DeriveGlow(pal.DesktopSungColor)));
        }
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
    }

    public void PrepareTrackSwitch(string trackKey, bool deferFetch = false)
    {
        if (string.IsNullOrWhiteSpace(trackKey) || trackKey == TrackKey) return;
        TrackKey = trackKey;
        _lastPosition = 0;
        _lastLength = 0;
        ServerCues = Array.Empty<CueDto>();
        OnlineCues = Array.Empty<CueDto>();
        ServerLoaded = false;
        OnlineLoaded = false;
        OnlineMatchFailed = false;
        LoadFailed = false;
        CurrentLineIndex = -1;
        var gen = ++_trackGen;
        _onlineGen++;
        IsLoading = true;
        CuesChanged?.Invoke();
        LineChanged?.Invoke();
        _ = LoadInitialLyricsAsync(trackKey, UseOnline, gen, deferFetch ? 65 : 0);
    }

    /// <summary>
    /// Marks the next track key change as a same-song quality switch so existing lyrics,
    /// current line highlight, and scroll position stay seamlessly intact without flashing.
    /// </summary>
    public void PrepareVersionSwitch(string targetKey)
    {
        if (string.IsNullOrWhiteSpace(targetKey)) return;
        _pendingVersionSwitchKey = targetKey;
    }

    public void UpdateFromState(BackendState state)
    {
        var key = state.Track?.Key ?? "";
        _lastPosition = state.Position;
        _lastLength = state.Length;

        if (key != TrackKey)
        {
            var isSameTrackVersionSwitch = !string.IsNullOrWhiteSpace(key) &&
                !string.IsNullOrWhiteSpace(TrackKey) &&
                (state.VersionSwitch || string.Equals(key, _pendingVersionSwitchKey, StringComparison.Ordinal));
            if (isSameTrackVersionSwitch)
            {
                TrackKey = key;
                if (string.Equals(key, _pendingVersionSwitchKey, StringComparison.Ordinal))
                {
                    _pendingVersionSwitchKey = "";
                }
                RecomputeLineIndex(state.Position, notifyAlways: false);
                return;
            }
            _pendingVersionSwitchKey = "";
            TrackKey = key;
            ServerCues = Array.Empty<CueDto>();
            OnlineCues = Array.Empty<CueDto>();
            ServerLoaded = false;
            OnlineLoaded = false;
            UseOnline = state.TrackOnlineLyrics;
            OnlineMatchFailed = false;
            LoadFailed = false;
            CurrentLineIndex = -1;
            var gen = ++_trackGen;
            _onlineGen++;

            if (string.IsNullOrWhiteSpace(key))
            {
                IsLoading = false;
                CuesChanged?.Invoke();
                LineChanged?.Invoke();
                return;
            }

            IsLoading = true;
            CuesChanged?.Invoke();
            LineChanged?.Invoke();
            _ = LoadInitialLyricsAsync(key, UseOnline, gen);
            return;
        }

        if (!IsSavingToggle && state.TrackOnlineLyrics != UseOnline)
        {
            UseOnline = state.TrackOnlineLyrics;
            OnlineMatchFailed = false;
            if (UseOnline && !OnlineLoaded && !string.IsNullOrWhiteSpace(key))
            {
                IsLoading = true;
                CuesChanged?.Invoke();
                _ = FetchOnlineOnlyAsync(key, _trackGen, ++_onlineGen);
            }
            else
            {
                RecomputeLineIndex(state.Position, notifyAlways: true);
                CuesChanged?.Invoke();
            }
            return;
        }

        RecomputeLineIndex(state.Position, notifyAlways: false);
    }

    public void SyncPosition(double positionMs)
    {
        RecomputeLineIndex((long)positionMs, notifyAlways: false);
    }

    public double ComputeActiveProgress(double positionMs, long trackLengthMs) =>
        LyricSweepHelper.ComputeLineProgress(ActiveCues, CurrentLineIndex, positionMs,
            trackLengthMs > 0 ? trackLengthMs : _lastLength);

    /// <summary>
    /// Clears cached online lyrics (preserving ServerCues intact) so updated lyric sources
    /// or global online-lyrics toggle immediately re-query on the active track.
    /// </summary>
    public void InvalidateOnlineCache()
    {
        OnlineCues = Array.Empty<CueDto>();
        OnlineLoaded = false;
        OnlineMatchFailed = false;
        if (UseOnline && !string.IsNullOrWhiteSpace(TrackKey))
        {
            IsLoading = true;
            CuesChanged?.Invoke();
            _ = FetchOnlineOnlyAsync(TrackKey, _trackGen, ++_onlineGen);
        }
        else
        {
            RecomputeLineIndex(_lastPosition, notifyAlways: true);
            CuesChanged?.Invoke();
        }
    }

    public async Task ToggleOnlineAsync()
    {
        if (_backend is null || IsSavingToggle || string.IsNullOrWhiteSpace(TrackKey)) return;
        var key = TrackKey;
        var target = !UseOnline;
        IsSavingToggle = true;
        UseOnline = target;
        OnlineMatchFailed = false;

        if (!target)
        {
            // Instant 0ms restore to cached server/local lyrics.
            IsLoading = !ServerLoaded;
            RecomputeLineIndex(_lastPosition, notifyAlways: true);
            CuesChanged?.Invoke();
            try
            {
                await _backend.SetTrackOnlineLyricsAsync(key, false);
                if (!ServerLoaded && key == TrackKey)
                {
                    await FetchServerOnlyAsync(key, _trackGen);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("LyricsSessionStore.ToggleOnlineAsync", $"Restore server lyrics failed for {key}", ex);
            }
            finally
            {
                IsSavingToggle = false;
                CuesChanged?.Invoke();
            }
            return;
        }

        // Turning ON online match: use cached online cues immediately if available, else fetch online-only.
        if (OnlineLoaded)
        {
            OnlineMatchFailed = OnlineCues.Count == 0;
            RecomputeLineIndex(_lastPosition, notifyAlways: true);
            CuesChanged?.Invoke();
        }
        else
        {
            IsLoading = true;
            CuesChanged?.Invoke();
        }

        try
        {
            await _backend.SetTrackOnlineLyricsAsync(key, true);
            if (!OnlineLoaded && key == TrackKey)
            {
                await FetchOnlineOnlyAsync(key, _trackGen, ++_onlineGen);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("LyricsSessionStore.ToggleOnlineAsync", $"Enable online lyrics failed for {key}", ex);
            if (key == TrackKey)
            {
                UseOnline = false;
                OnlineMatchFailed = true;
            }
        }
        finally
        {
            IsSavingToggle = false;
            IsLoading = false;
            CuesChanged?.Invoke();
        }
    }

    private async Task LoadInitialLyricsAsync(string key, bool preferOnline, int gen, int delayMs = 0)
    {
        if (_backend is null) return;
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs);
                if (gen != _trackGen || key != TrackKey) return;
            }
            // Always load server/local original lyrics so turning off online match restores instantaneously.
            var serverTask = FetchServerWithRetryAsync(key, gen);
            if (preferOnline)
            {
                var sourceGeneration = _onlineGen;
                var onlineTask = _backend.RequestLyricResultAsync(key, mode: "online");
                var (onlineCues, _) = await onlineTask;
                if (gen != _trackGen || key != TrackKey) return;
                if (sourceGeneration != _onlineGen)
                {
                    var fallback = await serverTask;
                    if (gen == _trackGen && key == TrackKey) { ServerCues = fallback; ServerLoaded = true; CuesChanged?.Invoke(); }
                    return;
                }
                OnlineCues = onlineCues;
                OnlineLoaded = true;
                OnlineMatchFailed = onlineCues.Count == 0;
                if (onlineCues.Count > 0)
                {
                    IsLoading = false;
                    RecomputeLineIndex(_lastPosition, notifyAlways: true);
                    CuesChanged?.Invoke();
                }
                var serverCues = await serverTask;
                if (gen != _trackGen || key != TrackKey) return;
                ServerCues = serverCues;
                ServerLoaded = true;
                IsLoading = false;
                RecomputeLineIndex(_lastPosition, notifyAlways: true);
                CuesChanged?.Invoke();
            }
            else
            {
                var serverCues = await serverTask;
                if (gen != _trackGen || key != TrackKey) return;
                ServerCues = serverCues;
                ServerLoaded = true;
                IsLoading = false;
                RecomputeLineIndex(_lastPosition, notifyAlways: true);
                CuesChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("LyricsSessionStore.LoadInitialLyricsAsync", $"Initial lyrics load failed for {key}", ex);
            if (gen == _trackGen && key == TrackKey)
            {
                IsLoading = false;
                LoadFailed = ActiveCues.Count == 0;
                CuesChanged?.Invoke();
            }
        }
    }

    private async Task<IReadOnlyList<CueDto>> FetchServerWithRetryAsync(string key, int gen)
    {
        if (_backend is null) return Array.Empty<CueDto>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var (result, _) = await _backend.RequestLyricResultAsync(key, mode: "server");
                if (gen != _trackGen || key != TrackKey) return Array.Empty<CueDto>();
                // An empty list is a valid response for instrumental/lyric-less tracks; do not blind-retry.
                return result;
            }
            catch (Exception ex) when (attempt == 0)
            {
                AppLogger.Warn("LyricsSessionStore.FetchServerWithRetryAsync", $"Transient error fetching lyrics for {key}, retrying once: {ex.Message}");
                await Task.Delay(300);
                if (gen != _trackGen || key != TrackKey) return Array.Empty<CueDto>();
            }
        }
        return Array.Empty<CueDto>();
    }

    private async Task FetchServerOnlyAsync(string key, int gen)
    {
        var cues = await FetchServerWithRetryAsync(key, gen);
        if (gen != _trackGen || key != TrackKey) return;
        ServerCues = cues;
        ServerLoaded = true;
        IsLoading = false;
        RecomputeLineIndex(_lastPosition, notifyAlways: true);
        CuesChanged?.Invoke();
    }

    private async Task FetchOnlineOnlyAsync(string key, int trackGen, int onlineGen)
    {
        if (_backend is null) return;
        try
        {
            var (cues, _) = await _backend.RequestLyricResultAsync(key, mode: "online");
            if (trackGen != _trackGen || onlineGen != _onlineGen || key != TrackKey) return;
            OnlineCues = cues;
            OnlineLoaded = true;
            OnlineMatchFailed = cues.Count == 0;
            IsLoading = false;
            RecomputeLineIndex(_lastPosition, notifyAlways: true);
            CuesChanged?.Invoke();
        }
        catch (Exception ex)
        {
            AppLogger.Error("LyricsSessionStore.FetchOnlineOnlyAsync", $"Online lyrics fetch failed for {key}", ex);
            if (trackGen == _trackGen && onlineGen == _onlineGen && key == TrackKey)
            {
                OnlineMatchFailed = true;
                IsLoading = false;
                CuesChanged?.Invoke();
            }
        }
    }

    private void RecomputeLineIndex(long positionMs, bool notifyAlways)
    {
        var cues = ActiveCues;
        var next = -1;
        for (var i = 0; i < cues.Count; i++)
        {
            if (cues[i].At < 0) continue;
            if (cues[i].At <= positionMs) next = i;
            else break;
        }
        if (next != CurrentLineIndex || notifyAlways)
        {
            CurrentLineIndex = next;
            LineChanged?.Invoke();
        }
    }
}
