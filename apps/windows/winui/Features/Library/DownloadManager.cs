using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Library;

public enum DownloadTaskStatus
{
    Queued,
    Downloading,
    Completed,
    Failed,
}

public sealed class DownloadTaskItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public int TotalTracks { get; set; } = 1;
    public int CurrentTrackIndex { get; set; }
    public DownloadTaskStatus Status { get; set; } = DownloadTaskStatus.Queued;
    public int ProgressPercent { get; set; }
    public string FilePath { get; set; } = "";
    public string Directory { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
}

/// <summary>
/// Unified Windows download coordinator:
/// - Validates the configured download directory before every download (single, batch, album/playlist, plugin)
///   and prompts with a one-click folder picker or Settings shortcut when unset/unwritable.
/// - Emits consistent InfoBar toast feedback on start, completion (with "Open folder"), and failure.
/// - Tracks live download queue progress for the Offline Cache &amp; Downloads page and sidebar indicator.
/// </summary>
public static class DownloadManager
{
    private static readonly object Sync = new();
    private static readonly List<DownloadTaskItem> TaskItems = new();
    private static BackendClient? _attachedBackend;

    /// <summary>Raised whenever download queue items or progress change (may fire on background threads).</summary>
    public static event Action? TasksChanged;

    /// <summary>Raised when a download finishes successfully so offline views can refresh.</summary>
    public static event Action? DownloadCompleted;

    public static void AttachBackend(BackendClient backend)
    {
        if (ReferenceEquals(_attachedBackend, backend)) return;
        if (_attachedBackend is not null)
        {
            _attachedBackend.DownloadProgress -= OnBackendDownloadProgress;
        }
        _attachedBackend = backend;
        backend.DownloadProgress += OnBackendDownloadProgress;
    }

    public static IReadOnlyList<DownloadTaskItem> SnapshotTasks()
    {
        lock (Sync)
        {
            return TaskItems.ToList();
        }
    }

    public static int ActiveCount
    {
        get
        {
            lock (Sync)
            {
                return TaskItems.Count(t => t.Status is DownloadTaskStatus.Queued or DownloadTaskStatus.Downloading);
            }
        }
    }

    public static void ClearFinished()
    {
        bool changed;
        lock (Sync)
        {
            var before = TaskItems.Count;
            TaskItems.RemoveAll(t => t.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed);
            changed = TaskItems.Count != before;
        }
        if (changed) RaiseTasksChanged();
    }

    private static void OnBackendDownloadProgress(DownloadProgressDto progress)
    {
        bool changed = false;
        lock (Sync)
        {
            var active = TaskItems.FirstOrDefault(t =>
                t.Status == DownloadTaskStatus.Downloading &&
                (string.IsNullOrWhiteSpace(progress.Title) ||
                 string.Equals(t.Title, progress.Title, StringComparison.OrdinalIgnoreCase) ||
                 t.TotalTracks > 1));
            active ??= TaskItems.FirstOrDefault(t => t.Status == DownloadTaskStatus.Downloading);
            if (active is not null)
            {
                active.ProgressPercent = Math.Clamp(progress.Percent, 0, 99);
                active.CurrentTrackIndex = Math.Max(0, progress.Index);
                if (progress.Total > 1) active.TotalTracks = progress.Total;
                changed = true;
            }
        }
        if (changed) RaiseTasksChanged();
    }

    private static DownloadTaskItem AddTask(string title, string artist, int totalTracks)
    {
        var item = new DownloadTaskItem
        {
            Title = title,
            Artist = artist,
            TotalTracks = Math.Max(1, totalTracks),
            Status = DownloadTaskStatus.Downloading,
            ProgressPercent = 0,
        };
        lock (Sync)
        {
            TaskItems.Insert(0, item);
            while (TaskItems.Count > 40)
            {
                TaskItems.RemoveAt(TaskItems.Count - 1);
            }
        }
        RaiseTasksChanged();
        return item;
    }

    private static void UpdateTask(DownloadTaskItem item, Action<DownloadTaskItem> mutate)
    {
        lock (Sync)
        {
            mutate(item);
        }
        RaiseTasksChanged();
    }

    private static void RaiseTasksChanged()
    {
        try { TasksChanged?.Invoke(); }
        catch (Exception ex) { AppLogger.Warn("DownloadManager.TasksChanged", ex.Message); }
    }

    public static bool IsDirectoryWritable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = Path.GetFullPath(path.Trim());
            if (!Directory.Exists(full)) return false;
            var probe = Path.Combine(full, $".aurora-probe-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DownloadManager.IsDirectoryWritable", $"Directory check failed for '{path}': {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Ensures a valid, writable download directory is configured before starting a download.
    /// If unset or unwritable, shows a themed dialog offering "Choose folder" (saves and continues immediately)
    /// or "Open settings".
    /// </summary>
    public static async Task<string?> EnsureDownloadDirectoryAsync(BackendClient backend, XamlRoot? xamlRoot)
    {
        AttachBackend(backend);
        var main = App.Main;
        var currentDir = main is not null
            ? await main.GetConfiguredDownloadDirAsync()
            : (await backend.RequestPlaybackSettingsAsync()).DownloadDir;

        if (IsDirectoryWritable(currentDir))
        {
            return currentDir.Trim();
        }

        if (xamlRoot is null)
        {
            main?.ShowGlobalToast(
                LocalizationService.Get("No download folder is set yet. Please choose a save location first."),
                InfoBarSeverity.Warning);
            return null;
        }

        var message = string.IsNullOrWhiteSpace(currentDir)
            ? LocalizationService.Get("No download folder is set yet. Please choose a save location first.")
            : string.Format(LocalizationService.Get("Download folder invalid message"), currentDir);

        var dialog = new ContentDialog
        {
            Title = LocalizationService.Get("Download folder not set"),
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
            },
            PrimaryButtonText = LocalizationService.Get("Choose folder"),
            SecondaryButtonText = LocalizationService.Get("Go to settings"),
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        var choice = await ThemedDialogs.ShowSafeAsync(dialog, xamlRoot, context: "DownloadManager.EnsureDownloadDir");
        if (choice == ContentDialogResult.Secondary)
        {
            main?.NavigateToDownloadSettings();
            return null;
        }
        if (choice != ContentDialogResult.Primary || main is null)
        {
            return null;
        }

        var picked = await main.PickDownloadDirectoryAsync();
        if (string.IsNullOrWhiteSpace(picked))
        {
            return null;
        }
        if (!IsDirectoryWritable(picked))
        {
            main.ShowGlobalToast(
                LocalizationService.Get("Download folder not writable"),
                InfoBarSeverity.Error);
            return null;
        }

        main.ShowGlobalToast(
            $"{LocalizationService.Get("Download folder saved")}: {picked}",
            InfoBarSeverity.Informational);
        return picked;
    }

    private static string TierDisplayLabel(string tierKey) => tierKey.Trim().ToLowerInvariant() switch
    {
        "dsd" => "DSD",
        "spatial" => LocalizationService.Get("Download quality tier spatial"),
        "master" => LocalizationService.Get("Download quality tier master"),
        "hires" => LocalizationService.Get("Download quality tier hires"),
        "lossless" => LocalizationService.Get("Download quality tier lossless"),
        "hq" or "standard" => LocalizationService.Get("Download quality tier standard"),
        _ => LocalizationService.Get("Download quality highest default"),
    };

    private static string CanonicalTierForTrackTier(string tierKey) => tierKey.Trim().ToLowerInvariant() switch
    {
        "spatial" => "spatial",
        "master" => "master",
        "hires" => "hires",
        "lossless" => "lossless",
        "hq" or "standard" => "standard",
        _ => "highest",
    };

    private static string FormatSampleRateShort(int samplingRateHz)
    {
        if (samplingRateHz <= 0) return "";
        if (samplingRateHz >= 1_000_000)
        {
            var mhz = samplingRateHz / 1_000_000.0;
            return (mhz % 1.0 == 0.0 ? ((int)mhz).ToString() : mhz.ToString("0.0")) + " MHz";
        }
        var khz = samplingRateHz / 1000.0;
        return (khz % 1.0 == 0.0 ? ((int)khz).ToString() : khz.ToString("0.0")) + " kHz";
    }

    private static string BuildVersionDisplayLabel(TrackVersionInfo v)
    {
        var tierKey = TrackFormatters.ResolveTierKey(
            v.Tier, v.Format, v.SamplingRate, v.BitDepth, v.ChannelCount, v.BitRate, v.FilePath, null);
        var parts = new List<string> { TierDisplayLabel(tierKey) };

        var specParts = new List<string>();
        var fmt = (v.Format ?? "").Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(fmt)) specParts.Add(fmt);
        if (tierKey is "hq" or "standard")
        {
            if (v.BitRate > 0) specParts.Add($"{v.BitRate} kbps");
        }
        else
        {
            if (v.BitDepth > 0 && v.SamplingRate > 0)
            {
                specParts.Add($"{v.BitDepth}bit/{FormatSampleRateShort(v.SamplingRate)}");
            }
            else if (v.SamplingRate > 0)
            {
                specParts.Add(FormatSampleRateShort(v.SamplingRate));
            }
            else if (v.BitRate > 0)
            {
                specParts.Add($"{v.BitRate} kbps");
            }
        }
        if (v.ChannelCount == 6) specParts.Add("5.1");
        else if (v.ChannelCount == 8) specParts.Add("7.1");
        else if (v.ChannelCount > 2) specParts.Add($"{v.ChannelCount}ch");

        if (v.FileBytes > 0) specParts.Add(TrackFormatters.FormatBytes(v.FileBytes));
        if (v.NeedsDisambiguator && !string.IsNullOrWhiteSpace(v.Disambiguator))
        {
            specParts.Add(v.Disambiguator.Trim());
        }

        if (specParts.Count > 0)
        {
            parts.Add(string.Join(" · ", specParts));
        }
        return string.Join("  ·  ", parts);
    }

    private static IReadOnlyList<string> TierFallbackOrder(string requestedTier) =>
        PlaybackSettingsDto.NormalizeDownloadQuality(requestedTier) switch
        {
            "spatial" => new[] { "spatial", "master", "dsd", "hires", "lossless", "hq", "standard" },
            "master" => new[] { "master", "dsd", "hires", "spatial", "lossless", "hq", "standard" },
            "hires" => new[] { "hires", "lossless", "master", "spatial", "dsd", "hq", "standard" },
            "lossless" => new[] { "lossless", "hires", "hq", "standard", "spatial", "master", "dsd" },
            "standard" => new[] { "standard", "hq", "lossless", "hires", "spatial", "master", "dsd" },
            _ => new[] { "dsd", "master", "spatial", "hires", "lossless", "hq", "standard" },
        };

    private static int PickClosestOptionIndex(IReadOnlyList<(string Value, string Label, string CanonicalTier)> options, string defaultTier)
    {
        if (options.Count == 0) return 0;
        var normDefault = PlaybackSettingsDto.NormalizeDownloadQuality(defaultTier);
        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].Value, normDefault, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(options[i].CanonicalTier, normDefault, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        var order = TierFallbackOrder(normDefault);
        var bestIdx = 0;
        var bestRank = int.MaxValue;
        for (var i = 0; i < options.Count; i++)
        {
            var rank = int.MaxValue;
            for (var r = 0; r < order.Count; r++)
            {
                if (string.Equals(order[r], options[i].CanonicalTier, StringComparison.OrdinalIgnoreCase))
                {
                    rank = r;
                    break;
                }
            }
            if (rank < bestRank)
            {
                bestRank = rank;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private static async Task<(string Value, string CanonicalTier)?> ShowQualityPickerDialogAsync(
        XamlRoot? xamlRoot,
        string dialogTitle,
        IReadOnlyList<(string Value, string Label, string CanonicalTier)> options,
        string defaultTier,
        string? noteText,
        bool canRememberAsDefault)
    {
        if (xamlRoot is null || options.Count == 0) return null;

        var dark = ThemedDialogs.IsAppDark;
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MaxHeight = 260,
            ItemsSource = options.Select(o => o.Label).ToList(),
        };
        list.SelectedIndex = PickClosestOptionIndex(options, defaultTier);

        var panel = new StackPanel { Spacing = 10, MinWidth = 360 };
        panel.Children.Add(list);
        if (!string.IsNullOrWhiteSpace(noteText))
        {
            panel.Children.Add(new TextBlock
            {
                Text = noteText,
                FontSize = 12,
                Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        CheckBox? rememberCheck = null;
        if (canRememberAsDefault)
        {
            rememberCheck = new CheckBox
            {
                Content = LocalizationService.Get("Set default quality and do not ask"),
                IsChecked = false,
            };
            panel.Children.Add(rememberCheck);
        }

        var dialog = new ContentDialog
        {
            Title = dialogTitle,
            Content = panel,
            PrimaryButtonText = LocalizationService.Get("Download"),
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await ThemedDialogs.ShowSafeAsync(dialog, xamlRoot, context: "DownloadManager.PickQuality");
        if (result != ContentDialogResult.Primary) return null;

        var idx = Math.Clamp(list.SelectedIndex, 0, options.Count - 1);
        var chosen = options[idx];
        if (rememberCheck?.IsChecked == true && App.Main is not null)
        {
            try
            {
                await App.Main.SaveDownloadQualitySettingsAsync(
                    PlaybackSettingsDto.NormalizeDownloadQuality(chosen.CanonicalTier),
                    askBeforeDownload: false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppLogger.Warn("DownloadManager.SaveDefaultQuality", ex.Message);
            }
        }
        return (chosen.Value, chosen.CanonicalTier);
    }

    private static async Task<(string TrackKey, string QualityMode)?> ResolveServerSingleChoiceAsync(
        BackendClient backend,
        TrackDto track,
        XamlRoot? xamlRoot,
        CancellationToken cancellationToken)
    {
        var (defaultQuality, ask) = App.Main is not null
            ? await App.Main.GetDownloadQualitySettingsAsync()
            : ("highest", true);

        if (!ask) return (track.Key, PlaybackSettingsDto.NormalizeDownloadQuality(defaultQuality));

        IReadOnlyList<TrackVersionInfo> versions = Array.Empty<TrackVersionInfo>();
        try
        {
            versions = await backend.GetTrackDownloadVersionsAsync(track.Key, timeoutMs: 8000, cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLogger.Warn("DownloadManager.GetTrackDownloadVersions", ex.Message);
        }

        var realVersions = versions.Count > 0
            ? versions
            : new[]
            {
                new TrackVersionInfo
                {
                    Key = track.Key,
                    Tier = TrackFormatters.ResolveTrackTierKey(track),
                    Format = track.Format,
                    SamplingRate = track.SamplingRate,
                    BitDepth = track.BitDepth,
                    ChannelCount = track.ChannelCount,
                    BitRate = track.BitRate,
                    FileBytes = track.FileBytes,
                    FilePath = track.FilePath,
                    Source = track.Source,
                    Current = true,
                },
            };

        var options = realVersions.Select(v =>
        {
            var resolvedTier = TrackFormatters.ResolveTierKey(
                v.Tier, v.Format, v.SamplingRate, v.BitDepth, v.ChannelCount, v.BitRate, v.FilePath, null);
            return (v.Key, BuildVersionDisplayLabel(v), CanonicalTierForTrackTier(resolvedTier));
        }).ToList();

        var title = string.IsNullOrWhiteSpace(track.Title)
            ? LocalizationService.Get("Choose download quality")
            : $"{LocalizationService.Get("Choose download quality")} · {track.Title.Trim()}";
        var picked = await ShowQualityPickerDialogAsync(
            xamlRoot,
            title,
            options,
            defaultQuality,
            noteText: null,
            canRememberAsDefault: true);
        if (picked is null) return null;
        return (picked.Value.Value, "exact");
    }

    private static async Task<string?> ResolveBatchQualityAsync(int trackCount, XamlRoot? xamlRoot)
    {
        var (defaultQuality, ask) = App.Main is not null
            ? await App.Main.GetDownloadQualitySettingsAsync()
            : ("highest", true);

        if (!ask) return PlaybackSettingsDto.NormalizeDownloadQuality(defaultQuality);

        var options = new List<(string Value, string Label, string CanonicalTier)>
        {
            ("highest", LocalizationService.Get("Download quality highest default"), "highest"),
            ("spatial", LocalizationService.Get("Download quality tier spatial"), "spatial"),
            ("master", LocalizationService.Get("Download quality tier master"), "master"),
            ("hires", LocalizationService.Get("Download quality tier hires"), "hires"),
            ("lossless", LocalizationService.Get("Download quality tier lossless"), "lossless"),
            ("standard", LocalizationService.Get("Download quality tier standard"), "standard"),
        };
        var title = string.Format(LocalizationService.Get("Download selected tracks title"), trackCount);
        var note = LocalizationService.Get("Batch quality fallback hint");
        var picked = await ShowQualityPickerDialogAsync(
            xamlRoot,
            title,
            options,
            defaultQuality,
            noteText: note,
            canRememberAsDefault: true);
        return picked?.Value;
    }

    private static string ClassifyPluginQualityTier(string token)
    {
        var q = (token ?? "").Trim().ToLowerInvariant();
        if (q.Contains("atmos") || q.Contains("spatial") || q.Contains("surround") || q.Contains("dolby") || q.Contains("全景")) return "spatial";
        if (q.Contains("master") || q.Contains("母带")) return "master";
        if (q.Contains("dsd")) return "dsd";
        if (q.Contains("24bit") || q.Contains("hires") || q.Contains("hi-res") || q.Contains("hi_res") || q == "hr") return "hires";
        if (q.Contains("flac") || q.Contains("lossless") || q == "sq" || q.Contains("ape") || q.Contains("wav") || q.Contains("alac")) return "lossless";
        if (q.Contains("320") || q == "hq" || q == "high") return "hq";
        return "standard";
    }

    private static string FormatPluginQualityLabel(string q)
    {
        var trimmed = (q ?? "").Trim();
        var lower = trimmed.ToLowerInvariant();
        var tier = ClassifyPluginQualityTier(lower);
        var tierLabel = TierDisplayLabel(tier);
        return lower switch
        {
            "atmos" or "spatial" or "surround" or "dolby" => tierLabel,
            "master" or "mastertape" => tierLabel,
            "flac24bit" or "hires" or "hi-res" or "hi_res" => $"{tierLabel} · FLAC 24-bit",
            "flac" or "lossless" or "sq" => $"{tierLabel} · FLAC",
            "320k" or "320" or "high" or "hq" => $"{tierLabel} · 320 kbps",
            "192k" or "192" => $"{tierLabel} · 192 kbps",
            "128k" or "128" or "standard" or "low" => $"{tierLabel} · 128 kbps",
            _ => string.IsNullOrEmpty(trimmed) ? tierLabel : $"{tierLabel} · {trimmed}",
        };
    }

    private static async Task<string?> ResolvePluginSingleQualityAsync(PluginTrackDto track, XamlRoot? xamlRoot, string fallbackQuality)
    {
        var (defaultQuality, ask) = App.Main is not null
            ? await App.Main.GetDownloadQualitySettingsAsync()
            : ("highest", true);

        if (!ask) return PlaybackSettingsDto.NormalizeDownloadQuality(defaultQuality);

        var realQualities = track.Qualities
            .Where(q => !string.IsNullOrWhiteSpace(q))
            .Select(q => q.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (realQualities.Count == 0)
        {
            realQualities.Add(string.IsNullOrWhiteSpace(fallbackQuality) ? "standard" : fallbackQuality);
        }

        var options = realQualities
            .Select(q => (q, FormatPluginQualityLabel(q), CanonicalTierForTrackTier(ClassifyPluginQualityTier(q))))
            .ToList();
        var title = string.IsNullOrWhiteSpace(track.Title)
            ? LocalizationService.Get("Choose download quality")
            : $"{LocalizationService.Get("Choose download quality")} · {track.Title.Trim()}";
        var picked = await ShowQualityPickerDialogAsync(
            xamlRoot,
            title,
            options,
            defaultQuality,
            noteText: null,
            canRememberAsDefault: true);
        return picked?.Value;
    }

    public static async Task<bool> DownloadServerTrackAsync(
        BackendClient backend,
        TrackDto track,
        XamlRoot? xamlRoot,
        CancellationToken cancellationToken = default)
    {
        var dir = await EnsureDownloadDirectoryAsync(backend, xamlRoot);
        if (string.IsNullOrWhiteSpace(dir)) return false;

        var choice = await ResolveServerSingleChoiceAsync(backend, track, xamlRoot, cancellationToken);
        if (choice is null) return false;
        var (chosenTrackKey, qualityMode) = choice.Value;

        var title = string.IsNullOrWhiteSpace(track.Title)
            ? LocalizationService.Get("Unknown track")
            : track.Title.Trim();
        var task = AddTask(title, track.Artist ?? "", 1);
        App.Main?.ShowGlobalToast(
            string.Format(LocalizationService.Get("Downloading track"), title),
            InfoBarSeverity.Informational);

        try
        {
            var res = await backend.DownloadBatchDetailedAsync(new[] { chosenTrackKey }, quality: qualityMode, cancellationToken: cancellationToken);
            if (string.Equals(res.ErrorCode, "DOWNLOAD_DIR_NOT_SET", StringComparison.Ordinal))
            {
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Failed;
                    t.ErrorMessage = res.Error;
                });
                App.Main?.ShowGlobalToast(
                    LocalizationService.Get("No download folder is set yet. Please choose a save location first."),
                    InfoBarSeverity.Warning);
                return false;
            }

            if (!string.IsNullOrWhiteSpace(res.Error) || (res.Downloaded == 0 && res.Skipped == 0 && res.Failed > 0))
            {
                var errMsg = string.IsNullOrWhiteSpace(res.Error)
                    ? LocalizationService.Get("Download failed check connection")
                    : res.Error;
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Failed;
                    t.ErrorMessage = errMsg;
                });
                App.Main?.ShowGlobalToast(
                    $"{LocalizationService.Get("Download failed: ")}{errMsg}",
                    InfoBarSeverity.Error);
                return false;
            }

            if (res.Skipped > 0 && res.Downloaded == 0)
            {
                var targetDir = string.IsNullOrWhiteSpace(res.Directory) ? dir : res.Directory;
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Completed;
                    t.ProgressPercent = 100;
                    t.Directory = targetDir;
                });
                App.Main?.ShowGlobalToast(
                    string.Format(LocalizationService.Get("Track already downloaded"), targetDir),
                    InfoBarSeverity.Informational,
                    LocalizationService.Get("Open folder"),
                    () => OpenFolderOrSelectFile(null, targetDir));
                return true;
            }

            var finalDir = string.IsNullOrWhiteSpace(res.Directory) ? dir : res.Directory;
            var savedPath = res.SavedPath;
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Completed;
                t.ProgressPercent = 100;
                t.Directory = finalDir;
                t.FilePath = savedPath;
            });
            var okMsg = res.LyricsSaved > 0
                ? string.Format(LocalizationService.Get("Download complete for track with lyrics"), title)
                : string.Format(LocalizationService.Get("Download complete for track"), title);
            App.Main?.ShowGlobalToast(
                okMsg,
                InfoBarSeverity.Success,
                LocalizationService.Get("Open folder"),
                () => OpenFolderOrSelectFile(savedPath, finalDir));
            DownloadCompleted?.Invoke();
            return true;
        }
        catch (OperationCanceledException)
        {
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Failed;
                t.ErrorMessage = LocalizationService.Get("Download cancelled");
            });
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("DownloadManager.DownloadServerTrackAsync", $"Download failed for '{title}'", ex);
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Failed;
                t.ErrorMessage = ex.Message;
            });
            App.Main?.ShowGlobalToast(
                $"{LocalizationService.Get("Download failed: ")}{ex.Message}",
                InfoBarSeverity.Error);
            return false;
        }
    }

    public static async Task<DownloadBatchResult?> DownloadServerBatchAsync(
        BackendClient backend,
        IReadOnlyList<string> keys,
        XamlRoot? xamlRoot,
        string? label = null,
        CancellationToken cancellationToken = default)
    {
        if (keys.Count == 0) return null;
        var dir = await EnsureDownloadDirectoryAsync(backend, xamlRoot);
        if (string.IsNullOrWhiteSpace(dir)) return null;

        var chosenQuality = await ResolveBatchQualityAsync(keys.Count, xamlRoot);
        if (chosenQuality is null) return null;

        var displayTitle = string.IsNullOrWhiteSpace(label)
            ? string.Format(LocalizationService.Get("Added tracks to download queue"), keys.Count)
            : label;
        var task = AddTask(displayTitle, "", keys.Count);
        App.Main?.ShowGlobalToast(
            string.Format(LocalizationService.Get("Added tracks to download queue"), keys.Count),
            InfoBarSeverity.Informational);

        try
        {
            var res = await backend.DownloadBatchDetailedAsync(keys, quality: chosenQuality, cancellationToken: cancellationToken);
            var finalDir = string.IsNullOrWhiteSpace(res.Directory) ? dir : res.Directory;

            if (res.Downloaded > 0)
            {
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Completed;
                    t.ProgressPercent = 100;
                    t.Directory = finalDir;
                    t.FilePath = res.SavedPath;
                });
                var msg = res.LyricsSaved > 0
                    ? string.Format(LocalizationService.Get("Batch download complete detail"), res.Downloaded, res.LyricsSaved)
                    : string.Format(LocalizationService.Get("Batch download complete"), res.Downloaded);
                if (res.Failed > 0)
                {
                    msg += string.Format(LocalizationService.Get("Batch download failed suffix"), res.Failed);
                }
                if (res.Skipped > 0)
                {
                    msg += string.Format(LocalizationService.Get("Batch download skipped suffix"), res.Skipped);
                }
                App.Main?.ShowGlobalToast(
                    msg,
                    res.Failed > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                    LocalizationService.Get("Open folder"),
                    () => OpenFolderOrSelectFile(keys.Count == 1 ? res.SavedPath : null, finalDir));
                DownloadCompleted?.Invoke();
            }
            else if (res.Skipped > 0 && res.Failed == 0)
            {
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Completed;
                    t.ProgressPercent = 100;
                    t.Directory = finalDir;
                });
                var msg = res.LyricsSaved > 0
                    ? string.Format(LocalizationService.Get("All selected tracks local lyrics saved"), res.LyricsSaved)
                    : LocalizationService.Get("All selected tracks already local");
                App.Main?.ShowGlobalToast(msg, InfoBarSeverity.Informational);
            }
            else
            {
                var errMsg = string.IsNullOrWhiteSpace(res.Error)
                    ? LocalizationService.Get("Download failed check connection")
                    : res.Error;
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Failed;
                    t.ErrorMessage = errMsg;
                });
                App.Main?.ShowGlobalToast(
                    $"{LocalizationService.Get("Download failed: ")}{errMsg}",
                    InfoBarSeverity.Error);
            }
            return res;
        }
        catch (OperationCanceledException)
        {
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Failed;
                t.ErrorMessage = LocalizationService.Get("Download cancelled");
            });
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("DownloadManager.DownloadServerBatchAsync", "Batch download failed", ex);
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Failed;
                t.ErrorMessage = ex.Message;
            });
            App.Main?.ShowGlobalToast(
                $"{LocalizationService.Get("Download failed: ")}{ex.Message}",
                InfoBarSeverity.Error);
            return null;
        }
    }

    public static async Task<PluginDownloadResponse?> DownloadPluginTrackAsync(
        BackendClient backend,
        PluginTrackDto track,
        XamlRoot? xamlRoot,
        string quality = "standard",
        CancellationToken cancellationToken = default)
    {
        var dir = await EnsureDownloadDirectoryAsync(backend, xamlRoot);
        if (string.IsNullOrWhiteSpace(dir)) return null;

        var chosenQuality = await ResolvePluginSingleQualityAsync(track, xamlRoot, quality);
        if (chosenQuality is null) return null;

        var title = string.IsNullOrWhiteSpace(track.Title)
            ? LocalizationService.Get("Unknown track")
            : track.Title.Trim();
        var task = AddTask(title, track.Artist ?? "", 1);
        App.Main?.ShowGlobalToast(
            string.Format(LocalizationService.Get("Downloading track"), title),
            InfoBarSeverity.Informational);

        try
        {
            var res = await backend.DownloadPluginTrackAsync(track, chosenQuality, cancellationToken: cancellationToken);
            if (res.Ok)
            {
                var finalDir = string.IsNullOrWhiteSpace(res.Directory) ? dir : res.Directory;
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Completed;
                    t.ProgressPercent = 100;
                    t.FilePath = res.Path;
                    t.Directory = finalDir;
                });
                var msg = res.LyricsSaved
                    ? string.Format(LocalizationService.Get("Download complete for track with lyrics"), title)
                    : string.Format(LocalizationService.Get("Download complete for track"), title);
                App.Main?.ShowGlobalToast(
                    msg,
                    InfoBarSeverity.Success,
                    LocalizationService.Get("Open folder"),
                    () => OpenFolderOrSelectFile(res.Path, finalDir));
                DownloadCompleted?.Invoke();
            }
            else
            {
                var errMsg = string.IsNullOrWhiteSpace(res.Error)
                    ? LocalizationService.Get("Download failed")
                    : res.Error;
                UpdateTask(task, t =>
                {
                    t.Status = DownloadTaskStatus.Failed;
                    t.ErrorMessage = errMsg;
                });
                App.Main?.ShowGlobalToast(
                    $"{LocalizationService.Get("Download failed: ")}{errMsg}",
                    InfoBarSeverity.Error);
            }
            return res;
        }
        catch (OperationCanceledException)
        {
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Failed;
                t.ErrorMessage = LocalizationService.Get("Download cancelled");
            });
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("DownloadManager.DownloadPluginTrackAsync", $"Plugin download failed for '{title}'", ex);
            UpdateTask(task, t =>
            {
                t.Status = DownloadTaskStatus.Failed;
                t.ErrorMessage = ex.Message;
            });
            App.Main?.ShowGlobalToast(
                $"{LocalizationService.Get("Download failed: ")}{ex.Message}",
                InfoBarSeverity.Error);
            return null;
        }
    }

    public static void OpenFolderOrSelectFile(string? filePath, string? directory)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
                return;
            }
            var dir = !string.IsNullOrWhiteSpace(directory)
                ? directory
                : (!string.IsNullOrWhiteSpace(filePath) ? Path.GetDirectoryName(filePath) : null);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DownloadManager.OpenFolder", $"Failed to open folder: {ex.Message}");
        }
    }
}
