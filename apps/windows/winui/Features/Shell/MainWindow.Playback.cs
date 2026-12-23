using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Aurora.WinUI.Controls;
using Aurora.WinUI.Registry;
using Aurora.WinUI.Services;
using Aurora.WinUI.Views;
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

namespace Aurora.WinUI;

public sealed partial class MainWindow
{
    private void RunUiPlaybackWatchdog()
    {
        try
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var presenter = AppWindow.Presenter as OverlappedPresenter;
            var shouldBeActive = AppWindow.IsVisible && presenter?.State != OverlappedPresenterState.Minimized;
            if (shouldBeActive && !_uiActive)
            {
                AppLogger.Diag("UiWatchdog", "Self-healing _uiActive=false while window is visible and not minimized");
                UpdateUiActive();
            }

            // Auto-release stuck slider flags if pointer capture was silently lost (>10s)
            if (_seeking && _seekingSinceTicks > 0 && !PointerActive(PositionSlider) &&
                (now - _seekingSinceTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > 10000.0)
            {
                _seeking = false;
                _seekingSinceTicks = 0;
                AppLogger.Diag("UiWatchdog", $"Auto-released stuck _seeking flag (playing={_state.Playing}, pos={_state.Position})");
            }
            if (_draggingVolume && _draggingVolumeSinceTicks > 0 && !PointerActive(VolumeSlider) &&
                (now - _draggingVolumeSinceTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > 10000.0)
            {
                _draggingVolume = false;
                _draggingVolumeSinceTicks = 0;
                AppLogger.Diag("UiWatchdog", $"Auto-released stuck _draggingVolume flag (vol={_state.Volume})");
            }

            // Reconcile play/pause button glyph against real backend state
            var expectedGlyph = _state.Playing ? "\uE769" : "\uE768";
            if (BarPlayIcon.Glyph != expectedGlyph || HeroPlayIcon.Glyph != expectedGlyph)
            {
                AppLogger.Diag("UiWatchdog",
                    $"Self-healing play icon mismatch: uiGlyph={BarPlayIcon.Glyph}, realPlaying={_state.Playing}, pos={_state.Position}, seeking={_seeking}, uiActive={_uiActive}");
                BarPlayIcon.Glyph = expectedGlyph;
                HeroPlayIcon.Glyph = expectedGlyph;
            }

            // Detect stale state stream while engine reports playing
            if (_uiActive && _state.Playing && _lastStateAppliedTicks > 0)
            {
                var staleMs = (now - _lastStateAppliedTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (staleMs > 2500.0)
                {
                    AppLogger.Diag("UiWatchdog",
                        $"No state update for {staleMs:0}ms while Playing=true (pos={_state.Position}, seeking={_seeking}, draggingVol={_draggingVolume}); nudging backend");
                    _lastStateAppliedTicks = now;
                    _ = _backend.SendAsync("presence", ("value", "ACTIVE"));
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("UiWatchdog", "Watchdog tick error", ex);
        }
    }


    // ------------------------------------------------------------------ commands
    // Instant leading-edge + rapid-burst coalesced track switching:
    // - First click dispatches immediately (0ms delay) and optimistically updates bottom bar,
    //   NowPlaying, lyrics, and desktop lyrics in sync.
    // - Rapid consecutive clicks advance the optimistic target immediately on every click while
    //   coalescing backend playIndex dispatches by 55ms so libmpv only loads the final song.
    // - Stale backend state ticks for the old/intermediate track are suppressed until the target
    //   track arrives (or guard expires), eliminating the visible title/lyrics bounce-back jitter.
    private readonly System.Threading.SemaphoreSlim _trackSwitchLock = new(1, 1);
    private System.Threading.CancellationTokenSource? _trackSwitchDebounceCts;
    private int _pendingSwitchQueueIndex = -1;
    private string _pendingSwitchTargetKey = "";
    private string _pendingSwitchOldKey = "";
    private long _pendingSwitchGuardUntilTicks;
    private long _lastSwitchClickTicks;
    private string _pendingSwitchFallbackCmd = "";
    private long _trackSwitchSeq;

    internal bool ShouldSuppressStaleTrackState(BackendState state)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_pendingSwitchGuardUntilTicks <= 0 || now >= _pendingSwitchGuardUntilTicks)
        {
            if (_pendingSwitchGuardUntilTicks > 0)
            {
                _pendingSwitchQueueIndex = -1;
                _pendingSwitchTargetKey = "";
                _pendingSwitchOldKey = "";
                _pendingSwitchGuardUntilTicks = 0;
            }
            return false;
        }

        var incomingKey = state.Track?.Key ?? "";
        if (_pendingSwitchQueueIndex >= 0)
        {
            var arrived = state.QueueIndex == _pendingSwitchQueueIndex
                || (!string.IsNullOrEmpty(_pendingSwitchTargetKey)
                    && string.Equals(incomingKey, _pendingSwitchTargetKey, StringComparison.Ordinal));
            if (arrived)
            {
                _pendingSwitchQueueIndex = -1;
                _pendingSwitchTargetKey = "";
                _pendingSwitchOldKey = "";
                _pendingSwitchGuardUntilTicks = 0;
                return false;
            }
            return true;
        }

        if (!string.IsNullOrEmpty(_pendingSwitchOldKey))
        {
            if (!string.Equals(incomingKey, _pendingSwitchOldKey, StringComparison.Ordinal))
            {
                _pendingSwitchOldKey = "";
                _pendingSwitchGuardUntilTicks = 0;
                return false;
            }
            return true;
        }

        return false;
    }

    private void RequestRelativeTrackSwitch(int delta)
    {
        if (_backend is null) return;
        try
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var msSinceLastClick = _lastSwitchClickTicks > 0
                ? (now - _lastSwitchClickTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                : 9999.0;
            var isRapidBurst = msSinceLastClick < 220.0 || (_pendingSwitchGuardUntilTicks > now);
            _lastSwitchClickTicks = now;

            var queue = _state.Queue;
            var sliceCount = queue?.Count ?? 0;
            var totalCount = Math.Max(_state.QueueCount, sliceCount);
            var previousWouldSeekToStart = delta < 0 && !isRapidBurst && _state.Position > 3000;
            var canIndexJump = totalCount > 1 && !previousWouldSeekToStart;

            QueueItem? targetTrack = null;
            if (canIndexJump)
            {
                var baseIdx = _pendingSwitchQueueIndex >= 0 && _pendingSwitchQueueIndex < totalCount
                    ? _pendingSwitchQueueIndex
                    : (_state.QueueIndex >= 0 && _state.QueueIndex < totalCount ? _state.QueueIndex : 0);
                var rawNext = baseIdx + delta;
                int nextIdx;
                if (string.Equals(_state.Loop, "OFF", StringComparison.OrdinalIgnoreCase))
                {
                    if (rawNext < 0 || rawNext >= totalCount) return;
                    nextIdx = rawNext;
                }
                else
                {
                    nextIdx = rawNext % totalCount;
                    if (nextIdx < 0) nextIdx += totalCount;
                }
                _pendingSwitchQueueIndex = nextIdx;
                _pendingSwitchFallbackCmd = delta >= 0 ? "next" : "previous";

                if (queue is not null)
                {
                    targetTrack = queue.FirstOrDefault(q => q.Index == nextIdx);
                }
                _pendingSwitchTargetKey = targetTrack?.Key ?? "";
                _pendingSwitchOldKey = "";
                _pendingSwitchGuardUntilTicks = now + (long)(System.Diagnostics.Stopwatch.Frequency * 1.2);
            }
            else
            {
                _pendingSwitchQueueIndex = -1;
                _pendingSwitchTargetKey = "";
                _pendingSwitchFallbackCmd = delta >= 0 ? "next" : "previous";
                if (!previousWouldSeekToStart)
                {
                    _pendingSwitchOldKey = _state.Track?.Key ?? "";
                    _pendingSwitchGuardUntilTicks = now + (long)(System.Diagnostics.Stopwatch.Frequency * 0.9);
                }
                else
                {
                    _pendingSwitchOldKey = "";
                    _pendingSwitchGuardUntilTicks = 0;
                }
            }

            if (targetTrack is not null)
            {
                ApplyOptimisticTrackPreview(targetTrack, isRapidBurst);
            }

            try
            {
                _trackSwitchDebounceCts?.Cancel();
                _trackSwitchDebounceCts?.Dispose();
            }
            catch { }
            var cts = new System.Threading.CancellationTokenSource();
            _trackSwitchDebounceCts = cts;
            var seq = System.Threading.Interlocked.Increment(ref _trackSwitchSeq);
            var delayMs = isRapidBurst ? 55 : 0;
            _ = ExecuteDebouncedTrackSwitchAsync(seq, _pendingSwitchQueueIndex, _pendingSwitchTargetKey, _pendingSwitchFallbackCmd, delayMs, cts.Token);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.RequestRelativeTrackSwitch", "Switch scheduling failed", ex);
        }
    }

    private void ApplyOptimisticTrackPreview(QueueItem track, bool deferLyricsFetch)
    {
        var title = !string.IsNullOrWhiteSpace(track.Title) ? track.Title : T("未在播放", "Not playing");
        var artist = string.IsNullOrWhiteSpace(track.Artist) ? "" : track.Artist;
        BarTitle.Text = title;
        BarArtist.Text = artist;
        HeroTitle.Text = title;
        HeroArtist.Text = artist;
        HeroAlbum.Text = track.Album ?? "";
        NowPlayingHint.Text = !string.IsNullOrWhiteSpace(track.Title) ? T("当前：", "Now: ") + track.Title : "";

        if (track.DurationMs > 0)
        {
            PositionSlider.IsEnabled = true;
            DurationText.Text = FormatTime(track.DurationMs);
            PositionText.Text = "0:00";
            _updatingPosition = true;
            PositionSlider.Maximum = Math.Max(1, track.DurationMs);
            PositionSlider.Value = 0;
            _updatingPosition = false;
        }
        else
        {
            PositionText.Text = "0:00";
        }

        _nowPlayingView?.ApplyOptimisticTrack(track);
        if (!string.IsNullOrWhiteSpace(track.Key))
        {
            _lyricsStore.PrepareTrackSwitch(track.Key, deferFetch: deferLyricsFetch);
            SyncBarLyricFromStore();
        }
        _desktopLyrics?.ApplyOptimisticTrack(title, artist);
        SyncTrayMenuOptimisticTrack(track.Title, artist);
    }

    private async Task ExecuteDebouncedTrackSwitchAsync(long seq, int targetIndex, string targetKey, string fallbackCmd, int delayMs, System.Threading.CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, ct);
            }
            if (ct.IsCancellationRequested || seq != System.Threading.Interlocked.Read(ref _trackSwitchSeq)) return;

            await _trackSwitchLock.WaitAsync(ct);
            try
            {
                if (ct.IsCancellationRequested || seq != System.Threading.Interlocked.Read(ref _trackSwitchSeq)) return;
                if (targetIndex >= 0)
                {
                    _backend.NoteRequestedTrack(targetKey, "relativeSwitch");
                    await _backend.SendAsync("playIndex", ("index", targetIndex), ("trackKey", targetKey));
                }
                else if (!string.IsNullOrEmpty(fallbackCmd))
                {
                    await _backend.SendAsync(fallbackCmd);
                }
            }
            finally
            {
                _trackSwitchLock.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ExecuteDebouncedTrackSwitchAsync", $"Switch failed (idx={targetIndex}, cmd={fallbackCmd})", ex);
        }
    }

    private async Task SafeSendCommandAsync(string command, params (string Key, object? Value)[] args)
    {
        try
        {
            if (_backend is not null) await _backend.SendAsync(command, args);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.SafeSendCommandAsync", $"Command '{command}' failed", ex);
        }
    }

    private async void TogglePlay_Click(object sender, RoutedEventArgs e) => await SafeSendCommandAsync("toggle");
    private void Previous_Click(object sender, RoutedEventArgs e) => RequestRelativeTrackSwitch(-1);
    private void Next_Click(object sender, RoutedEventArgs e) => RequestRelativeTrackSwitch(+1);

    private async void Shuffle_Click(object sender, RoutedEventArgs e) =>
        await SafeSendCommandAsync("shuffle", ("value", !_state.Shuffle));

    private async void Loop_Click(object sender, RoutedEventArgs e)
    {
        var next = _state.Loop switch { "OFF" => "ALL", "ALL" => "ONE", _ => "OFF" };
        await SafeSendCommandAsync("loop", ("value", next));
    }

    private async void Mute_Click(object sender, RoutedEventArgs e)
    {
        try
        {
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
        catch (Exception ex) { AppLogger.Error("MainWindow.Mute_Click", "Mute failed", ex); }
    }

    private NavLocation? _queueReturnLocation;

    private void Queue_Click(object sender, RoutedEventArgs e)
    {
        if (_currentLocation is { Kind: "main", Route: "queue" })
        {
            var target = _queueReturnLocation;
            _queueReturnLocation = null;
            if (target is not null && !(target.Kind == "main" && target.Route == "queue"))
            {
                Navigate(target);
            }
            else
            {
                Navigate(new NavLocation("main", "home"));
            }
            return;
        }
        _queueReturnLocation = _currentLocation is not null
            ? _currentLocation with { ScrollOffset = CaptureCurrentScroll() }
            : new NavLocation("main", "home");
        Navigate(new NavLocation("main", "queue"));
    }

    private void UpdateBarQueueButtonVisual()
    {
        if (BarQueueButton is null || BarQueueIcon is null) return;
        var active = _currentLocation is { Kind: "main", Route: "queue" };
        if (active)
        {
            BarQueueButton.Background = new SolidColorBrush(Color.FromArgb(0x28, _palette.Accent.R, _palette.Accent.G, _palette.Accent.B));
            BarQueueButton.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, _palette.Accent.R, _palette.Accent.G, _palette.Accent.B));
            BarQueueButton.BorderThickness = new Thickness(1);
            BarQueueIcon.Foreground = new SolidColorBrush(_palette.Accent);
        }
        else
        {
            BarQueueButton.Background = new SolidColorBrush(Colors.Transparent);
            BarQueueButton.BorderBrush = new SolidColorBrush(Colors.Transparent);
            BarQueueButton.BorderThickness = new Thickness(0);
            BarQueueIcon.Foreground = new SolidColorBrush(_palette.Muted);
        }
    }


    private string _seekTrack = "";
    private int _seekRevision;
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    private static bool PointerActive(Slider slider) =>
        (slider.PointerCaptures?.Count ?? 0) > 0 || (GetAsyncKeyState(1) & 0x8000) != 0;

    private void PositionSlider_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _seekRevision++;
        _seekTrack = _state.Track?.Key ?? "";
        _seeking = true;
        _seekingSinceTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private async void PositionSlider_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_seeking) return;
        _seeking = false;
        _seekingSinceTicks = 0;
        _seekGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.35);
        try { if (_seekTrack == _state.Track?.Key) await SafeSendCommandAsync("seek", ("position", (long)Math.Round(PositionSlider.Value)), ("trackKey", _seekTrack)); }
        catch (Exception ex) { AppLogger.Error("MainWindow.PositionSlider_PointerReleased", "Seek failed", ex); }
    }

    private async void PositionSlider_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_seeking) return;
        _seeking = false;
        _seekingSinceTicks = 0;
        _seekGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.35);
        try { if (_seekTrack == _state.Track?.Key) await SafeSendCommandAsync("seek", ("position", (long)Math.Round(PositionSlider.Value)), ("trackKey", _seekTrack)); }
        catch (Exception ex) { AppLogger.Error("MainWindow.PositionSlider_PointerCaptureLost", "Seek failed", ex); }
    }

    private async void PositionSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingPosition) return;
        try
        {
            var target = (long)Math.Round(e.NewValue);
            PositionText.Text = FormatTime(target);
            if (!_seeking && Math.Abs(target - _state.Position) > 1500)
            {
                _seekGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.35);
                var revision = ++_seekRevision;
                var trackKey = _state.Track?.Key;
                await Task.Delay(65);
                if (revision == _seekRevision && !_seeking && trackKey != null && trackKey == _state.Track?.Key)
                    await SafeSendCommandAsync("seek", ("position", target), ("trackKey", trackKey));
            }
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.PositionSlider_ValueChanged", "Seek failed", ex); }
    }

    private void VolumeSlider_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _draggingVolume = true;
        _draggingVolumeSinceTicks = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    private async void VolumeSlider_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        try { await CommitBarVolumeAsync(); }
        catch (Exception ex) { AppLogger.Error("MainWindow.VolumeSlider_PointerReleased", "Volume commit failed", ex); }
    }

    private async void VolumeSlider_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        try { if (_draggingVolume) await CommitBarVolumeAsync(); }
        catch (Exception ex) { AppLogger.Error("MainWindow.VolumeSlider_PointerCaptureLost", "Volume commit failed", ex); }
    }

    private async Task CommitBarVolumeAsync()
    {
        if (!_draggingVolume) return;
        _draggingVolume = false;
        _draggingVolumeSinceTicks = 0;
        _volumeTimer?.Stop();
        _volumeGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.35);
        var value = (int)Math.Round(VolumeSlider.Value);
        _pendingVolume = value;
        await _backend.SendAsync("volume", ("value", value));
    }

    private async void VolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updatingVolume) return;
        try
        {
            var value = (int)Math.Round(e.NewValue);
            _pendingVolume = value;
            if (!_draggingVolume)
            {
                _volumeGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 0.35);
                if (_volumeTimer is not null)
                {
                    _volumeTimer.Stop();
                    _volumeTimer.Start();
                }
                return;
            }
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((now - _lastBarVolumeSentTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 35.0)
            {
                _lastBarVolumeSentTicks = now;
                await _backend.SendAsync("volume", ("value", value));
            }
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.VolumeSlider_ValueChanged", "Volume change failed", ex); }
    }

    // ------------------------------------------------------------------ sleep timer

    private DispatcherTimer? _sleepTimer;
    private DateTimeOffset? _sleepTimerEndUtc;
    private bool _sleepTimerStopAfterTrack;
    private int _lastStopAfterCurrentSeq;
    private long _stopAfterCurrentGuardUntilTicks;

    private void SleepTimer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor) return;
        var flyout = new MenuFlyout();
        ThemedDialogs.ApplyFlyoutTheme(flyout);

        var isActive = _sleepTimerEndUtc.HasValue || _sleepTimerStopAfterTrack;

        var offItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Off"),
            Icon = !isActive ? new FontIcon { Glyph = "\uE73E" } : null,
        };
        offItem.Click += (_, _) => CancelSleepTimer();
        flyout.Items.Add(offItem);
        flyout.Items.Add(new MenuFlyoutSeparator());

        int[] presets = { 15, 30, 45, 60 };
        foreach (var minutes in presets)
        {
            var captured = minutes;
            var item = new MenuFlyoutItem
            {
                Text = string.Format(LocalizationService.Get("{0} minutes"), captured),
            };
            item.Click += (_, _) => StartSleepTimerMinutes(captured);
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var afterTrackItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Stop after current track"),
            Icon = _sleepTimerStopAfterTrack ? new FontIcon { Glyph = "\uE73E" } : null,
        };
        afterTrackItem.Click += (_, _) => StartSleepTimerAfterCurrentTrack();
        flyout.Items.Add(afterTrackItem);

        var customItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Custom minutes…"),
        };
        customItem.Click += async (_, _) => await ShowCustomSleepTimerDialogAsync();
        flyout.Items.Add(customItem);

        flyout.ShowAt(anchor);
    }

    private void StartSleepTimerMinutes(int minutes)
    {
        var clamped = Math.Clamp(minutes, 1, 480);
        if (_sleepTimerStopAfterTrack)
        {
            _sleepTimerStopAfterTrack = false;
            _stopAfterCurrentGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 1.2);
            _ = SafeSendCommandAsync("stopAfterCurrent", ("value", false));
        }
        _sleepTimerEndUtc = DateTimeOffset.UtcNow.AddMinutes(clamped);
        EnsureSleepTimerRunning();
        UpdateSleepTimerUi();
    }

    private void StartSleepTimerAfterCurrentTrack()
    {
        _sleepTimerEndUtc = null;
        _sleepTimer?.Stop();
        _sleepTimerStopAfterTrack = true;
        _stopAfterCurrentGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 1.2);
        UpdateSleepTimerUi();
        _ = SafeSendCommandAsync("stopAfterCurrent", ("value", true));
    }

    private void CancelSleepTimer(bool syncBackend = true)
    {
        _sleepTimer?.Stop();
        _sleepTimerEndUtc = null;
        var wasStopAfter = _sleepTimerStopAfterTrack;
        _sleepTimerStopAfterTrack = false;
        if (wasStopAfter && syncBackend)
        {
            _stopAfterCurrentGuardUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(System.Diagnostics.Stopwatch.Frequency * 1.2);
            _ = SafeSendCommandAsync("stopAfterCurrent", ("value", false));
        }
        UpdateSleepTimerUi();
    }

    private void EnsureSleepTimerRunning()
    {
        if (_sleepTimer is null)
        {
            _sleepTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _sleepTimer.Tick += SleepTimer_Tick;
        }
        if (!_sleepTimer.IsEnabled)
        {
            _sleepTimer.Start();
        }
    }

    private async void SleepTimer_Tick(object? sender, object e)
    {
        if (IsCleaningUp)
        {
            _sleepTimer?.Stop();
            return;
        }
        try
        {
            if (!_sleepTimerEndUtc.HasValue)
            {
                _sleepTimer?.Stop();
                UpdateSleepTimerUi();
                return;
            }
            var remaining = _sleepTimerEndUtc.Value - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                await TriggerSleepTimerPauseAsync();
                return;
            }
            UpdateSleepTimerUi();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.SleepTimerTick", ex.Message);
        }
    }

    private void CheckSleepTimerTrackTransition(BackendState state)
    {
        if (state.StopAfterCurrentSeq > _lastStopAfterCurrentSeq)
        {
            _lastStopAfterCurrentSeq = state.StopAfterCurrentSeq;
            _sleepTimerStopAfterTrack = state.StopAfterCurrent;
            _stopAfterCurrentGuardUntilTicks = 0;
            _ambientView?.OnMainSleepTimerExpired();
            UpdateSleepTimerUi();
            return;
        }

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_stopAfterCurrentGuardUntilTicks > 0 && now < _stopAfterCurrentGuardUntilTicks)
        {
            if (_sleepTimerStopAfterTrack == state.StopAfterCurrent)
            {
                _stopAfterCurrentGuardUntilTicks = 0;
            }
            return;
        }

        if (_sleepTimerStopAfterTrack != state.StopAfterCurrent)
        {
            _sleepTimerStopAfterTrack = state.StopAfterCurrent;
            UpdateSleepTimerUi();
        }
    }

    private async Task TriggerSleepTimerPauseAsync()
    {
        CancelSleepTimer(syncBackend: false);
        _ambientView?.OnMainSleepTimerExpired();
        if (_backend is null) return;
        try
        {
            await _backend.SendAsync("pause");
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.SleepTimer", "Failed to pause playback when sleep timer expired", ex);
        }
    }

    private async Task ShowCustomSleepTimerDialogAsync()
    {
        if (Root?.XamlRoot is null) return;
        try
        {
            var input = new TextBox
            {
                PlaceholderText = LocalizationService.Get("Enter minutes (1–480)"),
                Text = "20",
                CornerRadius = new CornerRadius(8),
                MinHeight = 36,
                Padding = new Thickness(10, 7, 10, 7),
            };
            var hint = new TextBlock
            {
                Text = LocalizationService.Get("Sleep timer custom hint"),
                FontSize = 12,
                Foreground = ThemedDialogs.SecondaryTextBrush(ThemedDialogs.IsAppDark),
                TextWrapping = TextWrapping.Wrap,
            };
            var panel = new StackPanel { Spacing = 8, MinWidth = 300 };
            panel.Children.Add(hint);
            panel.Children.Add(input);

            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Sleep timer"),
                Content = panel,
                PrimaryButtonText = LocalizationService.Get("Start"),
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            var result = await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, context: "MainWindow.SleepTimerCustom");
            if (result != ContentDialogResult.Primary) return;
            if (int.TryParse((input.Text ?? "").Trim(), out var mins) && mins > 0)
            {
                StartSleepTimerMinutes(mins);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.SleepTimerCustom", "Custom sleep timer dialog failed", ex);
        }
    }

    private void UpdateSleepTimerUi()
    {
        if (BarSleepTimerIcon is null || BarSleepTimerText is null || BarSleepTimerButton is null) return;
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];

        if (_sleepTimerStopAfterTrack)
        {
            BarSleepTimerIcon.Foreground = accent;
            BarSleepTimerText.Foreground = accent;
            BarSleepTimerText.Text = LocalizationService.Get("End of track");
            BarSleepTimerText.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(BarSleepTimerButton,
                LocalizationService.Get("Sleep timer") + " · " + LocalizationService.Get("Stop after current track"));
        }
        else if (_sleepTimerEndUtc.HasValue)
        {
            var rem = _sleepTimerEndUtc.Value - DateTimeOffset.UtcNow;
            if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
            var formatted = rem.TotalHours >= 1
                ? $"{(int)rem.TotalHours}:{rem.Minutes:D2}:{rem.Seconds:D2}"
                : $"{(int)rem.TotalMinutes:D2}:{rem.Seconds:D2}";
            BarSleepTimerIcon.Foreground = accent;
            BarSleepTimerText.Foreground = accent;
            BarSleepTimerText.Text = formatted;
            BarSleepTimerText.Visibility = Visibility.Visible;
            ToolTipService.SetToolTip(BarSleepTimerButton,
                LocalizationService.Get("Sleep timer") + " · " + formatted);
        }
        else
        {
            BarSleepTimerIcon.Foreground = muted;
            BarSleepTimerText.Text = "";
            BarSleepTimerText.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(BarSleepTimerButton, LocalizationService.Get("Sleep timer"));
        }
    }
}
