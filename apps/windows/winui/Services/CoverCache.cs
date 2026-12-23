using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;

namespace Aurora.WinUI.Services;

/// <summary>
/// Shared process-wide bounded cover cache.
/// - Unifies cache identity across pages/tabs via source + coverId (falling back to track key).
/// - Uses lock-free ConcurrentDictionary caches so STA UI-thread lookups never contend with
///   background fetches (avoiding CoreCLR STA message-pump re-entrancy inside WinUI callbacks).
/// - Keeps a bounded LRU decoded bitmap cache and a larger local disk-path cache so switching
///   decode sizes or revisiting scrolled cards avoids redundant backend IPC.
/// - Deduplicates concurrent in-flight fetches for the same artwork.
/// - Never caches null, cancelled, or transient error results so failed items always recover.
/// </summary>
public sealed class CoverCache
{
    private const int MaxImageEntries = 320;
    private const int MaxPathEntries = 1024;

    private sealed class ImageEntry
    {
        public readonly ImageSource Image;
        public long LastAccessTicks;

        public ImageEntry(ImageSource image, long ticks)
        {
            Image = image;
            LastAccessTicks = ticks;
        }
    }

    private sealed class PathEntry
    {
        public string Path;
        public long LastAccessTicks;

        public PathEntry(string path, long ticks)
        {
            Path = path;
            LastAccessTicks = ticks;
        }
    }

    private readonly BackendClient _backend;
    private readonly ConcurrentDictionary<string, ImageEntry> _images = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PathEntry> _paths = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<string>> _inFlightPaths = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(6, 6);
    private int _evictingImages;
    private int _evictingPaths;

    private static readonly object SharedLock = new();
    private static CoverCache? _shared;
    private static BackendClient? _sharedBackend;

    public CoverCache(BackendClient backend)
    {
        _backend = backend;
    }

    /// <summary>One process-wide cache; all pages and tabs share the same covers.</summary>
    public static CoverCache For(BackendClient backend)
    {
        var shared = Volatile.Read(ref _shared);
        if (shared is not null && ReferenceEquals(Volatile.Read(ref _sharedBackend), backend))
        {
            return shared;
        }
        lock (SharedLock)
        {
            if (_shared is null || !ReferenceEquals(_sharedBackend, backend))
            {
                _shared = new CoverCache(backend);
                _sharedBackend = backend;
            }
            return _shared;
        }
    }

    /// <summary>
    /// Canonical cache identity shared across Home sections, Server tabs, Playlists, and Song rows
    /// even when different views pick different representative tracks from the same album.
    /// </summary>
    public static string IdentityFor(TrackDto track) =>
        !string.IsNullOrWhiteSpace(track.Source) && !string.IsNullOrWhiteSpace(track.CoverId)
            ? $"cover:{track.Source}|{track.CoverId}"
            : track.Key;

    private static string ImageKey(string identity, int decodePixelWidth) =>
        decodePixelWidth > 0 ? identity + "|" + decodePixelWidth : identity;

    /// <summary>Evicts cached decoded images and disk path for a track (e.g., after single-track online cover match).</summary>
    public void Invalidate(TrackDto track)
    {
        Invalidate(IdentityFor(track));
        if (!string.IsNullOrWhiteSpace(track.Key))
        {
            Invalidate(track.Key);
        }
    }

    public void Invalidate(string identity)
    {
        if (string.IsNullOrWhiteSpace(identity)) return;
        _paths.TryRemove(identity, out _);
        var prefix = identity + "|";
        foreach (var k in _images.Keys)
        {
            if (string.Equals(k, identity, StringComparison.Ordinal) ||
                k.StartsWith(prefix, StringComparison.Ordinal))
            {
                _images.TryRemove(k, out _);
            }
        }
    }

    /// <summary>Lock-free synchronous memory cache hit for instant zero-flicker assignment on the UI thread.</summary>
    public ImageSource? TryGetCached(TrackDto track, int decodePixelWidth = 224) =>
        TryGetCached(IdentityFor(track), decodePixelWidth);

    public ImageSource? TryGetCached(string identity, int decodePixelWidth = 224)
    {
        if (string.IsNullOrWhiteSpace(identity)) return null;
        var imageKey = ImageKey(identity, decodePixelWidth);
        if (_images.TryGetValue(imageKey, out var entry))
        {
            Volatile.Write(ref entry.LastAccessTicks, Environment.TickCount64);
            return entry.Image;
        }
        return null;
    }

    public Task<ImageSource?> GetAsync(TrackDto track, int decodePixelWidth = 224,
        CancellationToken cancellationToken = default) =>
        GetInternalAsync(track.Key, IdentityFor(track), decodePixelWidth, cancellationToken);

    public Task<ImageSource?> GetAsync(string key, int decodePixelWidth = 224,
        CancellationToken cancellationToken = default) =>
        GetInternalAsync(key, key, decodePixelWidth, cancellationToken);

    private async Task<ImageSource?> GetInternalAsync(string trackKey, string identity,
        int decodePixelWidth, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(trackKey) || string.IsNullOrWhiteSpace(identity)) return null;
        var cached = TryGetCached(identity, decodePixelWidth);
        if (cached is not null) return cached;

        if (cancellationToken.IsCancellationRequested) return null;

        // Fast-path: disk path already known from another decode size or earlier visit.
        // File existence is verified off the UI thread inside ArtworkLoader.LoadAsync.
        var knownPath = TryGetCachedPath(identity);
        if (!string.IsNullOrEmpty(knownPath))
        {
            var decoded = await DecodeSafeAsync(knownPath, decodePixelWidth);
            if (decoded is not null)
            {
                StoreImage(ImageKey(identity, decodePixelWidth), decoded);
                return decoded;
            }
            // File disappeared or could not decode; drop stale path and re-fetch below.
            RemoveCachedPath(identity);
        }

        // Run semaphore wait, deduplication, and backend IPC strictly on the thread pool so
        // STA UI-thread callers never contend on locks or Win32 process/pipe handles.
        var resolvedPath = await Task.Run(
            () => ResolvePathWithGateAsync(trackKey, identity, cancellationToken),
            cancellationToken);
        if (string.IsNullOrWhiteSpace(resolvedPath) || cancellationToken.IsCancellationRequested) return null;

        var recheck = TryGetCached(identity, decodePixelWidth);
        if (recheck is not null) return recheck;

        var image = await DecodeSafeAsync(resolvedPath, decodePixelWidth);
        if (image is not null)
        {
            StoreImage(ImageKey(identity, decodePixelWidth), image);
        }
        return image;
    }

    private async Task<string> ResolvePathWithGateAsync(string trackKey, string identity,
        CancellationToken cancellationToken)
    {
        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return "";
        }
        try
        {
            if (cancellationToken.IsCancellationRequested) return "";
            return await ResolvePathDedupAsync(trackKey, identity, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return "";
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? TryGetCachedPath(string identity)
    {
        if (_paths.TryGetValue(identity, out var entry))
        {
            Volatile.Write(ref entry.LastAccessTicks, Environment.TickCount64);
            return entry.Path;
        }
        return null;
    }

    private void RemoveCachedPath(string identity)
    {
        _paths.TryRemove(identity, out _);
    }

    private void StorePath(string identity, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var now = Environment.TickCount64;
        _paths.AddOrUpdate(
            identity,
            _ => new PathEntry(path, now),
            (_, existing) =>
            {
                existing.Path = path;
                Volatile.Write(ref existing.LastAccessTicks, now);
                return existing;
            });

        if (_paths.Count > MaxPathEntries && Interlocked.CompareExchange(ref _evictingPaths, 1, 0) == 0)
        {
            try
            {
                EvictOldest(_paths, MaxPathEntries, e => Volatile.Read(ref e.LastAccessTicks));
            }
            finally
            {
                Volatile.Write(ref _evictingPaths, 0);
            }
        }
    }

    private void StoreImage(string imageKey, ImageSource image)
    {
        var now = Environment.TickCount64;
        _images[imageKey] = new ImageEntry(image, now);

        if (_images.Count > MaxImageEntries && Interlocked.CompareExchange(ref _evictingImages, 1, 0) == 0)
        {
            try
            {
                EvictOldest(_images, MaxImageEntries, e => Volatile.Read(ref e.LastAccessTicks));
            }
            finally
            {
                Volatile.Write(ref _evictingImages, 0);
            }
        }
    }

    private static void EvictOldest<TValue>(ConcurrentDictionary<string, TValue> map, int maxEntries,
        Func<TValue, long> getTicks)
    {
        var excess = map.Count - maxEntries;
        if (excess <= 0) return;

        var candidates = new List<(string Key, long Ticks)>(map.Count);
        foreach (var kv in map)
        {
            candidates.Add((kv.Key, getTicks(kv.Value)));
        }
        candidates.Sort((a, b) => a.Ticks.CompareTo(b.Ticks));
        var toRemove = Math.Min(excess + Math.Max(1, maxEntries / 16), candidates.Count);
        for (var i = 0; i < toRemove; i++)
        {
            map.TryRemove(candidates[i].Key, out _);
        }
    }

    private async Task<string> ResolvePathDedupAsync(string trackKey, string identity,
        CancellationToken cancellationToken)
    {
        var cachedPath = TryGetCachedPath(identity);
        if (!string.IsNullOrEmpty(cachedPath)) return cachedPath;

        var task = _inFlightPaths.GetOrAdd(
            identity,
            _ => Task.Run(() => FetchPathCoreAsync(trackKey, identity)));
        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> FetchPathCoreAsync(string trackKey, string identity)
    {
        try
        {
            var path = await _backend.RequestCoverAsync(trackKey, 20000).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                StorePath(identity, path);
                return path;
            }
            return "";
        }
        catch (OperationCanceledException)
        {
            return "";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CoverCache", $"Cover IPC request failed: {ex.GetType().Name}: {ex.Message}");
            return "";
        }
        finally
        {
            _inFlightPaths.TryRemove(identity, out _);
        }
    }

    private static async Task<ImageSource?> DecodeSafeAsync(string path, int decodePixelWidth)
    {
        try
        {
            return await ArtworkLoader.LoadAsync(path, decodePixelWidth);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CoverCache", $"Cover decode failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
