using System;
using System.IO;
using System.Runtime.InteropServices;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Ambient;

/// <summary>
/// Validated local ambient audio file metadata for one of the 10 ambient slots.
/// </summary>
public sealed record AmbientSlotFile(
    string FullPath,
    string SanitizedPath,
    string ExtensionUpper,
    long LengthBytes,
    long LastWriteUtcTicks,
    bool IsUserCustom = false);

/// <summary>
/// Discovers and validates user custom overrides and built-in ambient audio files for the 10 sound slots.
/// Strict extension whitelist (.flac / .wav / .ogg / .mp3) and size bounds (64 B .. 100 MB).
/// </summary>
public static class AmbientFileResolver
{
    public const long MinFileBytes = 64L;
    public const long MaxFileBytes = 100L * 1024L * 1024L;

    public static readonly string[] SlotBaseNames =
    {
        "rain",
        "thunder",
        "ocean",
        "stream",
        "fireplace",
        "wind",
        "night",
        "cafe",
        "pink",
        "brown",
    };

    // Priority order when multiple formats exist for the same slot: lossless first, then compressed.
    public static readonly string[] AllowedExtensions =
    {
        ".flac",
        ".wav",
        ".ogg",
        ".mp3",
    };

    public static readonly string[] AllowedPosterExtensions =
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".webp",
    };

    public const long MinPosterBytes = 1024L;
    public const long MaxPosterBytes = 12L * 1024L * 1024L;

    public static string UserAmbientDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraMusic",
        "Ambient");

    /// <summary>
    /// Per-card user custom audio overrides (takes precedence over built-in defaults).
    /// </summary>
    public static string UserCustomAmbientDirectory => Path.Combine(UserAmbientDirectory, "custom");

    public static string AppAmbientDirectory => Path.Combine(AppContext.BaseDirectory, "ambient");

    private static (string Dir, string Label, bool IsUserCustom)[] GetAudioSearchRoots()
    {
        var customDir = UserCustomAmbientDirectory;
        var appDir = AppAmbientDirectory;
        var parentAmbient = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "ambient"));

        if (!string.Equals(parentAmbient, Path.GetFullPath(appDir), StringComparison.OrdinalIgnoreCase))
        {
            return new[]
            {
                (customDir, "[UserCustom]", true),
                (appDir, "[BuiltInAmbient]", false),
                (parentAmbient, "[InstallAmbient]", false),
            };
        }

        return new[]
        {
            (customDir, "[UserCustom]", true),
            (appDir, "[BuiltInAmbient]", false),
        };
    }

    private static (string Dir, string Label)[] GetBuiltInRoots()
    {
        var appDir = AppAmbientDirectory;
        var parentAmbient = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "ambient"));

        if (!string.Equals(parentAmbient, Path.GetFullPath(appDir), StringComparison.OrdinalIgnoreCase))
        {
            return new[]
            {
                (appDir, "[BuiltInAmbient]"),
                (parentAmbient, "[InstallAmbient]"),
            };
        }

        return new[]
        {
            (appDir, "[BuiltInAmbient]"),
        };
    }

    public static AmbientSlotFile?[] ScanAllSlots()
    {
        var results = new AmbientSlotFile?[SlotBaseNames.Length];
        var roots = GetAudioSearchRoots();

        for (var i = 0; i < SlotBaseNames.Length; i++)
        {
            results[i] = FindSlotFile(SlotBaseNames[i], roots);
        }

        return results;
    }

    private static AmbientSlotFile? FindSlotFile(string baseName, (string Dir, string Label, bool IsUserCustom)[] roots)
    {
        foreach (var (dir, label, isUserCustom) in roots)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;

                foreach (var ext in AllowedExtensions)
                {
                    var candidatePath = Path.Combine(dir, baseName + ext);
                    if (!File.Exists(candidatePath)) continue;

                    var info = new FileInfo(candidatePath);
                    if ((info.Attributes & FileAttributes.Directory) != 0) continue;

                    var actualExt = info.Extension;
                    if (!IsAllowedExtension(actualExt))
                    {
                        AppLogger.Warn("AmbientSoundEngine", $"Rejected {label}\\{info.Name}: unsupported extension");
                        continue;
                    }

                    var len = info.Length;
                    if (len < MinFileBytes || len > MaxFileBytes)
                    {
                        AppLogger.Warn(
                            "AmbientSoundEngine",
                            $"Skipped {label}\\{info.Name}: file size {len} bytes outside allowed range ({MinFileBytes}..{MaxFileBytes})");
                        continue;
                    }

                    if (!HasValidAudioMagic(info.FullName, actualExt))
                    {
                        AppLogger.Warn(
                            "AmbientSoundEngine",
                            $"Skipped {label}\\{info.Name}: invalid audio file signature");
                        continue;
                    }

                    var extUpper = actualExt.TrimStart('.').ToUpperInvariant();
                    return new AmbientSlotFile(
                        FullPath: info.FullName,
                        SanitizedPath: $"{label}\\{info.Name}",
                        ExtensionUpper: extUpper,
                        LengthBytes: len,
                        LastWriteUtcTicks: info.LastWriteTimeUtc.Ticks,
                        IsUserCustom: isUserCustom);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AmbientSoundEngine", $"Failed scanning {label} for slot '{baseName}': {ex.Message}");
            }
        }

        return null;
    }

    public static bool IsAllowedExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext)) return false;
        for (var i = 0; i < AllowedExtensions.Length; i++)
        {
            if (string.Equals(ext, AllowedExtensions[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool HasUserSlotFile(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= SlotBaseNames.Length) return false;
        var baseName = SlotBaseNames[slotIndex];
        var dir = UserCustomAmbientDirectory;
        try
        {
            if (!Directory.Exists(dir)) return false;
            foreach (var ext in AllowedExtensions)
            {
                var candidate = Path.Combine(dir, baseName + ext);
                if (File.Exists(candidate)) return true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"HasUserSlotFile check failed for slot '{baseName}': {ex.Message}");
        }
        return false;
    }

    public static bool ValidateExternalAudioFile(string sourcePath, out string? normalizedExt, out string? errorCode)
    {
        normalizedExt = null;
        errorCode = null;
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                errorCode = "not_found";
                return false;
            }
            var info = new FileInfo(sourcePath);
            if ((info.Attributes & FileAttributes.Directory) != 0)
            {
                errorCode = "not_file";
                return false;
            }
            var ext = info.Extension;
            if (!IsAllowedExtension(ext))
            {
                errorCode = "unsupported_extension";
                return false;
            }
            var len = info.Length;
            if (len < MinFileBytes || len > MaxFileBytes)
            {
                errorCode = "invalid_size";
                return false;
            }
            if (!HasValidAudioMagic(info.FullName, ext))
            {
                errorCode = "invalid_header";
                return false;
            }
            normalizedExt = ext.ToLowerInvariant();
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"ValidateExternalAudioFile failed: {ex.Message}");
            errorCode = "io_error";
            return false;
        }
    }

    public static bool DeleteUserSlotFiles(int slotIndex, string? keepExactPath = null)
    {
        if (slotIndex < 0 || slotIndex >= SlotBaseNames.Length) return false;
        var baseName = SlotBaseNames[slotIndex];
        var dir = UserCustomAmbientDirectory;
        var removedAny = false;
        var normalizedKeep = string.IsNullOrWhiteSpace(keepExactPath) ? null : Path.GetFullPath(keepExactPath);
        try
        {
            if (!Directory.Exists(dir)) return false;
            foreach (var ext in AllowedExtensions)
            {
                var candidate = Path.Combine(dir, baseName + ext);
                if (!File.Exists(candidate)) continue;
                if (normalizedKeep is not null
                    && string.Equals(Path.GetFullPath(candidate), normalizedKeep, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                File.Delete(candidate);
                removedAny = true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"DeleteUserSlotFiles failed for slot '{baseName}': {ex.Message}");
            throw;
        }
        return removedAny;
    }

    /// <summary>
    /// Resolves read-only built-in poster artwork bundled with the application.
    /// External user poster overrides are intentionally unsupported.
    /// </summary>
    public static string? FindPosterPath(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= SlotBaseNames.Length) return null;
        var baseName = SlotBaseNames[slotIndex];
        var roots = GetBuiltInRoots();

        foreach (var (dir, label) in roots)
        {
            var posterDir = Path.Combine(dir, "posters");
            try
            {
                if (!Directory.Exists(posterDir)) continue;
                foreach (var ext in AllowedPosterExtensions)
                {
                    var candidate = Path.Combine(posterDir, baseName + ext);
                    if (!File.Exists(candidate)) continue;

                    var info = new FileInfo(candidate);
                    if ((info.Attributes & FileAttributes.Directory) != 0) continue;
                    if (info.Length < MinPosterBytes || info.Length > MaxPosterBytes)
                    {
                        AppLogger.Warn("AmbientView", $"Skipped poster {label}\\posters\\{info.Name}: invalid size ({info.Length} bytes)");
                        continue;
                    }
                    if (!HasValidImageMagic(info.FullName))
                    {
                        AppLogger.Warn("AmbientView", $"Skipped poster {label}\\posters\\{info.Name}: invalid image header");
                        continue;
                    }
                    return info.FullName;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AmbientView", $"Poster scan warning in {label}\\posters for '{baseName}': {ex.Message}");
            }
        }

        return null;
    }

    private static bool HasValidAudioMagic(string path, string ext)
    {
        try
        {
            Span<byte> header = stackalloc byte[12];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = fs.Read(header);
            if (read < 4) return false;

            if (string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase))
            {
                return header[0] == 0x4F && header[1] == 0x67 && header[2] == 0x67 && header[3] == 0x53; // OggS
            }
            if (string.Equals(ext, ".flac", StringComparison.OrdinalIgnoreCase))
            {
                return header[0] == 0x66 && header[1] == 0x4C && header[2] == 0x61 && header[3] == 0x43; // fLaC
            }
            if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase))
            {
                return read >= 12
                    && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 // RIFF
                    && header[8] == 0x57 && header[9] == 0x41 && header[10] == 0x56 && header[11] == 0x45; // WAVE
            }
            if (string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase))
            {
                var isId3 = header[0] == 0x49 && header[1] == 0x44 && header[2] == 0x33;
                var isSync = header[0] == 0xFF && (header[1] & 0xE0) == 0xE0;
                return isId3 || isSync;
            }
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"Audio signature check failed: {ex.Message}");
            return false;
        }
    }

    private static bool HasValidImageMagic(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[12];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var read = fs.Read(header);
            if (read < 4) return false;

            // JPEG: FF D8 FF
            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return true;
            // PNG: 89 50 4E 47
            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) return true;
            // WEBP: RIFF....WEBP
            if (read >= 12
                && header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46
                && header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50) return true;
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView", $"Poster header check failed: {ex.Message}");
            return false;
        }
    }
}

/// <summary>
/// Decodes local audio (.flac / .wav / .ogg / .mp3) to 44.1 kHz stereo float PCM via inbox
/// Windows Media Foundation (mfplat.dll + mfreadwrite.dll) with seamless equal-power crossfade looping.
/// Completely independent of libmpv / MpvAudioEngine.
/// </summary>
internal sealed class AmbientSampleTrack : IDisposable
{
    public const int TargetSampleRate = 44100;
    private const int FadeFrames = TargetSampleRate / 2; // 0.5 s equal-power loop crossfade
    private const int MinValidFrames = TargetSampleRate / 10; // 0.1 s minimum clip length
    private const int RingCapacityFrames = 65536; // ~1.48 s stereo lookahead ring (~512 KB)

    private readonly AmbientSlotFile _descriptor;
    private IMFSourceReader? _reader;
    private bool _disposed;
    private bool _faulted;

    // Source stream properties from Media Foundation
    private int _srcSampleRate;
    private int _srcChannels;
    private int _srcBitsPerSample;
    private bool _srcIsFloat;

    // Linear resampler state (srcSampleRate -> 44100 Hz stereo)
    private double _resampleRatio;
    private double _resamplePos;
    private float _prevL;
    private float _prevR;
    private bool _hasPrevFrame;
    private float[] _srcChunkInterleaved = Array.Empty<float>();
    private byte[] _rawReadBuffer = Array.Empty<byte>();
    private int _srcChunkFrames;
    private int _srcChunkOffset;

    // Short-clip RAM loop mode (clips <= 1.0 s)
    private float[]? _shortLoopStereo;
    private int _shortLoopFrames;
    private int _shortLoopPos;

    // Streaming lookahead mode (clips > 1.0 s)
    private readonly float[] _ring = new float[RingCapacityFrames * 2];
    private int _ringHead;
    private int _ringCount;
    private float[]? _headCrossfadeStereo;
    private bool _loopWrapFailed;

    public AmbientSlotFile Descriptor => _descriptor;
    public bool IsFaulted => _faulted;

    private AmbientSampleTrack(AmbientSlotFile descriptor)
    {
        _descriptor = descriptor;
    }

    public static bool TryStartupMediaFoundation()
    {
        try
        {
            var hr = MFStartup(MfVersion, MfStartupLite);
            if (hr < 0)
            {
                AppLogger.Warn("AmbientSoundEngine", $"MFStartup failed (HRESULT 0x{hr:X8}); falling back to procedural synth");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"Media Foundation unavailable: {ex.Message}");
            return false;
        }
    }

    public static void ShutdownMediaFoundation()
    {
        try
        {
            MFShutdown();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"MFShutdown warning: {ex.Message}");
        }
    }

    public static AmbientSampleTrack? TryOpen(AmbientSlotFile file)
    {
        var track = new AmbientSampleTrack(file);
        if (!track.Initialize())
        {
            track.Dispose();
            return null;
        }
        return track;
    }

    private bool Initialize()
    {
        try
        {
            if (!OpenSourceReader())
            {
                return false;
            }

            // Pull initial frames: enough for 2x FadeFrames to decide short-loop vs streaming mode.
            var eof = FillRingUntil(FadeFrames * 2);
            if (_ringCount < MinValidFrames)
            {
                AppLogger.Warn(
                    "AmbientSoundEngine",
                    $"Skipped {_descriptor.SanitizedPath}: decoded audio too short ({_ringCount} frames); using procedural fallback");
                return false;
            }

            if (eof)
            {
                // Short clip (0.1 s .. 1.0 s): bake equal-power crossfade in RAM and release file handle immediately.
                var total = _ringCount;
                var fade = Math.Min(FadeFrames, total / 4);
                var loopLen = total - fade;
                if (loopLen < MinValidFrames / 2)
                {
                    loopLen = total;
                    fade = 0;
                }

                var raw = new float[total * 2];
                for (var i = 0; i < total; i++)
                {
                    var idx = ((_ringHead + i) % RingCapacityFrames) * 2;
                    raw[i * 2] = _ring[idx];
                    raw[i * 2 + 1] = _ring[idx + 1];
                }

                if (fade > 0)
                {
                    for (var k = 0; k < fade; k++)
                    {
                        var t = (float)k / fade;
                        var headGain = MathF.Sin(t * MathF.PI * 0.5f);
                        var tailGain = MathF.Cos(t * MathF.PI * 0.5f);
                        var hIdx = k * 2;
                        var tIdx = (loopLen + k) * 2;
                        raw[hIdx] = raw[hIdx] * headGain + raw[tIdx] * tailGain;
                        raw[hIdx + 1] = raw[hIdx + 1] * headGain + raw[tIdx + 1] * tailGain;
                    }
                }

                _shortLoopStereo = raw;
                _shortLoopFrames = loopLen;
                _shortLoopPos = 0;
                ReleaseReader();
                AppLogger.Diag(
                    "AmbientSoundEngine",
                    $"Loaded local sample {_descriptor.SanitizedPath} ({_srcSampleRate} Hz, {_srcChannels}ch, RAM loop {loopLen} frames)");
                return true;
            }

            // Streaming mode (> 1.0 s): snapshot first FadeFrames for seamless equal-power loop crossfade.
            _headCrossfadeStereo = new float[FadeFrames * 2];
            for (var i = 0; i < FadeFrames; i++)
            {
                var idx = ((_ringHead + i) % RingCapacityFrames) * 2;
                _headCrossfadeStereo[i * 2] = _ring[idx];
                _headCrossfadeStereo[i * 2 + 1] = _ring[idx + 1];
            }

            AppLogger.Diag(
                "AmbientSoundEngine",
                $"Loaded local sample {_descriptor.SanitizedPath} ({_srcSampleRate} Hz, {_srcChannels}ch, streaming seamless loop)");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn(
                "AmbientSoundEngine",
                $"Failed to decode {_descriptor.SanitizedPath} ({ex.GetType().Name}: {ex.Message}); falling back to procedural synth");
            return false;
        }
    }

    private bool OpenSourceReader()
    {
        ReleaseReader();
        _srcChunkFrames = 0;
        _srcChunkOffset = 0;
        _resamplePos = 0.0;
        _hasPrevFrame = false;

        var hr = MFCreateSourceReaderFromURL(_descriptor.FullPath, IntPtr.Zero, out var reader);
        if (hr < 0 || reader is null)
        {
            AppLogger.Warn(
                "AmbientSoundEngine",
                $"Cannot open {_descriptor.SanitizedPath} via Media Foundation (HRESULT 0x{hr:X8}); falling back to procedural synth");
            return false;
        }
        _reader = reader;

        hr = reader.SetStreamSelection(MfSourceReaderAllStreams, false);
        if (hr < 0)
        {
            AppLogger.Warn("AmbientSoundEngine", $"SetStreamSelection(ALL, false) failed for {_descriptor.SanitizedPath} (0x{hr:X8})");
            return false;
        }

        hr = reader.SetStreamSelection(MfSourceReaderFirstAudioStream, true);
        if (hr < 0)
        {
            AppLogger.Warn("AmbientSoundEngine", $"No audio stream in {_descriptor.SanitizedPath} (0x{hr:X8})");
            return false;
        }

        // Request uncompressed IEEE float first (preserves 24-bit FLAC headroom), falling back to 16-bit PCM.
        if (!TryConfigureOutputType(reader, MfAudioFormatFloat, isFloat: true)
            && !TryConfigureOutputType(reader, MfAudioFormatPcm, isFloat: false))
        {
            AppLogger.Warn(
                "AmbientSoundEngine",
                $"Unsupported audio codec in {_descriptor.SanitizedPath}; falling back to procedural synth");
            return false;
        }

        hr = reader.GetCurrentMediaType(MfSourceReaderFirstAudioStream, out var currentType);
        if (hr < 0 || currentType is null)
        {
            AppLogger.Warn("AmbientSoundEngine", $"GetCurrentMediaType failed for {_descriptor.SanitizedPath} (0x{hr:X8})");
            return false;
        }

        try
        {
            var gMajor = MfMtAudioNumChannels;
            if (currentType.GetUINT32(ref gMajor, out var ch) < 0) ch = 2;
            var gRate = MfMtAudioSamplesPerSecond;
            if (currentType.GetUINT32(ref gRate, out var rate) < 0) rate = TargetSampleRate;
            var gBits = MfMtAudioBitsPerSample;
            if (currentType.GetUINT32(ref gBits, out var bits) < 0) bits = _srcIsFloat ? 32u : 16u;
            var gSub = MfMtSubtype;
            if (currentType.GetGUID(ref gSub, out var sub) >= 0)
            {
                _srcIsFloat = sub == MfAudioFormatFloat;
            }

            if (ch < 1 || ch > 8 || rate < 8000 || rate > 384000 || (bits != 16 && bits != 24 && bits != 32))
            {
                AppLogger.Warn(
                    "AmbientSoundEngine",
                    $"Unsupported decoded PCM format in {_descriptor.SanitizedPath} ({rate} Hz, {ch}ch, {bits}-bit)");
                return false;
            }

            _srcChannels = (int)ch;
            _srcSampleRate = (int)rate;
            _srcBitsPerSample = (int)bits;
            _resampleRatio = (double)_srcSampleRate / TargetSampleRate;
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(currentType);
        }
    }

    private bool TryConfigureOutputType(IMFSourceReader reader, Guid subtype, bool isFloat)
    {
        var hr = MFCreateMediaType(out var mediaType);
        if (hr < 0 || mediaType is null) return false;

        try
        {
            var gMajorKey = MfMtMajorType;
            var gAudio = MfMediaTypeAudio;
            if (mediaType.SetGUID(ref gMajorKey, ref gAudio) < 0) return false;

            var gSubKey = MfMtSubtype;
            var gSubVal = subtype;
            if (mediaType.SetGUID(ref gSubKey, ref gSubVal) < 0) return false;

            hr = reader.SetCurrentMediaType(MfSourceReaderFirstAudioStream, IntPtr.Zero, mediaType);
            if (hr < 0) return false;

            _srcIsFloat = isFloat;
            return true;
        }
        finally
        {
            Marshal.ReleaseComObject(mediaType);
        }
    }

    public bool ReadFrame(out float left, out float right)
    {
        left = 0f;
        right = 0f;
        if (_disposed || _faulted) return false;

        if (_shortLoopStereo is not null)
        {
            var idx = _shortLoopPos * 2;
            left = _shortLoopStereo[idx];
            right = _shortLoopStereo[idx + 1];
            _shortLoopPos++;
            if (_shortLoopPos >= _shortLoopFrames) _shortLoopPos = 0;
            return true;
        }

        // Streaming mode: keep at least FadeFrames + margin buffered so EOF crossfade is always seamless.
        if (_ringCount <= FadeFrames + 1024 && !_loopWrapFailed)
        {
            RefillStreamingWithSeamlessLoop();
        }

        if (_ringCount <= 0)
        {
            _faulted = true;
            return false;
        }

        var rIdx = _ringHead * 2;
        left = _ring[rIdx];
        right = _ring[rIdx + 1];
        _ringHead = (_ringHead + 1) % RingCapacityFrames;
        _ringCount--;
        return true;
    }

    private void RefillStreamingWithSeamlessLoop()
    {
        try
        {
            var target = Math.Min(RingCapacityFrames - 1024, FadeFrames + 8192);
            var hitEof = FillRingUntil(target);
            if (!hitEof) return;

            // Blend the final FadeFrames sitting in the ring tail with the cached head using equal-power gains.
            var head = _headCrossfadeStereo;
            var xfade = head is not null ? Math.Min(_ringCount, FadeFrames) : 0;
            if (xfade > 0 && head is not null)
            {
                var tailStartOffset = _ringCount - xfade;
                for (var k = 0; k < xfade; k++)
                {
                    var t = (float)k / xfade;
                    var tailGain = MathF.Cos(t * MathF.PI * 0.5f);
                    var headGain = MathF.Sin(t * MathF.PI * 0.5f);
                    var ringIdx = ((_ringHead + tailStartOffset + k) % RingCapacityFrames) * 2;
                    var headIdx = k * 2;
                    _ring[ringIdx] = _ring[ringIdx] * tailGain + head[headIdx] * headGain;
                    _ring[ringIdx + 1] = _ring[ringIdx + 1] * tailGain + head[headIdx + 1] * headGain;
                }
            }

            if (!SeekReaderToStart())
            {
                _loopWrapFailed = true;
                _faulted = true;
                return;
            }

            // Skip the xfade head frames that were just blended into the tail so the seam is sample-continuous.
            if (xfade > 0)
            {
                SkipResampledFrames(xfade);
            }

            FillRingUntil(target);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"Streaming decode error in {_descriptor.SanitizedPath}: {ex.Message}");
            _loopWrapFailed = true;
            _faulted = true;
        }
    }

    private bool SeekReaderToStart()
    {
        if (_reader is not null)
        {
            var guidNull = Guid.Empty;
            var posZero = PropVariant.FromInt64(0);
            var hr = _reader.SetCurrentPosition(ref guidNull, ref posZero);
            if (hr >= 0)
            {
                _srcChunkFrames = 0;
                _srcChunkOffset = 0;
                _resamplePos = 0.0;
                _hasPrevFrame = false;
                return true;
            }
            AppLogger.Diag("AmbientSoundEngine", $"SetCurrentPosition returned 0x{hr:X8} for {_descriptor.SanitizedPath}; reopening reader");
        }

        return OpenSourceReader();
    }

    private void SkipResampledFrames(int framesToSkip)
    {
        var skipped = 0;
        while (skipped < framesToSkip)
        {
            if (!TryProduceResampledFrame(out _, out _))
            {
                break;
            }
            skipped++;
        }
    }

    /// <summary>Fills the ring up to <paramref name="targetCount"/> frames. Returns true if source hit EOF.</summary>
    private bool FillRingUntil(int targetCount)
    {
        while (_ringCount < targetCount && _ringCount < RingCapacityFrames)
        {
            if (!TryProduceResampledFrame(out var l, out var r))
            {
                return true;
            }
            var writeSlot = ((_ringHead + _ringCount) % RingCapacityFrames) * 2;
            _ring[writeSlot] = l;
            _ring[writeSlot + 1] = r;
            _ringCount++;
        }
        return false;
    }

    private bool TryProduceResampledFrame(out float left, out float right)
    {
        left = 0f;
        right = 0f;

        if (!_hasPrevFrame)
        {
            if (!TryReadSourceStereoFrame(out _prevL, out _prevR))
            {
                return false;
            }
            _hasPrevFrame = true;
            _resamplePos = 0.0;
            if (_srcSampleRate == TargetSampleRate)
            {
                left = _prevL;
                right = _prevR;
                _hasPrevFrame = false;
                return true;
            }
        }

        if (_srcSampleRate == TargetSampleRate)
        {
            left = _prevL;
            right = _prevR;
            _hasPrevFrame = false;
            return true;
        }

        // Linear interpolation resampler: advance source frames until _resamplePos < 1.0
        while (_resamplePos >= 1.0)
        {
            if (!TryReadSourceStereoFrame(out _prevL, out _prevR))
            {
                return false;
            }
            _resamplePos -= 1.0;
        }

        if (!TryPeekNextSourceStereoFrame(out var nextL, out var nextR))
        {
            // Emit final frame cleanly before signalling EOF on next pull
            left = _prevL;
            right = _prevR;
            _hasPrevFrame = false;
            return true;
        }

        var frac = (float)_resamplePos;
        left = _prevL + (nextL - _prevL) * frac;
        right = _prevR + (nextR - _prevR) * frac;
        _resamplePos += _resampleRatio;
        return true;
    }

    private bool TryReadSourceStereoFrame(out float left, out float right)
    {
        left = 0f;
        right = 0f;
        if (_srcChunkOffset >= _srcChunkFrames)
        {
            if (!DecodeNextSampleChunk()) return false;
        }
        var idx = _srcChunkOffset * 2;
        left = _srcChunkInterleaved[idx];
        right = _srcChunkInterleaved[idx + 1];
        _srcChunkOffset++;
        return true;
    }

    private bool TryPeekNextSourceStereoFrame(out float left, out float right)
    {
        left = 0f;
        right = 0f;
        if (_srcChunkOffset >= _srcChunkFrames)
        {
            if (!DecodeNextSampleChunk()) return false;
        }
        var idx = _srcChunkOffset * 2;
        left = _srcChunkInterleaved[idx];
        right = _srcChunkInterleaved[idx + 1];
        return true;
    }

    private bool DecodeNextSampleChunk()
    {
        if (_reader is null) return false;

        while (true)
        {
            var hr = _reader.ReadSample(
                MfSourceReaderFirstAudioStream,
                0,
                out _,
                out var flags,
                out _,
                out var sample);

            if (hr < 0)
            {
                AppLogger.Warn("AmbientSoundEngine", $"ReadSample failed for {_descriptor.SanitizedPath} (0x{hr:X8})");
                _faulted = true;
                return false;
            }

            if ((flags & MfSourceReaderfEndOfStream) != 0)
            {
                if (sample is not null) Marshal.ReleaseComObject(sample);
                return false;
            }

            if (sample is null) continue;

            try
            {
                hr = sample.ConvertToContiguousBuffer(out var buffer);
                if (hr < 0 || buffer is null) continue;

                try
                {
                    hr = buffer.Lock(out var dataPtr, out _, out var currentLen);
                    if (hr < 0 || dataPtr == IntPtr.Zero || currentLen == 0) continue;

                    try
                    {
                        var bytesPerSample = _srcBitsPerSample / 8;
                        var frameBytes = bytesPerSample * _srcChannels;
                        if (frameBytes <= 0) continue;

                        var frames = (int)(currentLen / (uint)frameBytes);
                        if (frames <= 0) continue;

                        if (_srcChunkInterleaved.Length < frames * 2)
                        {
                            _srcChunkInterleaved = new float[frames * 2];
                        }

                        ConvertBytesToStereoFloat(dataPtr, frames, bytesPerSample, _srcChunkInterleaved);
                        _srcChunkFrames = frames;
                        _srcChunkOffset = 0;
                        return true;
                    }
                    finally
                    {
                        buffer.Unlock();
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(buffer);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(sample);
            }
        }
    }

    private void ConvertBytesToStereoFloat(IntPtr dataPtr, int frames, int bytesPerSample, float[] dest)
    {
        var ch = _srcChannels;
        var frameBytes = bytesPerSample * ch;
        var totalBytes = frames * frameBytes;
        if (_rawReadBuffer.Length < totalBytes)
        {
            _rawReadBuffer = new byte[totalBytes];
        }
        Marshal.Copy(dataPtr, _rawReadBuffer, 0, totalBytes);

        for (var f = 0; f < frames; f++)
        {
            var baseOffset = f * frameBytes;
            var l = ReadSampleAsFloat(_rawReadBuffer, baseOffset, bytesPerSample, _srcIsFloat);
            var r = ch >= 2
                ? ReadSampleAsFloat(_rawReadBuffer, baseOffset + bytesPerSample, bytesPerSample, _srcIsFloat)
                : l;

            dest[f * 2] = Math.Clamp(l, -1f, 1f);
            dest[f * 2 + 1] = Math.Clamp(r, -1f, 1f);
        }
    }

    private static float ReadSampleAsFloat(byte[] buf, int offset, int bytesPerSample, bool isFloat)
    {
        if (isFloat && bytesPerSample == 4)
        {
            var val = BitConverter.ToSingle(buf, offset);
            return float.IsFinite(val) ? val : 0f;
        }
        if (bytesPerSample == 2)
        {
            var s16 = (short)(buf[offset] | (buf[offset + 1] << 8));
            return s16 / 32768f;
        }
        if (bytesPerSample == 3)
        {
            var s24 = buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16);
            if ((s24 & 0x800000) != 0) s24 |= unchecked((int)0xFF000000);
            return s24 / 8388608f;
        }
        if (bytesPerSample == 4)
        {
            var s32 = BitConverter.ToInt32(buf, offset);
            return s32 / 2147483648f;
        }
        return 0f;
    }

    private void ReleaseReader()
    {
        if (_reader is not null)
        {
            try
            {
                Marshal.ReleaseComObject(_reader);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AmbientSoundEngine", $"ReleaseComObject(IMFSourceReader) warning: {ex.Message}");
            }
            _reader = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseReader();
        _shortLoopStereo = null;
        _headCrossfadeStereo = null;
        _srcChunkInterleaved = Array.Empty<float>();
        _rawReadBuffer = Array.Empty<byte>();
    }

    // ---- Windows Media Foundation P/Invoke & COM Interop ----
    private const uint MfVersion = 0x00020070;
    private const uint MfStartupLite = 0x00000001;
    private const uint MfSourceReaderFirstAudioStream = 0xFFFFFFFD;
    private const uint MfSourceReaderAllStreams = 0xFFFFFFFE;
    private const uint MfSourceReaderfEndOfStream = 0x00000002;

    private static readonly Guid MfMtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MfMediaTypeAudio = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid MfMtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MfAudioFormatPcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid MfAudioFormatFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid MfMtAudioNumChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid MfMtAudioSamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid MfMtAudioBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfreadwrite.dll", ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(
        [MarshalAs(UnmanagedType.LPWStr)] string pwszURL,
        IntPtr pAttributes,
        out IMFSourceReader ppSourceReader);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public long hVal;
        public long pad;

        public static PropVariant FromInt64(long value) => new() { vt = 20 /* VT_I8 */, hVal = value };
    }

    [ComImport]
    [Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        // IMFAttributes (30 methods in exact vtable order)
        [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int Compare(IntPtr pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IntPtr pDest);

        // IMFMediaType (5 methods)
        [PreserveSig] int GetMajorType(out Guid pguidMajorType);
        [PreserveSig] int IsCompressedFormat([MarshalAs(UnmanagedType.Bool)] out bool pfCompressed);
        [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
        [PreserveSig] int GetRepresentation(Guid guidRepresentation, out IntPtr ppvRepresentation);
        [PreserveSig] int FreeRepresentation(Guid guidRepresentation, IntPtr pvRepresentation);
    }

    [ComImport]
    [Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
    }

    [ComImport]
    [Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        // IMFAttributes (30 methods in exact vtable order)
        [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int Compare(IntPtr pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IntPtr pDest);

        // IMFSample (14 methods)
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);
        [PreserveSig] int SetSampleTime(long hnsSampleTime);
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
        [PreserveSig] int RemoveAllBuffers();
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
        [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
    }

    [ComImport]
    [Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
        [PreserveSig] int SetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
        [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFMediaType pMediaType);
        [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, ref PropVariant varPosition);
        [PreserveSig] int ReadSample(
            uint dwStreamIndex,
            uint dwControlFlags,
            out uint pdwActualStreamIndex,
            out uint pdwStreamFlags,
            out long pllTimestamp,
            out IMFSample? ppSample);
        [PreserveSig] int Flush(uint dwStreamIndex);
        [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int GetPresentationAttribute(uint dwStreamIndex, ref Guid guidAttribute, IntPtr pvarAttribute);
    }
}
