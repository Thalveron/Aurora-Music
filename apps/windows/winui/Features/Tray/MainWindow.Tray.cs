using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Ambient;
using AuroraWinUI.Features.Home;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Together;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Shell;

public sealed partial class MainWindow
{
    private bool ShouldCloseToTray() =>
        _playbackSettings?.CloseToTray ?? StartupThemeService.Current.CloseToTray;

    private void HideToTrayCore(string reason)
    {
        if (IsCleaningUp) return;
        try
        {
            if (_tray is null)
            {
                InitializeTray();
            }
            var trayReady = _tray?.EnsureRegistered() == true;
            _userHiddenToTray = true;
            try
            {
                ResetTitleBarButtonStates();
            }
            catch (Exception resetEx)
            {
                AppLogger.Warn("MainWindow.Tray", $"ResetTitleBarButtonStates before hide failed (reason={reason})", resetEx);
            }

            try
            {
                AppWindow.Hide();
            }
            catch (Exception hideEx)
            {
                AppLogger.Warn("MainWindow.Tray", $"AppWindow.Hide failed (reason={reason}); falling back to ShowWindow(SW_HIDE)", hideEx);
                if (_hwnd != IntPtr.Zero)
                {
                    ShowWindow(_hwnd, SW_HIDE);
                }
            }

            try
            {
                UpdateUiActive();
            }
            catch (Exception activeEx)
            {
                AppLogger.Warn("MainWindow.Tray", $"UpdateUiActive after hide failed (reason={reason})", activeEx);
            }

            AppLogger.Diag(
                "MainWindow.Tray",
                $"Minimized to tray (reason={reason}, trayRegistered={trayReady}, settingsLoaded={_playbackSettings is not null})");
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", $"HideToTrayCore failed (reason={reason})", ex);
        }
    }

    private void ToggleTrayWindow()
    {
        if (IsCleaningUp) return;
        try
        {
            if (AppWindow.IsVisible)
            {
                HideToTrayCore("TrayToggle");
            }
            else
            {
                _userHiddenToTray = false;
                BringWindowToForegroundCore();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Tray", "ToggleTrayWindow failed", ex);
        }
    }


    // ------------------------------------------------------------------ chrome

    private int _cleanedUp;
    private int _uiCleanedUp;

    internal bool IsCleaningUp => System.Threading.Volatile.Read(ref _cleanedUp) != 0;

    private bool TryEnqueueIfAlive(
        Action action,
        Microsoft.UI.Dispatching.DispatcherQueuePriority priority = Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal)
    {
        if (IsCleaningUp) return false;
        var dq = DispatcherQueue;
        if (dq is null) return false;
        try
        {
            return dq.TryEnqueue(priority, () =>
            {
                if (IsCleaningUp) return;
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    AppLogger.Fatal("MainWindow.Dispatch", "Unhandled exception in DispatcherQueue callback", ex);
                    AppLogger.Flush();
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Dispatch", "TryEnqueue skipped during teardown", ex);
            return false;
        }
    }

    private TrayMenuWindow? _trayMenu;

    private void InitializeTray()
    {
        if (_tray is not null) return;
        _tray = new NativeTrayIcon();
        _tray.ShowRequested += RestoreAndActivateWindow;
        _tray.ContextMenuRequested += (x, y) => TryEnqueueIfAlive(() => ShowTrayMenuAt(x, y));
        _tray.UpdateTooltip(_state.Track?.Title);
    }

    private TrayMenuWindow? EnsureTrayMenu()
    {
        if (IsCleaningUp) return null;
        if (_trayMenu is not null) return _trayMenu;
        try
        {
            var menu = new TrayMenuWindow(_palette);
            menu.PreviousRequested += () => RequestRelativeTrackSwitch(-1);
            menu.PlayPauseRequested += () => _ = SafeSendCommandAsync("toggle");
            menu.NextRequested += () => RequestRelativeTrackSwitch(+1);
            menu.FavoriteToggleRequested += () => _ = ToggleCurrentTrackFavoriteFromTrayAsync();
            menu.PlayModeCycleRequested += () => _ = CyclePlayModeFromTrayAsync();
            menu.MuteToggleRequested += () => _ = ToggleMuteFromTrayAsync();
            menu.VolumeChanged += (vol, isFinal) => _ = ApplyTrayVolumeAsync(vol, isFinal);
            menu.DesktopLyricsToggleRequested += () => _ = ToggleDesktopLyricsFromTrayAsync();
            menu.ShowMainWindowRequested += RestoreAndActivateWindow;
            menu.SettingsRequested += () =>
            {
                RestoreAndActivateWindow();
                TryEnqueueIfAlive(() => NavigateMainRoute("settings"));
            };
            menu.ExitRequested += RequestExit;
            _trayMenu = menu;
            return menu;
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", "Failed to create TrayMenuWindow", ex);
            return null;
        }
    }

    private void ShowTrayMenuAt(int screenX, int screenY)
    {
        if (IsCleaningUp) return;
        var menu = EnsureTrayMenu();
        if (menu is null) return;
        menu.ApplyTheme(_palette);
        SyncTrayMenuState();
        menu.ShowAt(screenX, screenY);
    }

    private void SyncTrayMenuState()
    {
        _tray?.UpdateTooltip(_state.Track?.Title);
        _trayMenu?.UpdateState(
            isPlaying: _state.Playing,
            trackTitle: _state.Track?.Title,
            trackArtist: _state.Track?.Artist,
            isFavorite: _state.Track?.IsFavorite == true,
            hasTrack: _state.Track is not null,
            loopMode: _state.Loop,
            shuffle: _state.Shuffle,
            volume: _state.Volume,
            desktopLyricsOn: _desktopLyrics is not null);
    }

    private void SyncTrayMenuOptimisticTrack(string? title, string? artist)
    {
        _tray?.UpdateTooltip(title);
        _trayMenu?.UpdateState(
            isPlaying: _state.Playing,
            trackTitle: title,
            trackArtist: artist,
            isFavorite: _state.Track?.IsFavorite == true,
            hasTrack: !string.IsNullOrWhiteSpace(title),
            loopMode: _state.Loop,
            shuffle: _state.Shuffle,
            volume: _state.Volume,
            desktopLyricsOn: _desktopLyrics is not null);
    }

    private async Task ToggleCurrentTrackFavoriteFromTrayAsync()
    {
        try
        {
            var track = _state.Track;
            if (track is null || string.IsNullOrWhiteSpace(track.Key) || _backend is null) return;
            var nextFav = !track.IsFavorite;
            BarFavoriteIcon.Glyph = nextFav ? "\uEB52" : "\uEB51";
            BarFavoriteIcon.Foreground = new SolidColorBrush(nextFav ? _palette.Accent : _palette.Muted);
            _trayMenu?.UpdateState(
                _state.Playing, track.Title, track.Artist, nextFav, true,
                _state.Loop, _state.Shuffle, _state.Volume, _desktopLyrics is not null);
            await _backend.ToggleFavoriteAsync(track.Key);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", "Toggle favorite failed", ex);
        }
    }

    private async Task CyclePlayModeFromTrayAsync()
    {
        try
        {
            if (_backend is null) return;
            if (_state.Shuffle)
            {
                await SafeSendCommandAsync("shuffle", ("value", false));
                await SafeSendCommandAsync("loop", ("value", "OFF"));
            }
            else if (_state.Loop == "OFF")
            {
                await SafeSendCommandAsync("loop", ("value", "ALL"));
            }
            else if (_state.Loop == "ALL")
            {
                await SafeSendCommandAsync("loop", ("value", "ONE"));
            }
            else
            {
                await SafeSendCommandAsync("loop", ("value", "ALL"));
                await SafeSendCommandAsync("shuffle", ("value", true));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", "Cycle play mode failed", ex);
        }
    }

    private async Task ToggleMuteFromTrayAsync()
    {
        try
        {
            if (_backend is null) return;
            if (_state.Volume > 0)
            {
                _lastVolume = _state.Volume;
                await _backend.SendAsync("volume", ("value", 0));
            }
            else
            {
                await _backend.SendAsync("volume", ("value", Math.Max(1, _lastVolume)));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", "Toggle mute failed", ex);
        }
    }

    private async Task ApplyTrayVolumeAsync(int value, bool isFinal)
    {
        try
        {
            if (_backend is null) return;
            var clamped = Math.Clamp(value, 0, 100);
            _pendingVolume = clamped;
            if (isFinal)
            {
                _volumeGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp()
                    + (long)(System.Diagnostics.Stopwatch.Frequency * 0.35);
            }
            _updatingVolume = true;
            VolumeSlider.Value = clamped;
            _updatingVolume = false;
            VolumeIcon.Glyph = clamped == 0 ? "\uE74F" : "\uE767";
            await _backend.SendAsync("volume", ("value", clamped));
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", "Tray volume update failed", ex);
        }
    }

    private async Task ToggleDesktopLyricsFromTrayAsync()
    {
        try
        {
            var next = _desktopLyrics is null;
            await _settingsStore.PatchAsync("overlay", next, SettingsChangeKind.Overlay | SettingsChangeKind.Lyrics);
            await SyncDesktopLyricsAsync(next);
            if (SettingsPanel.Visibility == Visibility.Visible) BuildLyricsSettingsPage();
            _trayMenu?.UpdateDesktopLyricsState(_desktopLyrics is not null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Tray", "Toggle desktop lyrics failed", ex);
        }
    }

    /// <summary>One-shot safeguard after initial XAML load so cold start lands in the foreground.</summary>
    private void EnsureInitialForegroundOnce()
    {
        if (_initialForegroundEnsured || IsCleaningUp || _userHiddenToTray || _hwnd == IntPtr.Zero) return;
        try
        {
            if (!AppWindow.IsVisible) return;
            if (GetForegroundWindow() == _hwnd && !IsIconic(_hwnd))
            {
                _initialForegroundEnsured = true;
                return;
            }
            _initialForegroundEnsured = true;
            BringWindowToForegroundCore();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Startup", "EnsureInitialForegroundOnce failed", ex);
        }
    }

    /// <summary>
    /// Ensures the main window is shown, un-minimized, brought to the top of the Z-order and focused.
    /// Uses a brief AttachThreadInput handoff only when another thread currently owns foreground lock.
    /// </summary>
    private void BringWindowToForegroundCore()
    {
        if (IsCleaningUp) return;
        try
        {
            AppWindow.Show(true);
            if (AppWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }
            if (_hwnd != IntPtr.Zero)
            {
                ShowWindow(_hwnd, IsIconic(_hwnd) ? SW_RESTORE : SW_SHOWNORMAL);
                BringWindowToTop(_hwnd);
                var foregroundOk = SetForegroundWindow(_hwnd);
                if (!foregroundOk || GetForegroundWindow() != _hwnd)
                {
                    var currentFg = GetForegroundWindow();
                    var fgThread = currentFg != IntPtr.Zero ? GetWindowThreadProcessId(currentFg, out _) : 0u;
                    var myThread = GetCurrentThreadId();
                    var attached = fgThread != 0 && fgThread != myThread && AttachThreadInput(myThread, fgThread, true);
                    try
                    {
                        BringWindowToTop(_hwnd);
                        SetForegroundWindow(_hwnd);
                        SetActiveWindow(_hwnd);
                    }
                    finally
                    {
                        if (attached) AttachThreadInput(myThread, fgThread, false);
                    }
                    if (GetForegroundWindow() != _hwnd)
                    {
                        // Non-sticky topmost nudge to clear Z-order suppression without leaving the window pinned.
                        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                        SetWindowPos(_hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                        SetForegroundWindow(_hwnd);
                    }
                }
            }
            Activate();
            ResetTitleBarButtonStates();
            TryEnqueueIfAlive(() => ResetTitleBarButtonStates(),
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
            UpdateUiActive();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Tray", "BringWindowToForegroundCore failed", ex);
        }
    }

    /// <summary>Restores the main window from hidden or minimized state and brings it to foreground.</summary>
    public void RestoreAndActivateWindow()
    {
        TryEnqueueIfAlive(() =>
        {
            _userHiddenToTray = false;
            BringWindowToForegroundCore();
        });
    }

    /// <summary>Performs a true application exit (only triggered by tray Exit or upgrade signal).</summary>
    public void RequestExit()
    {
        if (IsCleaningUp) return;
        var dq = DispatcherQueue;
        if (dq is null)
        {
            CleanupOnExit();
            return;
        }
        if (!dq.TryEnqueue(() =>
        {
            if (IsCleaningUp) return;
            _allowClose = true;
            CleanupOnExit();
            try { Close(); }
            catch (Exception ex) { AppLogger.Warn("Shutdown", "Window close failed", ex); }
            ScheduleDeferredApplicationExit();
        }))
        {
            CleanupOnExit();
        }
    }

    private void ScheduleDeferredApplicationExit()
    {
        try
        {
            DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { Application.Current.Exit(); }
                catch (Exception ex) { AppLogger.Warn("Shutdown", "Deferred Application.Exit failed", ex); }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Shutdown", "Enqueue deferred exit failed", ex);
        }
    }

    /// <summary>Idempotent shutdown cleanup: removes tray icon and terminates backend child process.</summary>
    private static void CleanupStep(string name, Action action)
    {
        try { action(); }
        catch (Exception ex) { AppLogger.Warn("Shutdown", name, ex); }
    }

    private void CleanupUiResourcesOnUiThread()
    {
        if (System.Threading.Interlocked.Exchange(ref _uiCleanedUp, 1) != 0) return;
        CleanupStep("Detach UI events", DetachLifecycleEvents);
        CleanupStep("Restore WndProc", UninstallWindowHooks);
        CleanupStep("HomeView", () => _homeView?.MarkClosed());
        CleanupStep("NowPlayingView", () => _nowPlayingView?.CleanupForExit());
        CleanupStep("TogetherView", () => _togetherView?.CleanupForExit());
        CleanupStep("AmbientView", () => _ambientView?.CleanupForExit());
        CleanupStep("Library sync", () => _serverSyncTimer?.Stop());
        CleanupStep("Handoff poll", () => _handoffTimer?.Stop());
        CleanupStep("Home debounce", () => _homeRefreshDebounceTimer?.Stop());
        CleanupStep("Recessed anim", () => _recessedAnimTimer?.Stop());
        CleanupStep("Lyric patch", () => _lyricPatchTimer?.Stop());
        CleanupStep("EQ patch", () => _eqPatchTimer?.Stop());
        CleanupStep("Track switch debounce", () =>
        {
            var cts = _trackSwitchDebounceCts;
            _trackSwitchDebounceCts = null;
            cts?.Cancel();
            cts?.Dispose();
        });
        CleanupStep("Uploads", () => _uploadTimer?.Stop());
        CleanupStep("Watchdog", () => _uiWatchdogTimer?.Stop());
        CleanupStep("Volume", () => _volumeTimer?.Stop());
        CleanupStep("Sleep timer", () => _sleepTimer?.Stop());
        CleanupStep("Global toast", () => _globalToastTimer?.Stop());
        CleanupStep("Global hotkeys", UnregisterGlobalHotkeys);
        var lyrics = _desktopLyrics;
        _desktopLyrics = null;
        CleanupStep("Desktop lyrics", () => lyrics?.Close());
        var trayMenu = _trayMenu;
        _trayMenu = null;
        CleanupStep("Tray menu", () => trayMenu?.CloseForExit());
    }

    public void CleanupOnExit()
    {
        var firstCaller = System.Threading.Interlocked.Exchange(ref _cleanedUp, 1) == 0;
        var dq = DispatcherQueue;
        var onUiThread = false;
        if (dq is not null)
        {
            try { onUiThread = dq.HasThreadAccess; }
            catch (Exception ex) { AppLogger.Warn("Shutdown", "HasThreadAccess check failed", ex); }
        }

        if (onUiThread)
        {
            CleanupUiResourcesOnUiThread();
        }
        else if (dq is not null && System.Threading.Volatile.Read(ref _uiCleanedUp) == 0)
        {
            CleanupStep("Queue UI cleanup", () => dq.TryEnqueue(CleanupUiResourcesOnUiThread));
        }

        if (!firstCaller) return;

        CleanupStep("Detach non-UI events", DetachBackendAndStoreEvents);
        CleanupStep("Playback snapshot", () =>
        {
            var len = _state.Length > 0 ? _state.Length : (_state.Track?.DurationMs ?? _restoredDurationMs);
            var pos = _state.Position > 0 ? _state.Position : _restoredPositionMs;
            PersistLastPlaybackSnapshot(_state, pos, len, force: true);
        });
        CleanupStep("Instance pipe", Program.StopPipeServer);
        var tray = System.Threading.Interlocked.Exchange(ref _tray, null);
        CleanupStep("Tray", () => tray?.Dispose());
        CleanupStep("Backend", _backend.Dispose);
    }


}
