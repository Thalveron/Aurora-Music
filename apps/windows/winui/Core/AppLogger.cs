using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// Lightweight, non-blocking local diagnostic logger:
/// - Writes UTF-8 daily logs to %LocalAppData%\AuroraMusic\Logs\aurora-YYYY-MM-DD.log
/// - Async background queue (never blocks UI or audio threads)
/// - 5 MB file rotation, 14-day automatic retention cleanup on startup
/// - Sensitive credential/token/password redaction
/// - Short-window duplicate coalescing to prevent disk spam
/// - Never throws or crashes the host process
/// </summary>
public static class AppLogger
{
    private const long MaxFileBytes = 5L * 1024 * 1024;
    private const int RetentionDays = 14;
    private const int MaxQueueSize = 2048;

    private static readonly BlockingCollection<string> Queue = new(MaxQueueSize);
    private static readonly object DedupLock = new();
    private static readonly ManualResetEventSlim FlushEvent = new(true);
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly object InitLock = new();
    private static string _lastDedupKey = "";
    private static long _lastDedupTicks;
    private static int _lastDedupCount;
    private static string _appVersion = "0.4.x";
    private static volatile bool _initialized;

    private static readonly Regex RedactHeaderSecrets = new(
        @"(?i)\b((?:[\w-]*authorization|(?:set-)?cookie|x-api-key|x-auth-token|x-token|x-access-token|x-plex-token|x-emby-token)\s*[:=]\s*)[^\r\n]*",
        RegexOptions.Compiled);
    private static readonly Regex RedactBearerSecrets = new(
        @"(?i)\b((?:Bearer|Basic)\s+)[A-Za-z0-9._~+/=-]+",
        RegexOptions.Compiled);
    private static readonly Regex RedactMediaBrowserToken = new(
        @"(?i)(MediaBrowser\s+[^""\r\n]*Token="")([^""]*)("")",
        RegexOptions.Compiled);
    private static readonly Regex RedactProxyPathToken = new(
        @"(?i)(/(?:proxy/(?:stream|cover|lyrics)|stream|s|r)/)([^/\s?""']+)",
        RegexOptions.Compiled);
    private static readonly Regex RedactQuerySecrets = new(
        @"(?i)([?&](?:u|user|username|p|password|pass|t|token|s|salt|api_key|apikey|access_token|auth|signature|sig|key|cookie|sign|secret|session|sid|uin|qq|vkey|purview|credential|jwt|X-Emby-Token|X-Plex-Token)=)([^&\s""']+)",
        RegexOptions.Compiled);
    private static readonly Regex RedactJsonSecrets = new(
        @"(?i)(""(?:password|pass|token|secret|apiKey|authorization|cookie|accessToken|access_token|refreshToken|refresh_token|sessionId|memberToken|roomToken|hostToken|userVariables|pw)""\s*:\s*"")([^""]*)("")",
        RegexOptions.Compiled);
    private static readonly Regex RedactBasicUrl = new(
        @"(?i)(https?://)([^:@/\s]+):([^@/\s]+)@",
        RegexOptions.Compiled);

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraMusic",
        "Logs");

    public static void Initialize(string? version = null)
    {
        if (!string.IsNullOrWhiteSpace(version)) _appVersion = version.Trim();
        if (_initialized) return;
        lock (InitLock)
        {
            if (_initialized) return;
            _initialized = true;
        }

        try
        {
            Directory.CreateDirectory(LogDirectory);
            CleanupOldLogs();
        }
        catch
        {
            // Logging setup must never crash startup
        }

        var writer = new Thread(WriterLoop)
        {
            Name = "aurora-winui-logger",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        writer.Start();
    }

    public static void Warn(string module, string message, Exception? ex = null) =>
        Log("WARN", module, message, ex, immediateFlush: false);

    public static void Error(string module, string message, Exception? ex = null) =>
        Log("ERROR", module, message, ex, immediateFlush: false);

    public static void Diag(string module, string message) =>
        Log("DIAG", module, message, null, immediateFlush: false);

    public static void Fatal(string module, string message, Exception? ex = null) =>
        Log("FATAL", module, message, ex, immediateFlush: true);

    public static void Flush(int timeoutMs = 1500)
    {
        try
        {
            FlushEvent.Wait(timeoutMs);
        }
        catch { }
    }

    private static void Log(string level, string module, string message, Exception? ex, bool immediateFlush)
    {
        try
        {
            if (!_initialized) Initialize();

            var cleanMsg = Redact(message ?? "");
            var dedupKey = $"{level}|{module}|{cleanMsg}|{ex?.GetType().Name}";
            var nowTicks = Environment.TickCount64;
            string? coalesceNote = null;

            if (!immediateFlush)
            {
                lock (DedupLock)
                {
                    if (dedupKey == _lastDedupKey && nowTicks - _lastDedupTicks < 5000)
                    {
                        _lastDedupCount++;
                        return;
                    }
                    if (_lastDedupCount > 0)
                    {
                        coalesceNote = $"[Previous identical message repeated {_lastDedupCount} more time(s)]";
                        _lastDedupCount = 0;
                    }
                    _lastDedupKey = dedupKey;
                    _lastDedupTicks = nowTicks;
                }
            }

            var ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            var tid = Environment.CurrentManagedThreadId;
            var sb = new StringBuilder(256);
            if (coalesceNote is not null)
            {
                sb.Append(ts).Append(" [DIAG] [Logger] [T").Append(tid).Append("] [v").Append(_appVersion).Append("] ")
                  .AppendLine(coalesceNote);
            }
            sb.Append(ts)
              .Append(" [").Append(level).Append("] [").Append(module).Append("] [T").Append(tid)
              .Append("] [v").Append(_appVersion).Append("] ")
              .Append(cleanMsg);
            if (ex is not null)
            {
                sb.AppendLine();
                sb.Append(Redact(ex.ToString()));
            }
            sb.AppendLine();

            var entry = sb.ToString();
            if (immediateFlush)
            {
                WriteEntryDirect(entry);
                return;
            }

            FlushEvent.Reset();
            Queue.TryAdd(entry);
        }
        catch
        {
            // Never propagate logging errors
        }
    }

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var clean = RedactHeaderSecrets.Replace(text, "$1***");
        clean = RedactBearerSecrets.Replace(clean, "$1***");
        clean = RedactMediaBrowserToken.Replace(clean, "$1***$3");
        clean = RedactProxyPathToken.Replace(clean, "$1***");
        var s = RedactQuerySecrets.Replace(clean, "$1***");
        s = RedactJsonSecrets.Replace(s, "$1***$3");
        s = RedactBasicUrl.Replace(s, "$1$2:***@");
        return s;
    }

    private static void WriterLoop()
    {
        try
        {
            foreach (var entry in Queue.GetConsumingEnumerable())
            {
                WriteEntryDirect(entry);
                if (Queue.Count == 0) FlushEvent.Set();
            }
        }
        catch
        {
            // Keep silent on process exit
        }
    }

    private static readonly object FileLock = new();

    private static void WriteEntryDirect(string entry)
    {
        lock (FileLock)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                var path = ResolveLogFilePath();
                File.AppendAllText(path, entry, Utf8NoBom);
            }
            catch
            {
                // Disk full / permission denied must never crash the app
            }
        }
    }

    private static string ResolveLogFilePath()
    {
        var date = DateTime.Now.ToString("yyyy-MM-dd");
        var basePath = Path.Combine(LogDirectory, $"aurora-{date}.log");
        if (!File.Exists(basePath) || new FileInfo(basePath).Length < MaxFileBytes)
        {
            return basePath;
        }
        for (var i = 1; i <= 99; i++)
        {
            var rotated = Path.Combine(LogDirectory, $"aurora-{date}.{i}.log");
            if (!File.Exists(rotated) || new FileInfo(rotated).Length < MaxFileBytes)
            {
                return rotated;
            }
        }
        return basePath;
    }

    private static void CleanupOldLogs()
    {
        try
        {
            var cutoff = DateTime.Now.AddDays(-RetentionDays);
            foreach (var file in Directory.GetFiles(LogDirectory, "aurora-*.log"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff)
                    {
                        File.Delete(file);
                    }
                }
                catch { }
            }
        }
        catch { }
    }
}
