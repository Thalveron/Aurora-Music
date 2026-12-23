using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Shared helper for matching the currently playing track (including merged multi-version groups)
/// and virtualization-safe centered scrolling inside WinUI ListViews.
/// </summary>
public static class SongListLocator
{
    private sealed class LocateSession
    {
        public int Generation;
        public ScrollViewer? ScrollViewer;
        public EventHandler<ScrollViewerViewChangedEventArgs>? ViewChangedHandler;
        public RoutedEventHandler? UnloadedHandler;

        public void Detach(ListView listView)
        {
            if (ScrollViewer is not null && ViewChangedHandler is not null)
            {
                ScrollViewer.ViewChanged -= ViewChangedHandler;
            }
            if (UnloadedHandler is not null)
            {
                listView.Unloaded -= UnloadedHandler;
            }
            ScrollViewer = null;
            ViewChangedHandler = null;
            UnloadedHandler = null;
        }
    }

    private static readonly ConditionalWeakTable<ListView, LocateSession> Sessions = new();

    /// <summary>
    /// Finds the index of the currently playing track inside <paramref name="tracks"/>.
    /// Prefers an exact Key match, then Id+Source match, and finally falls back to matching
    /// any sibling version Key from <see cref="TrackInfo.Versions"/> (for merged-version lists).
    /// </summary>
    public static int FindPlayingTrackIndex(IReadOnlyList<TrackDto> tracks, TrackInfo? currentTrack)
    {
        if (tracks.Count == 0 || currentTrack is null) return -1;

        var currentKey = currentTrack.Key;
        if (!string.IsNullOrEmpty(currentKey))
        {
            for (var i = 0; i < tracks.Count; i++)
            {
                if (string.Equals(tracks[i].Key, currentKey, StringComparison.Ordinal))
                {
                    return i;
                }
            }
        }

        var currentId = currentTrack.Id;
        if (!string.IsNullOrEmpty(currentId))
        {
            var currentSource = currentTrack.Source;
            for (var i = 0; i < tracks.Count; i++)
            {
                var candidate = tracks[i];
                if (!string.Equals(candidate.Id, currentId, StringComparison.Ordinal)) continue;
                if (string.IsNullOrEmpty(currentSource)
                    || string.IsNullOrEmpty(candidate.Source)
                    || string.Equals(candidate.Source, currentSource, StringComparison.Ordinal))
                {
                    return i;
                }
            }
        }

        if (currentTrack.Versions.Count > 0)
        {
            HashSet<string>? versionKeys = null;
            for (var v = 0; v < currentTrack.Versions.Count; v++)
            {
                var vk = currentTrack.Versions[v].Key;
                if (string.IsNullOrEmpty(vk) || string.Equals(vk, currentKey, StringComparison.Ordinal)) continue;
                versionKeys ??= new HashSet<string>(StringComparer.Ordinal);
                versionKeys.Add(vk);
            }

            if (versionKeys is not null)
            {
                for (var i = 0; i < tracks.Count; i++)
                {
                    if (versionKeys.Contains(tracks[i].Key))
                    {
                        return i;
                    }
                }
            }
        }

        return -1;
    }

    public static string? FindPlayingTrackKey(IReadOnlyList<TrackDto> tracks, TrackInfo? currentTrack)
    {
        var idx = FindPlayingTrackIndex(tracks, currentTrack);
        return idx >= 0 ? tracks[idx].Key : null;
    }

    /// <summary>
    /// Scrolls <paramref name="listView"/> so the item at <paramref name="targetIndex"/> lands
    /// vertically centered in the viewport, then triggers a soft pulse highlight on its <see cref="SongRow"/>.
    /// Virtualization-safe and strictly event-driven (no Task.Delay).
    /// </summary>
    public static void ScrollToCenter(ListView listView, int targetIndex, double estimatedItemHeight)
    {
        if (targetIndex < 0 || targetIndex >= listView.Items.Count) return;
        var scrollViewer = FindScrollViewer(listView);
        if (scrollViewer is null) return;

        var session = Sessions.GetOrCreateValue(listView);
        session.Detach(listView);
        var gen = ++session.Generation;

        RoutedEventHandler unloadedHandler = (_, _) =>
        {
            if (session.Generation == gen)
            {
                session.Generation++;
                session.Detach(listView);
            }
        };
        session.UnloadedHandler = unloadedHandler;
        listView.Unloaded += unloadedHandler;

        if (TryComputeExactCenterOffset(listView, scrollViewer, targetIndex, estimatedItemHeight, out var exactOffset, out var realizedRow))
        {
            if (Math.Abs(scrollViewer.VerticalOffset - exactOffset) < 1.5)
            {
                session.Detach(listView);
                realizedRow?.TriggerLocatePulse();
                return;
            }

            AttachSettleHandler(listView, scrollViewer, session, gen, targetIndex, estimatedItemHeight, allowRefine: false);
            scrollViewer.ChangeView(null, exactOffset, null, disableAnimation: false);
            return;
        }

        // Container is currently virtualized out of view: scroll smoothly toward its estimated center first,
        // then verify/refine exact pixel centering once realized in the viewport.
        var approxItemTop = listView.Padding.Top + targetIndex * estimatedItemHeight;
        var approxOffset = ClampOffset(approxItemTop - (scrollViewer.ViewportHeight - estimatedItemHeight) / 2.0, scrollViewer.ScrollableHeight);

        if (Math.Abs(scrollViewer.VerticalOffset - approxOffset) < 0.5)
        {
            listView.DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (session.Generation != gen || !listView.IsLoaded) return;
                CompleteVirtualizationRefine(listView, scrollViewer, session, gen, targetIndex, estimatedItemHeight);
            });
            return;
        }

        AttachSettleHandler(listView, scrollViewer, session, gen, targetIndex, estimatedItemHeight, allowRefine: true);
        scrollViewer.ChangeView(null, approxOffset, null, disableAnimation: false);
    }

    private static void AttachSettleHandler(
        ListView listView,
        ScrollViewer scrollViewer,
        LocateSession session,
        int gen,
        int targetIndex,
        double estimatedItemHeight,
        bool allowRefine)
    {
        EventHandler<ScrollViewerViewChangedEventArgs>? handler = null;
        handler = (_, args) =>
        {
            if (args.IsIntermediate) return;
            if (session.Generation != gen)
            {
                scrollViewer.ViewChanged -= handler;
                return;
            }
            scrollViewer.ViewChanged -= handler;
            session.ViewChangedHandler = null;
            session.ScrollViewer = null;

            if (!listView.IsLoaded)
            {
                session.Detach(listView);
                return;
            }

            if (allowRefine)
            {
                CompleteVirtualizationRefine(listView, scrollViewer, session, gen, targetIndex, estimatedItemHeight);
            }
            else
            {
                session.Detach(listView);
                if (targetIndex >= 0 && targetIndex < listView.Items.Count
                    && listView.ContainerFromIndex(targetIndex) is ListViewItem { ContentTemplateRoot: SongRow row })
                {
                    row.TriggerLocatePulse();
                }
            }
        };

        session.ScrollViewer = scrollViewer;
        session.ViewChangedHandler = handler;
        scrollViewer.ViewChanged += handler;
    }

    private static void CompleteVirtualizationRefine(
        ListView listView,
        ScrollViewer scrollViewer,
        LocateSession session,
        int gen,
        int targetIndex,
        double estimatedItemHeight)
    {
        if (targetIndex < 0 || targetIndex >= listView.Items.Count)
        {
            session.Detach(listView);
            return;
        }

        if (!TryComputeExactCenterOffset(listView, scrollViewer, targetIndex, estimatedItemHeight, out var exactOffset, out var row))
        {
            // Fallback for non-uniform heights or headers: realize container via ScrollIntoView, then compute exact center.
            try
            {
                listView.ScrollIntoView(listView.Items[targetIndex], ScrollIntoViewAlignment.Default);
                listView.UpdateLayout();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("SongListLocator.CompleteVirtualizationRefine", $"ScrollIntoView fallback failed: {ex.Message}");
                session.Detach(listView);
                return;
            }

            if (!TryComputeExactCenterOffset(listView, scrollViewer, targetIndex, estimatedItemHeight, out exactOffset, out row))
            {
                session.Detach(listView);
                return;
            }
        }

        if (Math.Abs(scrollViewer.VerticalOffset - exactOffset) > 2.0)
        {
            AttachSettleHandler(listView, scrollViewer, session, gen, targetIndex, estimatedItemHeight, allowRefine: false);
            scrollViewer.ChangeView(null, exactOffset, null, disableAnimation: false);
        }
        else
        {
            session.Detach(listView);
            row?.TriggerLocatePulse();
        }
    }

    private static bool TryComputeExactCenterOffset(
        ListView listView,
        ScrollViewer scrollViewer,
        int targetIndex,
        double fallbackItemHeight,
        out double targetOffset,
        out SongRow? songRow)
    {
        targetOffset = 0;
        songRow = null;

        if (listView.ContainerFromIndex(targetIndex) is not FrameworkElement container)
        {
            return false;
        }

        try
        {
            var pt = container.TransformToVisual(scrollViewer).TransformPoint(new Point(0, 0));
            var itemTop = scrollViewer.VerticalOffset + pt.Y;
            var itemHeight = container.ActualHeight > 0 ? container.ActualHeight : fallbackItemHeight;
            var viewportHeight = scrollViewer.ViewportHeight;
            targetOffset = ClampOffset(itemTop - (viewportHeight - itemHeight) / 2.0, scrollViewer.ScrollableHeight);
            songRow = (container as ListViewItem)?.ContentTemplateRoot as SongRow;
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Diag("SongListLocator.TryComputeExactCenterOffset", $"TransformToVisual failed: {ex.Message}");
            return false;
        }
    }

    private static double ClampOffset(double offset, double scrollableHeight) =>
        Math.Clamp(offset, 0.0, Math.Max(0.0, scrollableHeight));

    public static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }
}
