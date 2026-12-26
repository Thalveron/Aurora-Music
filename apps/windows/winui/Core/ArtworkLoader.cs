using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// Loads local or remote cover images off the UI thread into memory, then decodes safely into
/// an isolated WinUI BitmapImage via InMemoryRandomAccessStream. This avoids StorageFile lock
/// races and bypasses WinUI 3's native HTTP BitmapImage(Uri) loader, which can fail-fast with
/// 0xC000027B / E_UNEXPECTED when remote streams fail or visual trees are rebuilt mid-decode.
/// </summary>
public static class ArtworkLoader
{
    private const int MaxRemoteCacheEntries = 256;
    private const int MaxRemoteImageBytes = 4 * 1024 * 1024;
    private const long ErrorLogThrottleMs = 60_000;
    private const int MaxErrorLogKeys = 256;

    private sealed class RemoteCacheEntry
    {
        public readonly byte[] Bytes;
        public long LastAccessTicks;

        public RemoteCacheEntry(byte[] bytes, long ticks)
        {
            Bytes = bytes;
            LastAccessTicks = ticks;
        }
    }

    private static readonly HttpClient RemoteHttp = CreateRemoteHttpClient();
    private static readonly SemaphoreSlim RemoteGate = new(6, 6);
    private static readonly ConcurrentDictionary<string, RemoteCacheEntry> RemoteBytesCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<byte[]?>> InFlightRemote = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, long> ErrorLogTimestamps = new(StringComparer.Ordinal);
    private static int _evictingRemote;

    private static string SafeLogTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "(empty)";
        if (Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var hostPort = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            return AppLogger.Redact($"{uri.Scheme}://{hostPort}{uri.AbsolutePath}");
        }
        try
        {
            return AppLogger.Redact(Path.GetFileName(raw));
        }
        catch
        {
            return "(invalid-path)";
        }
    }

    private static void LogFailureThrottled(string throttleKey, string message)
    {
        var now = Environment.TickCount64;
        if (ErrorLogTimestamps.TryGetValue(throttleKey, out var prev) && now - prev < ErrorLogThrottleMs)
        {
            return;
        }
        ErrorLogTimestamps[throttleKey] = now;
        if (ErrorLogTimestamps.Count > MaxErrorLogKeys)
        {
            foreach (var kv in ErrorLogTimestamps)
            {
                if (now - kv.Value >= ErrorLogThrottleMs)
                {
                    ErrorLogTimestamps.TryRemove(kv.Key, out _);
                }
            }
            if (ErrorLogTimestamps.Count > MaxErrorLogKeys)
            {
                ErrorLogTimestamps.Clear();
            }
        }
        AppLogger.Warn("ArtworkLoader", message);
    }

    private static HttpClient CreateRemoteHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = ConnectSafePublicSocketAsync,
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = MaxRemoteImageBytes,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AuroraMusic/1.0");
        return client;
    }

    private const int MaxRemoteRedirects = 5;

    public static bool IsSafePublicArtworkHost(string? rawHost)
    {
        var host = (rawHost ?? "").Trim();
        if (string.IsNullOrEmpty(host) || host.Contains('@') || host.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return false;
        }
        host = host.Trim('[', ']').ToLowerInvariant();
        if (string.IsNullOrEmpty(host)) return false;
        if (host == "localhost"
            || host.EndsWith(".localhost", StringComparison.Ordinal)
            || host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".internal", StringComparison.Ordinal)
            || host.EndsWith(".lan", StringComparison.Ordinal)
            || host.EndsWith(".home", StringComparison.Ordinal)
            || host == "0.0.0.0"
            || host == "::1"
            || host == "::")
        {
            return false;
        }
        if (IPAddress.TryParse(host, out var literalIp))
        {
            return !IsBlockedIpAddress(literalIp);
        }
        return true;
    }

    private static async ValueTask<Stream> ConnectSafePublicSocketAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct)
    {
        var host = (context.DnsEndPoint.Host ?? "").Trim();
        var cleanHost = host.Trim('[', ']').ToLowerInvariant();
        if (!IsSafePublicArtworkHost(host))
        {
            throw new HttpRequestException($"Blocked restricted artwork host '{cleanHost}'");
        }

        IPAddress[] candidates;
        if (IPAddress.TryParse(cleanHost, out var literalIp))
        {
            if (IsBlockedIpAddress(literalIp))
            {
                throw new HttpRequestException($"Blocked non-public artwork IP '{cleanHost}'");
            }
            candidates = [literalIp];
        }
        else
        {
            var resolved = await Dns.GetHostAddressesAsync(cleanHost, ct).ConfigureAwait(false);
            if (resolved.Length == 0 || resolved.Any(IsBlockedIpAddress))
            {
                throw new HttpRequestException($"Blocked non-public DNS resolution for artwork host '{cleanHost}'");
            }
            candidates = resolved;
        }

        Exception? lastErr = null;
        foreach (var addr in candidates)
        {
            if (IsBlockedIpAddress(addr))
            {
                throw new HttpRequestException("Blocked non-public artwork IP at connect time");
            }
            var socket = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(addr, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                lastErr = ex;
                if (ct.IsCancellationRequested) throw;
            }
        }
        throw lastErr ?? new HttpRequestException($"Unable to connect to artwork host '{cleanHost}'");
    }

    private static bool IsBlockedIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip) || IPAddress.Broadcast.Equals(ip))
        {
            return true;
        }
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) return true;                                     // 0.0.0.0/8
            if (b[0] == 10) return true;                                    // 10.0.0.0/8
            if (b[0] == 100 && (b[1] & 0xC0) == 64) return true;            // 100.64.0.0/10 CGNAT
            if (b[0] == 127) return true;                                   // 127.0.0.0/8
            if (b[0] == 169 && b[1] == 254) return true;                    // 169.254.0.0/16 link-local / cloud metadata
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;       // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return true;                    // 192.168.0.0/16
            if (b[0] >= 224) return true;                                   // multicast / reserved
            return false;
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;                         // fc00::/7 ULA
            if (b[0] == 0xFF) return true;                                  // ff00::/8 multicast
            return false;
        }
        return true;
    }

    private static bool IsSafePublicArtworkUri(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
        return IsSafePublicArtworkHost(uri.Host);
    }

    public static async Task<ImageSource?> LoadAsync(string? path, int decodePixelWidth = 0, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var bytes = await Task.Run(() => ReadBytesSafe(path), ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || bytes is null || bytes.Length == 0) return null;
            return await DecodeBytesAsync(bytes, decodePixelWidth, ct, SafeLogTarget(path));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            var safe = SafeLogTarget(path);
            LogFailureThrottled($"local|{safe}|{ex.GetType().Name}",
                $"Local artwork load failed ({safe}): {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Downloads a remote HTTP/HTTPS artwork URL off the UI thread (with bounded byte caching
    /// and in-flight deduplication) and decodes it into a fresh BitmapImage on the caller thread.
    /// </summary>
    public static async Task<ImageSource?> LoadRemoteAsync(string? url, int decodePixelWidth = 0, CancellationToken ct = default)
    {
        var clean = NormalizeRemoteUrl(url);
        if (clean is null || ct.IsCancellationRequested) return null;
        try
        {
            var bytes = await GetRemoteBytesAsync(clean, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || bytes is null || bytes.Length < 16) return null;
            return await DecodeBytesAsync(bytes, decodePixelWidth, ct, SafeLogTarget(clean));
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            var safe = SafeLogTarget(clean);
            LogFailureThrottled($"remote|{safe}|{ex.GetType().Name}",
                $"Remote artwork load failed ({safe}): {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public static string? NormalizeRemoteUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var clean = url.Trim();
        if (clean.Any(char.IsControl)) return null;
        if (clean.StartsWith("//", StringComparison.Ordinal)) clean = "https:" + clean;
        if (!clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        if (!Uri.TryCreate(clean, UriKind.Absolute, out var parsed)) return null;
        if (string.IsNullOrWhiteSpace(parsed.Host) || !string.IsNullOrEmpty(parsed.UserInfo)) return null;
        return parsed.AbsoluteUri;
    }

    private static async Task<ImageSource?> DecodeBytesAsync(byte[] bytes, int decodePixelWidth, CancellationToken ct, string logTarget)
    {
        try
        {
            using var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(bytes.AsBuffer()).AsTask(ct);
            ras.Seek(0);
            if (ct.IsCancellationRequested) return null;

            var bitmap = new BitmapImage();
            if (decodePixelWidth > 0) bitmap.DecodePixelWidth = decodePixelWidth;
            await bitmap.SetSourceAsync(ras).AsTask(ct);
            return ct.IsCancellationRequested ? null : bitmap;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            LogFailureThrottled($"decode|{logTarget}|{ex.GetType().Name}",
                $"Artwork decode failed ({logTarget}, {bytes.Length}B): {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static async Task<byte[]?> GetRemoteBytesAsync(string url, CancellationToken ct)
    {
        if (RemoteBytesCache.TryGetValue(url, out var cached))
        {
            Volatile.Write(ref cached.LastAccessTicks, Environment.TickCount64);
            return cached.Bytes;
        }

        var task = InFlightRemote.GetOrAdd(
            url,
            key => Task.Run(() => FetchRemoteBytesCoreAsync(key)));
        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    private static async Task<byte[]?> FetchRemoteBytesCoreAsync(string url)
    {
        var entered = false;
        try
        {
            await RemoteGate.WaitAsync().ConfigureAwait(false);
            entered = true;

            if (RemoteBytesCache.TryGetValue(url, out var cached))
            {
                Volatile.Write(ref cached.LastAccessTicks, Environment.TickCount64);
                return cached.Bytes;
            }

            var currentUri = new Uri(url, UriKind.Absolute);
            HttpResponseMessage? resp = null;
            try
            {
                for (var hop = 0; hop <= MaxRemoteRedirects; hop++)
                {
                    if (!IsSafePublicArtworkUri(currentUri))
                    {
                        var safeBlocked = SafeLogTarget(currentUri.AbsoluteUri);
                        LogFailureThrottled($"ssrf|{safeBlocked}", $"Blocked unsafe/internal remote artwork URL: {safeBlocked}");
                        return null;
                    }
                    using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
                    req.Headers.Accept.ParseAdd("image/*");

                    var candidate = await RemoteHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    var statusCode = (int)candidate.StatusCode;
                    if (statusCode is 301 or 302 or 303 or 307 or 308 && hop < MaxRemoteRedirects)
                    {
                        var loc = candidate.Headers.Location;
                        candidate.Dispose();
                        if (loc is null) return null;
                        currentUri = loc.IsAbsoluteUri ? loc : new Uri(currentUri, loc);
                        continue;
                    }
                    resp = candidate;
                    break;
                }
                if (resp is null) return null;
                if (!resp.IsSuccessStatusCode)
                {
                    var safe = SafeLogTarget(url);
                    LogFailureThrottled($"http|{safe}|{(int)resp.StatusCode}",
                        $"Remote artwork HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}) for {safe}");
                    return null;
                }

                var contentLen = resp.Content.Headers.ContentLength;
                if (contentLen.HasValue && (contentLen.Value <= 0 || contentLen.Value > MaxRemoteImageBytes))
                {
                    var safe = SafeLogTarget(url);
                    LogFailureThrottled($"len|{safe}",
                        $"Remote artwork invalid Content-Length={contentLen.Value} for {safe}");
                    return null;
                }

                var mediaType = resp.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrWhiteSpace(mediaType) &&
                    (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                     mediaType.Contains("svg", StringComparison.OrdinalIgnoreCase) ||
                     mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                     mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)))
                {
                    var safe = SafeLogTarget(url);
                    LogFailureThrottled($"type|{safe}|{mediaType}",
                        $"Remote artwork unexpected Content-Type '{mediaType}' for {safe}");
                    return null;
                }

                await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var ms = new MemoryStream(contentLen.HasValue ? (int)Math.Min(contentLen.Value, 256 * 1024) : 32 * 1024);
                var buffer = new byte[16 * 1024];
                int total = 0;
                while (true)
                {
                    var read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                    if (read <= 0) break;
                    total += read;
                    if (total > MaxRemoteImageBytes)
                    {
                        var safe = SafeLogTarget(url);
                        LogFailureThrottled($"size|{safe}",
                            $"Remote artwork exceeded {MaxRemoteImageBytes}B limit for {safe}");
                        return null;
                    }
                    ms.Write(buffer, 0, read);
                }

                var bytes = ms.ToArray();
                if (!LooksLikeImageBytes(bytes))
                {
                    var safe = SafeLogTarget(url);
                    LogFailureThrottled($"magic|{safe}",
                        $"Remote artwork payload rejected ({bytes.Length}B) for {safe}");
                    return null;
                }

                StoreRemoteBytes(url, bytes);
                return bytes;
            }
            finally
            {
                resp?.Dispose();
            }
        }
        catch (Exception ex)
        {
            var safe = SafeLogTarget(url);
            LogFailureThrottled($"fetch|{safe}|{ex.GetType().Name}",
                $"Remote artwork fetch failed ({safe}): {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            if (entered) RemoteGate.Release();
            InFlightRemote.TryRemove(url, out _);
        }
    }

    private static bool LooksLikeImageBytes(byte[] bytes)
    {
        if (bytes.Length < 12) return false;
        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true;
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true;
        // GIF: GIF87a / GIF89a
        if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38) return true;
        // WebP: RIFF....WEBP
        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return true;
        // BMP: BM
        if (bytes[0] == 0x42 && bytes[1] == 0x4D) return true;
        // AVIF/HEIF ISO BMFF ftyp box
        if (bytes[4] == 0x66 && bytes[5] == 0x74 && bytes[6] == 0x79 && bytes[7] == 0x70) return true;
        // ICO: 00 00 01 00
        if (bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0x01 && bytes[3] == 0x00) return true;
        return false;
    }

    private static void StoreRemoteBytes(string url, byte[] bytes)
    {
        RemoteBytesCache[url] = new RemoteCacheEntry(bytes, Environment.TickCount64);
        if (RemoteBytesCache.Count > MaxRemoteCacheEntries && Interlocked.CompareExchange(ref _evictingRemote, 1, 0) == 0)
        {
            try
            {
                var excess = RemoteBytesCache.Count - MaxRemoteCacheEntries;
                if (excess <= 0) return;
                var list = new List<(string Key, long Ticks)>(RemoteBytesCache.Count);
                foreach (var kv in RemoteBytesCache)
                {
                    list.Add((kv.Key, Volatile.Read(ref kv.Value.LastAccessTicks)));
                }
                list.Sort((a, b) => a.Ticks.CompareTo(b.Ticks));
                var toRemove = Math.Min(excess + 16, list.Count);
                for (var i = 0; i < toRemove; i++)
                {
                    RemoteBytesCache.TryRemove(list[i].Key, out _);
                }
            }
            finally
            {
                Volatile.Write(ref _evictingRemote, 0);
            }
        }
    }

    private static byte[]? ReadBytesSafe(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length <= 0 || fs.Length > 32 * 1024 * 1024) return null;
            var data = new byte[fs.Length];
            var read = 0;
            while (read < data.Length)
            {
                var n = fs.Read(data, read, data.Length - read);
                if (n <= 0) break;
                read += n;
            }
            return read == data.Length ? data : null;
        }
        catch (Exception ex)
        {
            var safe = SafeLogTarget(path);
            LogFailureThrottled($"read|{safe}|{ex.GetType().Name}",
                $"Local artwork read failed ({safe}): {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }
}
