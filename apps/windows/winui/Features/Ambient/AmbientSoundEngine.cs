using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Ambient;

/// <summary>
/// 10-track stereo ambient mixer that plays local real-recorded audio files (.flac / .wav / .ogg / .mp3)
/// with seamless equal-power looping when present, and falls back seamlessly per track to real-time
/// procedural synthesis when absent or unreadable.
/// Outputs via Windows built-in WinMM waveOut (completely independent of libmpv / MpvAudioEngine).
/// </summary>
public sealed class AmbientSoundEngine : IDisposable
{
    public const int TrackCount = 10;
    public const int RainIndex = 0;
    public const int ThunderIndex = 1;
    public const int OceanIndex = 2;
    public const int StreamIndex = 3;
    public const int FireplaceIndex = 4;
    public const int BreezeIndex = 5;
    public const int NightIndex = 6;
    public const int CafeIndex = 7;
    public const int PinkIndex = 8;
    public const int BrownIndex = 9;

    private const int SampleRate = 44100;
    private const int Channels = 2;
    private const int FramesPerBuffer = 4096; // ~93 ms per buffer
    private const int BufferCount = 3;
    private const int BufferBytes = FramesPerBuffer * Channels * sizeof(short);

    private readonly object _gate = new();
    private readonly float[] _targetTrackVol = new float[TrackCount];
    private readonly bool[] _trackEnabled = new bool[TrackCount];
    private readonly AmbientSlotFile?[] _slotFiles = new AmbientSlotFile?[TrackCount];
    private readonly bool[] _slotDecodeFailed = new bool[TrackCount];
    private readonly bool[] _slotReleaseRequested = new bool[TrackCount];
    private readonly AutoResetEvent _slotReleaseAck = new(false);
    private float _masterVolume = 0.72f;
    private volatile bool _playing;
    private volatile bool _disposed;

    private Thread? _renderThread;
    private AutoResetEvent? _bufferEvent;
    private CancellationTokenSource? _cts;

    public event Action<bool>? PlayingChanged;
    public event Action<string>? AudioError;
    public event Action? TrackSourcesChanged;

    public AmbientSoundEngine()
    {
        _targetTrackVol[RainIndex] = 0.65f;
        _targetTrackVol[ThunderIndex] = 0.55f;
        _targetTrackVol[OceanIndex] = 0.65f;
        _targetTrackVol[StreamIndex] = 0.60f;
        _targetTrackVol[FireplaceIndex] = 0.55f;
        _targetTrackVol[BreezeIndex] = 0.55f;
        _targetTrackVol[NightIndex] = 0.50f;
        _targetTrackVol[CafeIndex] = 0.52f;
        _targetTrackVol[PinkIndex] = 0.45f;
        _targetTrackVol[BrownIndex] = 0.55f;
        RescanAudioFiles(notify: false);
    }

    public bool IsPlaying => _playing;

    public float MasterVolume
    {
        get => Volatile.Read(ref _masterVolume);
        set => Volatile.Write(ref _masterVolume, Math.Clamp(value, 0f, 1f));
    }

    public bool IsTrackEnabled(int index)
    {
        if (index < 0 || index >= TrackCount) return false;
        lock (_gate) return _trackEnabled[index];
    }

    public float GetTrackVolume(int index)
    {
        if (index < 0 || index >= TrackCount) return 0f;
        lock (_gate) return _targetTrackVol[index];
    }

    /// <summary>
    /// Returns the active local audio file descriptor for a track slot, or null when using procedural synthesis.
    /// </summary>
    public AmbientSlotFile? GetTrackSampleFile(int index)
    {
        if (index < 0 || index >= TrackCount) return null;
        lock (_gate)
        {
            return _slotDecodeFailed[index] ? null : _slotFiles[index];
        }
    }

    /// <summary>
    /// Scans user custom override directory and built-in app ambient directory for audio files.
    /// Priority: User custom override -> Built-in default recording -> Procedural synthesis fallback.
    /// Returns the number of slots with valid audio files detected.
    /// </summary>
    public int RescanAudioFiles(bool notify = true)
    {
        if (_disposed) return 0;
        var scanned = AmbientFileResolver.ScanAllSlots();
        var changed = false;
        var foundCount = 0;

        lock (_gate)
        {
            for (var i = 0; i < TrackCount; i++)
            {
                var next = scanned[i];
                if (next is not null) foundCount++;
                var prev = _slotFiles[i];
                if (!Equals(prev, next))
                {
                    _slotFiles[i] = next;
                    _slotDecodeFailed[i] = false;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            AppLogger.Diag("AmbientSoundEngine", $"Rescanned ambient folders: {foundCount}/{TrackCount} real sample slot(s) ready");
            if (notify)
            {
                TrackSourcesChanged?.Invoke();
            }
        }

        return foundCount;
    }

    /// <summary>
    /// Validates an external audio file (.ogg/.flac/.mp3/.wav, magic bytes, size bounds) and installs it
    /// into %LocalAppData%\AuroraMusic\Ambient\custom\ for the specified track slot, taking effect immediately.
    /// </summary>
    public bool ReplaceSlotAudioFile(int slotIndex, string sourcePath, out string? errorCode)
    {
        errorCode = null;
        if (_disposed || slotIndex < 0 || slotIndex >= TrackCount)
        {
            errorCode = "invalid_slot";
            return false;
        }

        if (!AmbientFileResolver.ValidateExternalAudioFile(sourcePath, out var ext, out errorCode) || ext is null)
        {
            AppLogger.Warn("AmbientSoundEngine", $"Rejected replacement file for slot {slotIndex}: {errorCode}");
            return false;
        }

        var slotName = AmbientFileResolver.SlotBaseNames[slotIndex];
        var customDir = AmbientFileResolver.UserCustomAmbientDirectory;
        var targetPath = Path.Combine(customDir, slotName + ext);
        string? stagedPath = null;

        try
        {
            Directory.CreateDirectory(customDir);
            var isSameFile = string.Equals(
                Path.GetFullPath(sourcePath),
                Path.GetFullPath(targetPath),
                StringComparison.OrdinalIgnoreCase);

            if (!isSameFile)
            {
                stagedPath = targetPath + ".importing";
                File.Copy(sourcePath, stagedPath, overwrite: true);
            }

            AcquireSlotHandleRelease(slotIndex);
            try
            {
                AmbientFileResolver.DeleteUserSlotFiles(slotIndex, keepExactPath: isSameFile ? targetPath : null);
                if (stagedPath is not null)
                {
                    File.Move(stagedPath, targetPath, overwrite: true);
                    stagedPath = null;
                }
                lock (_gate)
                {
                    _slotDecodeFailed[slotIndex] = false;
                }
            }
            finally
            {
                ReleaseSlotHandleLock(slotIndex);
            }

            RescanAudioFiles(notify: true);
            TrackSourcesChanged?.Invoke();
            AppLogger.Diag("AmbientSoundEngine", $"Replaced ambient slot '{slotName}' with custom {ext.TrimStart('.').ToUpperInvariant()} sample");
            return true;
        }
        catch (Exception ex)
        {
            if (stagedPath is not null)
            {
                try
                {
                    if (File.Exists(stagedPath)) File.Delete(stagedPath);
                }
                catch (Exception cleanupEx)
                {
                    AppLogger.Warn("AmbientSoundEngine", $"Staged file cleanup warning: {cleanupEx.Message}");
                }
            }
            AppLogger.Warn("AmbientSoundEngine", $"ReplaceSlotAudioFile failed for slot '{slotName}': {ex.Message}");
            errorCode = "io_error";
            return false;
        }
    }

    /// <summary>
    /// Removes user custom override files for the specified slot and immediately reverts to
    /// the built-in default recording (or built-in procedural synthesis for noise slots).
    /// </summary>
    public bool RestoreSlotDefaultAudio(int slotIndex, out string? errorCode)
    {
        errorCode = null;
        if (_disposed || slotIndex < 0 || slotIndex >= TrackCount)
        {
            errorCode = "invalid_slot";
            return false;
        }

        var slotName = AmbientFileResolver.SlotBaseNames[slotIndex];
        try
        {
            AcquireSlotHandleRelease(slotIndex);
            try
            {
                AmbientFileResolver.DeleteUserSlotFiles(slotIndex);
                lock (_gate)
                {
                    _slotDecodeFailed[slotIndex] = false;
                }
            }
            finally
            {
                ReleaseSlotHandleLock(slotIndex);
            }

            RescanAudioFiles(notify: true);
            TrackSourcesChanged?.Invoke();
            AppLogger.Diag("AmbientSoundEngine", $"Restored ambient slot '{slotName}' to built-in default audio");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientSoundEngine", $"RestoreSlotDefaultAudio failed for slot '{slotName}': {ex.Message}");
            errorCode = "io_error";
            return false;
        }
    }

    private void AcquireSlotHandleRelease(int slotIndex)
    {
        AutoResetEvent? wakeEvent;
        bool isPlaying;
        lock (_gate)
        {
            _slotReleaseRequested[slotIndex] = true;
            isPlaying = _playing;
            wakeEvent = _bufferEvent;
        }

        if (isPlaying && wakeEvent is not null)
        {
            _slotReleaseAck.Reset();
            try
            {
                wakeEvent.Set();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Diag("AmbientSoundEngine", $"Wake event already disposed during slot release: {ex.Message}");
                return;
            }
            _slotReleaseAck.WaitOne(500);
        }
    }

    private void ReleaseSlotHandleLock(int slotIndex)
    {
        AutoResetEvent? wakeEvent;
        lock (_gate)
        {
            _slotReleaseRequested[slotIndex] = false;
            wakeEvent = _bufferEvent;
        }
        if (wakeEvent is not null)
        {
            try
            {
                wakeEvent.Set();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Diag("AmbientSoundEngine", $"Wake event already disposed during slot unlock: {ex.Message}");
            }
        }
    }

    public bool HasAnyEnabledTrack()
    {
        lock (_gate)
        {
            for (var i = 0; i < TrackCount; i++)
            {
                if (_trackEnabled[i]) return true;
            }
            return false;
        }
    }

    public void SetTrackEnabled(int index, bool enabled, bool autoStart = true)
    {
        if (index < 0 || index >= TrackCount || _disposed) return;
        bool shouldStart;
        bool shouldStop;
        lock (_gate)
        {
            _trackEnabled[index] = enabled;
            var any = false;
            for (var i = 0; i < TrackCount; i++)
            {
                if (_trackEnabled[i]) { any = true; break; }
            }
            shouldStart = autoStart && enabled && !_playing;
            shouldStop = !any && _playing;
        }
        if (shouldStart) Start();
        else if (shouldStop) Pause();
    }

    public void SetTrackVolume(int index, float volume)
    {
        if (index < 0 || index >= TrackCount) return;
        lock (_gate)
        {
            _targetTrackVol[index] = Math.Clamp(volume, 0f, 1f);
        }
    }

    public void ApplyPreset(float[] volumes, bool autoPlay = true)
    {
        if (volumes.Length < TrackCount || _disposed) return;
        lock (_gate)
        {
            for (var i = 0; i < TrackCount; i++)
            {
                var v = Math.Clamp(volumes[i], 0f, 1f);
                _trackEnabled[i] = v > 0.001f;
                if (v > 0.001f) _targetTrackVol[i] = v;
            }
        }
        if (autoPlay && HasAnyEnabledTrack()) Start();
    }

    public void Start()
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_playing) return;
            if (!HasAnyEnabledTrackUnlocked())
            {
                _trackEnabled[RainIndex] = true;
            }
            _playing = true;
            var cts = new CancellationTokenSource();
            var ev = new AutoResetEvent(false);
            _cts = cts;
            _bufferEvent = ev;
            _renderThread = new Thread(() => RenderLoop(cts, ev))
            {
                IsBackground = true,
                Name = "AuroraAmbientAudio",
                Priority = ThreadPriority.AboveNormal,
            };
            _renderThread.Start();
        }
        PlayingChanged?.Invoke(true);
    }

    public void Pause()
    {
        Thread? threadToJoin;
        CancellationTokenSource? ctsToCancel;
        AutoResetEvent? evToWake;
        lock (_gate)
        {
            if (!_playing) return;
            _playing = false;
            ctsToCancel = _cts;
            _cts = null;
            evToWake = _bufferEvent;
            _bufferEvent = null;
            threadToJoin = _renderThread;
            _renderThread = null;
        }
        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Diag("AmbientSoundEngine", $"CTS already disposed on pause: {ex.Message}");
            }
        }
        if (evToWake is not null)
        {
            try
            {
                evToWake.Set();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Diag("AmbientSoundEngine", $"Buffer event already disposed on pause: {ex.Message}");
            }
        }
        if (threadToJoin is not null && threadToJoin != Thread.CurrentThread)
        {
            if (!threadToJoin.Join(1200))
            {
                AppLogger.Warn("AmbientSoundEngine", "Render thread did not exit within 1200ms; handle disposal deferred to render thread finally");
            }
        }
        PlayingChanged?.Invoke(false);
    }

    private bool HasAnyEnabledTrackUnlocked()
    {
        for (var i = 0; i < TrackCount; i++)
        {
            if (_trackEnabled[i]) return true;
        }
        return false;
    }

    private void RenderLoop(CancellationTokenSource cts, AutoResetEvent bufferEvent)
    {
        var ct = cts.Token;
        var waveOut = IntPtr.Zero;
        var buffers = new short[BufferCount][];
        var bufferHandles = new GCHandle[BufferCount];
        var headerPtrs = new IntPtr[BufferCount];
        var prepared = new bool[BufferCount];
        var sampleTracks = new AmbientSampleTrack?[TrackCount];
        var openedDescriptors = new AmbientSlotFile?[TrackCount];
        var mfStarted = AmbientSampleTrack.TryStartupMediaFoundation();

        try
        {
            var format = new WaveFormatEx
            {
                wFormatTag = 1, // WAVE_FORMAT_PCM
                nChannels = Channels,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = 16,
                nBlockAlign = (ushort)(Channels * sizeof(short)),
                nAvgBytesPerSec = SampleRate * Channels * sizeof(short),
                cbSize = 0,
            };

            var openRes = waveOutOpen(
                out waveOut,
                WaveMapper,
                ref format,
                bufferEvent.SafeWaitHandle.DangerousGetHandle(),
                IntPtr.Zero,
                CallbackEvent);
            if (openRes != 0 || waveOut == IntPtr.Zero)
            {
                AppLogger.Warn("AmbientSoundEngine", $"waveOutOpen failed with code {openRes}");
                _playing = false;
                PlayingChanged?.Invoke(false);
                AudioError?.Invoke($"waveOut code {openRes}");
                return;
            }

            var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
            var synth = new ProceduralMixerState();

            for (var i = 0; i < BufferCount; i++)
            {
                buffers[i] = new short[FramesPerBuffer * Channels];
                bufferHandles[i] = GCHandle.Alloc(buffers[i], GCHandleType.Pinned);
                headerPtrs[i] = Marshal.AllocHGlobal((int)headerSize);

                SyncSampleTracks(synth, sampleTracks, openedDescriptors, mfStarted);
                FillBuffer(synth, buffers[i], sampleTracks);

                var hdr = new WaveHdr
                {
                    lpData = bufferHandles[i].AddrOfPinnedObject(),
                    dwBufferLength = (uint)BufferBytes,
                    dwFlags = 0,
                    dwLoops = 0,
                };
                Marshal.StructureToPtr(hdr, headerPtrs[i], false);
                if (waveOutPrepareHeader(waveOut, headerPtrs[i], headerSize) == 0)
                {
                    prepared[i] = true;
                    waveOutWrite(waveOut, headerPtrs[i], headerSize);
                }
            }

            while (!ct.IsCancellationRequested)
            {
                bufferEvent.WaitOne(120);
                if (ct.IsCancellationRequested) break;

                ProcessSlotReleaseRequests(synth, sampleTracks, openedDescriptors);

                for (var i = 0; i < BufferCount; i++)
                {
                    if (!prepared[i]) continue;
                    var flags = (uint)Marshal.ReadInt32(headerPtrs[i], WaveHdrFlagsOffset);
                    if ((flags & WhdrDone) != 0)
                    {
                        SyncSampleTracks(synth, sampleTracks, openedDescriptors, mfStarted);
                        FillBuffer(synth, buffers[i], sampleTracks);
                        var wr = waveOutWrite(waveOut, headerPtrs[i], headerSize);
                        if (wr != 0)
                        {
                            AppLogger.Warn("AmbientSoundEngine", $"waveOutWrite returned {wr}");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("AmbientSoundEngine", "Render loop error", ex);
            AudioError?.Invoke(ex.GetType().Name);
        }
        finally
        {
            for (var t = 0; t < TrackCount; t++)
            {
                sampleTracks[t]?.Dispose();
                sampleTracks[t] = null;
                openedDescriptors[t] = null;
            }
            if (mfStarted)
            {
                AmbientSampleTrack.ShutdownMediaFoundation();
            }
            if (waveOut != IntPtr.Zero)
            {
                waveOutReset(waveOut);
                var headerSize = (uint)Marshal.SizeOf<WaveHdr>();
                for (var i = 0; i < BufferCount; i++)
                {
                    if (prepared[i] && headerPtrs[i] != IntPtr.Zero)
                    {
                        waveOutUnprepareHeader(waveOut, headerPtrs[i], headerSize);
                    }
                }
                waveOutClose(waveOut);
            }
            for (var i = 0; i < BufferCount; i++)
            {
                if (headerPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(headerPtrs[i]);
                if (bufferHandles[i].IsAllocated) bufferHandles[i].Free();
            }
            var shouldNotifyStopped = false;
            var wasCancelled = ct.IsCancellationRequested;
            lock (_gate)
            {
                if (ReferenceEquals(_cts, cts)) _cts = null;
                if (ReferenceEquals(_bufferEvent, bufferEvent)) _bufferEvent = null;
                if (ReferenceEquals(_renderThread, Thread.CurrentThread)) _renderThread = null;
                if (_playing && !wasCancelled)
                {
                    _playing = false;
                    shouldNotifyStopped = true;
                }
            }
            bufferEvent.Dispose();
            cts.Dispose();
            if (shouldNotifyStopped)
            {
                PlayingChanged?.Invoke(false);
            }
        }
    }

    private void ProcessSlotReleaseRequests(
        ProceduralMixerState synth,
        AmbientSampleTrack?[] sampleTracks,
        AmbientSlotFile?[] openedDescriptors)
    {
        var anyRequested = false;
        for (var i = 0; i < TrackCount; i++)
        {
            bool requested;
            lock (_gate) requested = _slotReleaseRequested[i];
            if (!requested) continue;

            anyRequested = true;
            if (sampleTracks[i] is not null)
            {
                sampleTracks[i]!.Dispose();
                sampleTracks[i] = null;
                openedDescriptors[i] = null;
                synth.CurVol[i] = 0f;
            }
        }

        if (anyRequested)
        {
            try
            {
                _slotReleaseAck.Set();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Diag("AmbientSoundEngine", $"Slot release ack skipped during dispose: {ex.Message}");
            }
        }
    }

    private void SyncSampleTracks(
        ProceduralMixerState synth,
        AmbientSampleTrack?[] sampleTracks,
        AmbientSlotFile?[] openedDescriptors,
        bool mfStarted)
    {
        var notifySourcesChanged = false;

        for (var i = 0; i < TrackCount; i++)
        {
            AmbientSlotFile? desired;
            bool enabled;
            bool failed;
            bool releaseLocked;
            lock (_gate)
            {
                desired = _slotFiles[i];
                enabled = _trackEnabled[i];
                failed = _slotDecodeFailed[i];
                releaseLocked = _slotReleaseRequested[i];
            }

            if (releaseLocked)
            {
                if (sampleTracks[i] is not null)
                {
                    sampleTracks[i]!.Dispose();
                    sampleTracks[i] = null;
                    openedDescriptors[i] = null;
                    synth.CurVol[i] = 0f;
                }
                continue;
            }

            var current = sampleTracks[i];

            if (!enabled && synth.CurVol[i] <= 0.0005f)
            {
                if (current is not null)
                {
                    current.Dispose();
                    sampleTracks[i] = null;
                    openedDescriptors[i] = null;
                }
                continue;
            }

            if (current is not null && (current.IsFaulted || failed || !Equals(openedDescriptors[i], desired)))
            {
                var wasFaulted = current.IsFaulted;
                current.Dispose();
                sampleTracks[i] = null;
                openedDescriptors[i] = null;
                synth.CurVol[i] = 0f;
                if (wasFaulted)
                {
                    lock (_gate) _slotDecodeFailed[i] = true;
                    notifySourcesChanged = true;
                    failed = true;
                }
            }

            if (sampleTracks[i] is null && desired is not null && !failed && enabled && mfStarted)
            {
                var opened = AmbientSampleTrack.TryOpen(desired);
                if (opened is not null)
                {
                    sampleTracks[i] = opened;
                    openedDescriptors[i] = desired;
                    synth.CurVol[i] = 0f;
                }
                else
                {
                    lock (_gate) _slotDecodeFailed[i] = true;
                    notifySourcesChanged = true;
                }
            }
        }

        if (notifySourcesChanged)
        {
            TrackSourcesChanged?.Invoke();
        }
    }

    private void FillBuffer(ProceduralMixerState s, short[] dest, AmbientSampleTrack?[] sampleTracks)
    {
        lock (_gate)
        {
            for (var i = 0; i < TrackCount; i++)
            {
                s.TargetVol[i] = _trackEnabled[i] ? _targetTrackVol[i] : 0f;
            }
        }
        var targetMaster = Volatile.Read(ref _masterVolume);
        const float ramp = 0.0008f;

        for (var f = 0; f < FramesPerBuffer; f++)
        {
            s.CurMaster += (targetMaster - s.CurMaster) * ramp;
            for (var i = 0; i < TrackCount; i++)
            {
                s.CurVol[i] += (s.TargetVol[i] - s.CurVol[i]) * ramp;
            }

            float left = 0f;
            float right = 0f;

            // 0: Rain
            if (s.CurVol[RainIndex] > 0.0005f)
            {
                if (sampleTracks[RainIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[RainIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[RainIndex] * 0.42f;
                    var pL = s.RainPinkL.Process(s.NextWhite());
                    var pR = s.RainPinkR.Process(s.NextWhite());
                    s.RainLpL += (pL - s.RainLpL) * 0.28f;
                    s.RainLpR += (pR - s.RainLpR) * 0.28f;
                    var drop = 0f;
                    if (s.NextUnit() < 0.0009f)
                    {
                        s.RainDropEnv = 0.22f + s.NextUnit() * 0.25f;
                        s.RainDropPan = s.NextUnit();
                    }
                    if (s.RainDropEnv > 0.001f)
                    {
                        drop = s.NextWhite() * s.RainDropEnv;
                        s.RainDropEnv *= 0.965f;
                    }
                    left += (s.RainLpL + drop * (1f - s.RainDropPan)) * g;
                    right += (s.RainLpR + drop * s.RainDropPan) * g;
                }
            }

            // 1: Thunder (distant rolling storm + rain bed fallback)
            if (s.CurVol[ThunderIndex] > 0.0005f)
            {
                if (sampleTracks[ThunderIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[ThunderIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[ThunderIndex] * 0.64f;
                    if (s.ThunderEnv < 0.01f && s.NextUnit() < 0.0000045f)
                    {
                        s.ThunderEnv = 0.75f + s.NextUnit() * 0.45f;
                        s.ThunderPan = 0.25f + s.NextUnit() * 0.50f;
                    }
                    s.ThunderBrownL = (s.ThunderBrownL + s.NextWhite() * 0.028f) * 0.992f;
                    s.ThunderBrownR = (s.ThunderBrownR + s.NextWhite() * 0.028f) * 0.992f;
                    s.ThunderLpL += (s.ThunderBrownL - s.ThunderLpL) * 0.04f;
                    s.ThunderLpR += (s.ThunderBrownR - s.ThunderLpR) * 0.04f;
                    var rainBedL = s.ThunderRainL.Process(s.NextWhite()) * 0.22f;
                    var rainBedR = s.ThunderRainR.Process(s.NextWhite()) * 0.22f;
                    var rumble = s.ThunderEnv;
                    s.ThunderEnv *= 0.99992f;
                    left += (rainBedL + s.ThunderLpL * (0.25f + 2.4f * rumble * (1.2f - s.ThunderPan))) * g;
                    right += (rainBedR + s.ThunderLpR * (0.25f + 2.4f * rumble * (0.2f + s.ThunderPan))) * g;
                }
            }

            // 2: Ocean Waves
            if (s.CurVol[OceanIndex] > 0.0005f)
            {
                if (sampleTracks[OceanIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[OceanIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[OceanIndex] * 0.55f;
                    s.OceanPhaseA += 2.0 * Math.PI * 0.095 / SampleRate;
                    s.OceanPhaseB += 2.0 * Math.PI * 0.057 / SampleRate;
                    if (s.OceanPhaseA > Math.PI * 2.0) s.OceanPhaseA -= Math.PI * 2.0;
                    if (s.OceanPhaseB > Math.PI * 2.0) s.OceanPhaseB -= Math.PI * 2.0;

                    var swell = (float)(0.52 + 0.34 * Math.Sin(s.OceanPhaseA) + 0.14 * Math.Sin(s.OceanPhaseB));
                    var lpCoeff = 0.04f + 0.16f * swell;
                    var nL = s.OceanPinkL.Process(s.NextWhite());
                    var nR = s.OceanPinkR.Process(s.NextWhite());
                    s.OceanLpL += (nL - s.OceanLpL) * lpCoeff;
                    s.OceanLpR += (nR - s.OceanLpR) * lpCoeff;
                    var pan = (float)(0.5 + 0.18 * Math.Sin(s.OceanPhaseB));
                    left += s.OceanLpL * swell * (1.1f - pan * 0.3f) * g;
                    right += s.OceanLpR * swell * (0.8f + pan * 0.3f) * g;
                }
            }

            // 3: Mountain Stream (babbling brook fallback)
            if (s.CurVol[StreamIndex] > 0.0005f)
            {
                if (sampleTracks[StreamIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[StreamIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[StreamIndex] * 0.44f;
                    s.StreamPhase += 2.0 * Math.PI * 0.31 / SampleRate;
                    if (s.StreamPhase > Math.PI * 2.0) s.StreamPhase -= Math.PI * 2.0;
                    var mod = (float)(0.5 + 0.5 * Math.Sin(s.StreamPhase));
                    var pL = s.StreamPinkL.Process(s.NextWhite());
                    var pR = s.StreamPinkR.Process(s.NextWhite());
                    s.StreamLpL += (pL - s.StreamLpL) * (0.24f + 0.18f * mod);
                    s.StreamLpR += (pR - s.StreamLpR) * (0.24f + 0.18f * (1f - mod));
                    s.StreamDcL += (s.StreamLpL - s.StreamDcL) * 0.045f;
                    s.StreamDcR += (s.StreamLpR - s.StreamDcR) * 0.045f;
                    left += (s.StreamLpL - s.StreamDcL) * g;
                    right += (s.StreamLpR - s.StreamDcR) * g;
                }
            }

            // 4: Fireplace
            if (s.CurVol[FireplaceIndex] > 0.0005f)
            {
                if (sampleTracks[FireplaceIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[FireplaceIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[FireplaceIndex] * 0.58f;
                    s.FireBrownL = (s.FireBrownL + s.NextWhite() * 0.035f) * 0.988f;
                    s.FireBrownR = (s.FireBrownR + s.NextWhite() * 0.035f) * 0.988f;
                    var crackle = 0f;
                    if (s.NextUnit() < 0.00038f)
                    {
                        s.FireCrackleEnv = 0.45f + s.NextUnit() * 0.55f;
                        s.FireCracklePan = s.NextUnit();
                    }
                    if (s.FireCrackleEnv > 0.002f)
                    {
                        var hp = s.NextWhite();
                        crackle = (hp - s.FireCracklePrev) * 0.65f * s.FireCrackleEnv;
                        s.FireCracklePrev = hp;
                        s.FireCrackleEnv *= 0.91f;
                    }
                    left += (s.FireBrownL * 1.4f + crackle * (1f - s.FireCracklePan)) * g;
                    right += (s.FireBrownR * 1.4f + crackle * s.FireCracklePan) * g;
                }
            }

            // 5: Gentle Breeze (slot: wind)
            if (s.CurVol[BreezeIndex] > 0.0005f)
            {
                if (sampleTracks[BreezeIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[BreezeIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[BreezeIndex] * 0.48f;
                    s.BreezePhase += 2.0 * Math.PI * 0.075 / SampleRate;
                    if (s.BreezePhase > Math.PI * 2.0) s.BreezePhase -= Math.PI * 2.0;
                    var mod = (float)(0.5 + 0.5 * Math.Sin(s.BreezePhase));
                    var cutHigh = 0.06f + 0.10f * mod;
                    var cutLow = 0.012f;
                    var wL = s.NextWhite();
                    var wR = s.NextWhite();
                    s.BreezeLpL += (wL - s.BreezeLpL) * cutHigh;
                    s.BreezeLpR += (wR - s.BreezeLpR) * cutHigh;
                    s.BreezeDcL += (s.BreezeLpL - s.BreezeDcL) * cutLow;
                    s.BreezeDcR += (s.BreezeLpR - s.BreezeDcR) * cutLow;
                    var env = 0.45f + 0.55f * mod;
                    left += (s.BreezeLpL - s.BreezeDcL) * env * g;
                    right += (s.BreezeLpR - s.BreezeDcR) * env * g;
                }
            }

            // 6: Summer Night Crickets (slot: night)
            if (s.CurVol[NightIndex] > 0.0005f)
            {
                if (sampleTracks[NightIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[NightIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[NightIndex] * 0.36f;
                    s.NightCarrierA += 2.0 * Math.PI * 4180.0 / SampleRate;
                    s.NightCarrierB += 2.0 * Math.PI * 4520.0 / SampleRate;
                    s.NightPulse += 2.0 * Math.PI * 22.0 / SampleRate;
                    s.NightCycleA += 2.0 * Math.PI * 0.62 / SampleRate;
                    s.NightCycleB += 2.0 * Math.PI * 0.43 / SampleRate;
                    if (s.NightCarrierA > Math.PI * 2.0) s.NightCarrierA -= Math.PI * 2.0;
                    if (s.NightCarrierB > Math.PI * 2.0) s.NightCarrierB -= Math.PI * 2.0;
                    if (s.NightPulse > Math.PI * 2.0) s.NightPulse -= Math.PI * 2.0;
                    if (s.NightCycleA > Math.PI * 2.0) s.NightCycleA -= Math.PI * 2.0;
                    if (s.NightCycleB > Math.PI * 2.0) s.NightCycleB -= Math.PI * 2.0;

                    var pulse = (float)(0.5 + 0.5 * Math.Sin(s.NightPulse));
                    var gateA = MathF.Max(0f, (float)Math.Sin(s.NightCycleA) - 0.35f) * 1.4f;
                    var gateB = MathF.Max(0f, (float)Math.Sin(s.NightCycleB) - 0.42f) * 1.2f;
                    var chirpA = (float)Math.Sin(s.NightCarrierA) * pulse * gateA * 0.14f;
                    var chirpB = (float)Math.Sin(s.NightCarrierB) * pulse * gateB * 0.11f;
                    var airL = s.NightAirL.Process(s.NextWhite()) * 0.14f;
                    var airR = s.NightAirR.Process(s.NextWhite()) * 0.14f;
                    left += (airL + chirpA * 0.8f + chirpB * 0.3f) * g;
                    right += (airR + chirpA * 0.3f + chirpB * 0.8f) * g;
                }
            }

            // 7: Cafe Ambience (warm low-mid room murmur fallback)
            if (s.CurVol[CafeIndex] > 0.0005f)
            {
                if (sampleTracks[CafeIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[CafeIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[CafeIndex] * 0.42f;
                    s.CafePhaseA += 2.0 * Math.PI * 0.19 / SampleRate;
                    s.CafePhaseB += 2.0 * Math.PI * 0.27 / SampleRate;
                    if (s.CafePhaseA > Math.PI * 2.0) s.CafePhaseA -= Math.PI * 2.0;
                    if (s.CafePhaseB > Math.PI * 2.0) s.CafePhaseB -= Math.PI * 2.0;
                    var envL = (float)(0.65 + 0.25 * Math.Sin(s.CafePhaseA));
                    var envR = (float)(0.65 + 0.25 * Math.Sin(s.CafePhaseB));
                    var pL = s.CafePinkL.Process(s.NextWhite());
                    var pR = s.CafePinkR.Process(s.NextWhite());
                    s.CafeLpL += (pL - s.CafeLpL) * 0.14f;
                    s.CafeLpR += (pR - s.CafeLpR) * 0.14f;
                    s.CafeDcL += (s.CafeLpL - s.CafeDcL) * 0.022f;
                    s.CafeDcR += (s.CafeLpR - s.CafeDcR) * 0.022f;
                    left += (s.CafeLpL - s.CafeDcL) * envL * g;
                    right += (s.CafeLpR - s.CafeDcR) * envR * g;
                }
            }

            // 8: Pink Noise (built-in procedural synthesis, or local override if provided)
            if (s.CurVol[PinkIndex] > 0.0005f)
            {
                if (sampleTracks[PinkIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[PinkIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[PinkIndex] * 0.34f;
                    left += s.PurePinkL.Process(s.NextWhite()) * g;
                    right += s.PurePinkR.Process(s.NextWhite()) * g;
                }
            }

            // 9: Deep Brown Noise (built-in procedural synthesis, or local override if provided)
            if (s.CurVol[BrownIndex] > 0.0005f)
            {
                if (sampleTracks[BrownIndex] is { } sample && sample.ReadFrame(out var sl, out var sr))
                {
                    var g = s.CurVol[BrownIndex] * 0.85f;
                    left += sl * g;
                    right += sr * g;
                }
                else
                {
                    var g = s.CurVol[BrownIndex] * 0.62f;
                    s.PureBrownL = (s.PureBrownL + s.NextWhite() * 0.032f) * 0.990f;
                    s.PureBrownR = (s.PureBrownR + s.NextWhite() * 0.032f) * 0.990f;
                    left += s.PureBrownL * g;
                    right += s.PureBrownR * g;
                }
            }

            // Master gain + gentle tanh soft-clipping limiter
            left = (float)Math.Tanh(left * s.CurMaster * 1.15f);
            right = (float)Math.Tanh(right * s.CurMaster * 1.15f);

            var idx = f * 2;
            dest[idx] = (short)Math.Clamp((int)(left * 32700f), short.MinValue, short.MaxValue);
            dest[idx + 1] = (short)Math.Clamp((int)(right * 32700f), short.MinValue, short.MaxValue);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Pause();
        _slotReleaseAck.Dispose();
    }

    private sealed class PinkFilter
    {
        private float _b0, _b1, _b2, _b3, _b4, _b5, _b6;

        public float Process(float white)
        {
            _b0 = 0.99886f * _b0 + white * 0.0555179f;
            _b1 = 0.99332f * _b1 + white * 0.0750759f;
            _b2 = 0.96900f * _b2 + white * 0.1538520f;
            _b3 = 0.86650f * _b3 + white * 0.3104856f;
            _b4 = 0.55000f * _b4 + white * 0.5329522f;
            _b5 = -0.7616f * _b5 - white * 0.0168980f;
            var pink = (_b0 + _b1 + _b2 + _b3 + _b4 + _b5 + _b6 + white * 0.5362f) * 0.11f;
            _b6 = white * 0.115926f;
            return pink;
        }
    }

    private sealed class ProceduralMixerState
    {
        private uint _rng = 0xA341316Cu;
        public readonly float[] CurVol = new float[TrackCount];
        public readonly float[] TargetVol = new float[TrackCount];
        public float CurMaster;

        public readonly PinkFilter RainPinkL = new();
        public readonly PinkFilter RainPinkR = new();
        public float RainLpL, RainLpR, RainDropEnv, RainDropPan;

        public readonly PinkFilter ThunderRainL = new();
        public readonly PinkFilter ThunderRainR = new();
        public float ThunderBrownL, ThunderBrownR, ThunderLpL, ThunderLpR, ThunderEnv, ThunderPan;

        public readonly PinkFilter OceanPinkL = new();
        public readonly PinkFilter OceanPinkR = new();
        public double OceanPhaseA, OceanPhaseB;
        public float OceanLpL, OceanLpR;

        public readonly PinkFilter StreamPinkL = new();
        public readonly PinkFilter StreamPinkR = new();
        public double StreamPhase;
        public float StreamLpL, StreamLpR, StreamDcL, StreamDcR;

        public float FireBrownL, FireBrownR, FireCrackleEnv, FireCracklePan, FireCracklePrev;

        public double BreezePhase;
        public float BreezeLpL, BreezeLpR, BreezeDcL, BreezeDcR;

        public readonly PinkFilter NightAirL = new();
        public readonly PinkFilter NightAirR = new();
        public double NightCarrierA, NightCarrierB, NightPulse, NightCycleA, NightCycleB;

        public readonly PinkFilter CafePinkL = new();
        public readonly PinkFilter CafePinkR = new();
        public double CafePhaseA, CafePhaseB;
        public float CafeLpL, CafeLpR, CafeDcL, CafeDcR;

        public readonly PinkFilter PurePinkL = new();
        public readonly PinkFilter PurePinkR = new();

        public float PureBrownL, PureBrownR;

        public float NextUnit()
        {
            var x = _rng;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _rng = x;
            return (x & 0x00FFFFFFu) / 16777216.0f;
        }

        public float NextWhite() => NextUnit() * 2.0f - 1.0f;
    }

    // WinMM waveOut interop (built-in Windows OS DLL, zero external dependencies)
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private static readonly int WaveHdrFlagsOffset = (int)Marshal.OffsetOf<WaveHdr>(nameof(WaveHdr.dwFlags));

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(
        out IntPtr hWaveOut,
        uint uDeviceID,
        ref WaveFormatEx lpFormat,
        IntPtr dwCallback,
        IntPtr dwInstance,
        uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(IntPtr hWaveOut);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(IntPtr hWaveOut);
}
