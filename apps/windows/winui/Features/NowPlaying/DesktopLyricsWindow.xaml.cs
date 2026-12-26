using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Shell;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.NowPlaying;

public enum DesktopLyricActiveSlot
{
    Top = 0,
    Bottom = 1,
}

public readonly record struct DesktopLyricLineSlots(
    string TopText,
    string BottomText,
    DesktopLyricActiveSlot ActiveSlot);

/// <summary>
/// True per-pixel transparent desktop lyrics overlay powered by Win32 WS_EX_LAYERED +
/// UpdateLayeredWindow (Premultiplied BGRA32) and Win2D GPU offscreen rendering:
/// - Zero black box and zero DWM 1px white border at 0% background opacity
/// - Compact taller card proportions with all 6 pure-vector icons neatly inside top-center
/// - Instant hover show/hide (deep translucent dark frame + 6 icons on hover; immediate restore on leave)
/// - Unified Bold font size on both lines with compact centered staggered layout
/// - Shared LyricsSessionStore cues, real-time positionMs sweep, and player cover-color palette
/// </summary>
public sealed class DesktopLyricsWindow
{
    private const string WindowClassName = "AuroraDesktopLyricsLayeredWnd";
    private const int ButtonCount = 6;
    private const float InnerToolbarHeight = 34f;

    private static bool _classRegistered;
    private static WndProcDelegate? _staticWndProc;
    private static readonly Dictionary<IntPtr, DesktopLyricsWindow> _instances = new();

    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherTimer _frameTimer;
    private IntPtr _hwnd;
    private bool _closed;
    private bool _visible;

    private BackendClient? _backend;
    private LyricsSessionStore? _lyricsStore;
    private BackendState? _state;
    private PlaybackSettingsDto? _settings;
    private IReadOnlyList<CueDto> _cues = Array.Empty<CueDto>();

    private int _activeIndex = -1;
    private long _positionAnchorMs;
    private long _positionAnchorTicks;
    private string? _optimisticTitle;

    // Live opacity override during settings slider drag
    private float? _liveBgOpacity;
    private float? _liveTextOpacity;

    // Hover & drag state (instant show/hide)
    private bool _mouseInside;
    private bool _trackingMouseLeave;
    private int _hoveredButton = -1;
    private int _pressedButton = -1;
    private bool _dragging;
    private POINT _dragStartScreen;
    private POINT _windowStart;

    // Window geometry (physical pixels & DIPs)
    private int _winX;
    private int _winY;
    private int _dipWidth = 700;
    private int _dipHeight = 152;
    private float _dpi = 96f;
    private readonly Rect[] _buttonRects = new Rect[ButtonCount];

    // Win2D & GDI DIB resources
    private CanvasDevice? _device;
    private CanvasRenderTarget? _renderTarget;
    private IntPtr _memDc;
    private IntPtr _dibBitmap;
    private IntPtr _oldBitmap;
    private IntPtr _dibBits;
    private int _dibPixelW;
    private int _dibPixelH;
    private Windows.Storage.Streams.Buffer? _pixelIBuffer;
    private byte[]? _pixelScratch;

    private CanvasTextFormat? _cachedFmt1;
    private CanvasTextFormat? _cachedFmt2;
    private CanvasTextLayout? _cachedLayout1;
    private CanvasTextLayout? _cachedLayout2;
    private string _cachedLayout1Key = "";
    private string _cachedLayout2Key = "";

    private bool _dirty = true;
    private string _lastFrameSig = "";
    private bool _positionInitialized;

    public event Action<int, int>? PositionChanged;
    public event Action<bool>? Closed;
    public event Action? PreviousRequested;
    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action<bool>? LockToggleRequested;
    public event Action? SettingsRequested;

    public DesktopLyricsWindow()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        EnsureWindowClassRegistered();
        CreateLayeredWindow();

        _frameTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _frameTimer.Tick += OnFrameTick;

        PositionAtBottom();
        RenderFrame();
    }

    public void RefreshLocalization()
    {
        RequestRedraw();
    }

    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    public void Configure(BackendClient backend, PlaybackSettingsDto settings, LyricsSessionStore lyricsStore)
    {
        if (_closed) return;
        _backend = backend;
        _settings = settings;
        if (!ReferenceEquals(_lyricsStore, lyricsStore))
        {
            if (_lyricsStore is not null)
            {
                _lyricsStore.CuesChanged -= OnStoreCuesChanged;
                _lyricsStore.LineChanged -= OnStoreLineChanged;
                _lyricsStore.ColorsChanged -= OnStoreColorsChanged;
            }
            _lyricsStore = lyricsStore;
            _lyricsStore.CuesChanged += OnStoreCuesChanged;
            _lyricsStore.LineChanged += OnStoreLineChanged;
            _lyricsStore.ColorsChanged += OnStoreColorsChanged;
        }
        ApplyWindowMetricsAndLock();
        ApplyPosition(settings);
        SyncFromLyricsStore();
        RequestRedraw();
    }

    public void Activate()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        _visible = true;
        RenderFrame();
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        UpdateTimerState();
    }

    public void Close(bool userInitiated = false)
    {
        if (_closed) return;
        _closed = true;
        _visible = false;
        _frameTimer.Stop();

        if (_lyricsStore is not null)
        {
            _lyricsStore.CuesChanged -= OnStoreCuesChanged;
            _lyricsStore.LineChanged -= OnStoreLineChanged;
            _lyricsStore.ColorsChanged -= OnStoreColorsChanged;
            _lyricsStore = null;
        }

        if (_hwnd != IntPtr.Zero)
        {
            _instances.Remove(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        DisposeGraphics();
        Closed?.Invoke(userInitiated);
    }

    public void ApplyLiveOpacity(float? backgroundOpacity, float? textOpacity)
    {
        if (_closed) return;
        if (backgroundOpacity.HasValue) _liveBgOpacity = Math.Clamp(backgroundOpacity.Value, 0f, 1f);
        if (textOpacity.HasValue) _liveTextOpacity = Math.Clamp(textOpacity.Value, 0f, 1f);
        RequestRedraw();
    }

    public void ApplyOptimisticTrack(string title, string artist)
    {
        if (_closed) return;
        _optimisticTitle = string.IsNullOrWhiteSpace(title) ? null : title;
        _cues = Array.Empty<CueDto>();
        _activeIndex = -1;
        _positionAnchorMs = 0;
        _positionAnchorTicks = Stopwatch.GetTimestamp();
        RequestRedraw();
        UpdateTimerState();
    }

    public void UpdateState(BackendState state, PlaybackSettingsDto? settings)
    {
        if (_closed) return;
        _state = state;
        _optimisticTitle = null;
        if (settings is not null && !ReferenceEquals(settings, _settings))
        {
            _settings = settings;
            _liveBgOpacity = null;
            _liveTextOpacity = null;
            ApplyWindowMetricsAndLock();
        }

        _positionAnchorMs = state.Position;
        _positionAnchorTicks = Stopwatch.GetTimestamp();

        if (_lyricsStore is not null)
        {
            _cues = _lyricsStore.ActiveCues;
        }

        RequestRedraw();
        UpdateTimerState();
    }

    private void OnStoreCuesChanged() => _dispatcher.TryEnqueue(SyncFromLyricsStore);

    private void OnStoreLineChanged() => _dispatcher.TryEnqueue(() =>
    {
        RequestRedraw();
        UpdateTimerState();
    });

    private void OnStoreColorsChanged() => _dispatcher.TryEnqueue(RequestRedraw);

    private void SyncFromLyricsStore()
    {
        if (_closed || _lyricsStore is null) return;
        _cues = _lyricsStore.ActiveCues;
        _activeIndex = -1;
        RequestRedraw();
        UpdateTimerState();
    }

    private LyricColorState ResolveSharedColors() =>
        _lyricsStore?.ColorState ?? LyricColorState.Default;

    private double GetInterpolatedPositionMs()
    {
        if (_state is null) return 0;
        if (!_state.Playing || _positionAnchorTicks == 0) return _state.Position;
        var elapsedMs = (Stopwatch.GetTimestamp() - _positionAnchorTicks) * 1000.0 / Stopwatch.Frequency;
        var estimated = _positionAnchorMs + Math.Clamp(elapsedMs, 0.0, 2000.0);
        return _state.Length > 0 ? Math.Min(_state.Length, estimated) : estimated;
    }

    private void RequestRedraw()
    {
        _dirty = true;
        if (_visible && !_closed)
        {
            RenderFrame();
        }
    }

    private bool HasTimedCues()
    {
        for (var i = 0; i < _cues.Count; i++)
        {
            if (_cues[i].At >= 0) return true;
        }
        return false;
    }

    private void UpdateTimerState()
    {
        if (_closed || !_visible)
        {
            _frameTimer.Stop();
            return;
        }
        var needSweep = _state?.Playing == true && HasTimedCues();
        if (needSweep)
        {
            if (!_frameTimer.IsEnabled) _frameTimer.Start();
        }
        else
        {
            _frameTimer.Stop();
            if (_dirty) RenderFrame();
        }
    }

    private void OnFrameTick(object? sender, object e)
    {
        if (_closed || !_visible)
        {
            _frameTimer.Stop();
            return;
        }
        var playing = _state?.Playing == true && HasTimedCues();
        if (playing || _dirty)
        {
            RenderFrame();
        }
        if (!playing)
        {
            _frameTimer.Stop();
        }
    }

    private void ApplyWindowMetricsAndLock()
    {
        if (_hwnd == IntPtr.Zero) return;
        _dpi = Math.Max(96f, GetDpiForWindow(_hwnd));
        var scale = _dpi / 96f;

        var fontSize = _settings?.OverlayFontSize > 0 ? _settings.OverlayFontSize : 36;
        var style = string.IsNullOrWhiteSpace(_settings?.OverlayLyricsStyle) ? "TWO_LINES_STAGGERED" : _settings.OverlayLyricsStyle;
        var singleLine = style == "ONE_LINE";

        var work = GetCurrentMonitorWorkArea(_hwnd);
        var maxDipW = (int)Math.Floor((work.Right - work.Left) / scale) - 80;
        // Compact, taller QQ-Music-like rectangle instead of a long skinny strip
        var targetDipW = Math.Clamp(700, 460, Math.Max(460, maxDipW));
        var targetDipH = singleLine
            ? (int)Math.Ceiling(InnerToolbarHeight + fontSize * 1.70 + 38)
            : (int)Math.Ceiling(InnerToolbarHeight + fontSize * 3.05 + 48);

        if (_dipWidth != targetDipW || _dipHeight != targetDipH)
        {
            _dipWidth = targetDipW;
            _dipHeight = targetDipH;
        }

        var locked = _settings?.OverlayLocked == true;
        var ex = GetWindowLong(_hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        var nextEx = locked ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
        if (nextEx != ex)
        {
            SetWindowLong(_hwnd, GWL_EXSTYLE, nextEx);
        }
        if (locked)
        {
            _mouseInside = false;
            _hoveredButton = -1;
            _pressedButton = -1;
        }
    }

    private void PositionAtBottom()
    {
        _dpi = _hwnd != IntPtr.Zero ? Math.Max(96f, GetDpiForWindow(_hwnd)) : 96f;
        var scale = _dpi / 96f;
        var work = GetCurrentMonitorWorkArea(_hwnd);
        var pxW = (int)Math.Round(_dipWidth * scale);
        var pxH = (int)Math.Round(_dipHeight * scale);
        _winX = work.Left + Math.Max(0, (work.Right - work.Left - pxW) / 2);
        _winY = work.Bottom - pxH - (int)Math.Round(68 * scale);
    }

    private void ApplyPosition(PlaybackSettingsDto settings)
    {
        if (settings.OverlayX == int.MinValue || settings.OverlayY == int.MinValue)
        {
            if (!_positionInitialized)
            {
                PositionAtBottom();
                _positionInitialized = true;
            }
            return;
        }
        var scale = _dpi / 96f;
        var work = GetWorkAreaForPoint(settings.OverlayX, settings.OverlayY);
        var pxW = (int)Math.Round(_dipWidth * scale);
        var pxH = (int)Math.Round(_dipHeight * scale);
        _winX = Math.Clamp(settings.OverlayX, work.Left, Math.Max(work.Left, work.Right - pxW));
        _winY = Math.Clamp(settings.OverlayY, work.Top, Math.Max(work.Top, work.Bottom - pxH));
        _positionInitialized = true;
    }

    private void EnsureGraphicsResources(int pixelW, int pixelH)
    {
        if (_device is null)
        {
            _device = CanvasDevice.GetSharedDevice();
        }

        if (_renderTarget is null || _dibPixelW != pixelW || _dibPixelH != pixelH ||
            MathF.Abs(_renderTarget.Dpi - _dpi) > 0.5f)
        {
            _renderTarget?.Dispose();
            _renderTarget = new CanvasRenderTarget(_device, _dipWidth, _dipHeight, _dpi);

            DisposeDib();
            _memDc = CreateCompatibleDC(IntPtr.Zero);
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = pixelW,
                    biHeight = -pixelH,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };
            _dibBitmap = CreateDIBSection(_memDc, ref bmi, DIB_RGB_COLORS, out _dibBits, IntPtr.Zero, 0);
            _oldBitmap = SelectObject(_memDc, _dibBitmap);
            _dibPixelW = pixelW;
            _dibPixelH = pixelH;
            var byteLen = Math.Max(4, pixelW * pixelH * 4);
            _pixelIBuffer = new Windows.Storage.Streams.Buffer((uint)byteLen);
            _pixelScratch = new byte[byteLen];
        }
    }

    private void RenderFrame()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        _dirty = false;

        _dpi = Math.Max(96f, GetDpiForWindow(_hwnd));
        var scale = _dpi / 96f;
        var pixelW = Math.Max(1, (int)Math.Round(_dipWidth * scale));
        var pixelH = Math.Max(1, (int)Math.Round(_dipHeight * scale));

        try
        {
            EnsureGraphicsResources(pixelW, pixelH);
        }
        catch (Exception ex)
        {
            AppLogger.Error("DesktopLyrics", "Failed to create Win2D/DIB resources", ex);
            return;
        }

        if (_renderTarget is null || _dibBits == IntPtr.Zero) return;

        var fontSize = _settings?.OverlayFontSize > 0 ? _settings.OverlayFontSize : 36;
        var textOpacity = _liveTextOpacity ?? Math.Clamp(_settings?.OverlayTextOpacity ?? 1.0f, 0f, 1f);
        var bgOpacity = _liveBgOpacity ?? Math.Clamp(_settings?.OverlayBackgroundOpacity ?? 0f, 0f, 1f);
        var style = string.IsNullOrWhiteSpace(_settings?.OverlayLyricsStyle) ? "TWO_LINES_STAGGERED" : _settings.OverlayLyricsStyle;
        var locked = _settings?.OverlayLocked == true;
        var showHoverChrome = _mouseInside && !locked;

        var colors = ResolveSharedColors();

        var pos = GetInterpolatedPositionMs();
        var index = -1;
        for (var i = 0; i < _cues.Count; i++)
        {
            if (_cues[i].At < 0) continue;
            if (_cues[i].At <= pos) index = i;
            else break;
        }
        _activeIndex = index;

        var singleLine = style == "ONE_LINE";
        var fallbackTitle = !string.IsNullOrWhiteSpace(_optimisticTitle)
            ? _optimisticTitle!
            : (string.IsNullOrWhiteSpace(_state?.Track?.Title) ? "Aurora Music" : _state!.Track!.Title);

        var slots = ResolveLineSlots(_cues, index, singleLine, fallbackTitle);
        var hasActiveLyric = index >= 0 && index < _cues.Count;
        var sweepProgress = hasActiveLyric
            ? LyricSweepHelper.ComputeLineProgress(_cues, index, pos, _state?.Length ?? 0)
            : 1.0;

        var sweepBucket = (int)Math.Round(sweepProgress * 500.0);
        var frameSig = $"{slots.TopText}\u0000{slots.BottomText}\u0000{(int)slots.ActiveSlot}|{hasActiveLyric}|{sweepBucket}|{style}|{fontSize}|{showHoverChrome}|{_hoveredButton}|{locked}|{pixelW}x{pixelH}|{colors}|{(int)(textOpacity * 100)}|{(int)(bgOpacity * 100)}";
        if (!_dirty && frameSig == _lastFrameSig) return;
        _lastFrameSig = frameSig;
        _dirty = false;

        using (var ds = _renderTarget.CreateDrawingSession())
        {
            ds.Clear(Color.FromArgb(0, 0, 0, 0));

            // Single unified rounded card enclosing both the inner top toolbar and the lyrics
            var cardRect = new Rect(4, 4, _dipWidth - 8, _dipHeight - 8);

            // Instant hover show/hide background logic:
            // - Hovering (unlocked): rich dark translucent plate (~0.64, or user bgOpacity if higher) + crisp subtle border
            // - Not hovering & bgOpacity > 0: user's exact background opacity
            // - Not hovering & bgOpacity == 0: completely invisible (alpha=1 hit-test film if unlocked, pure 0 if locked)
            if (showHoverChrome)
            {
                var hoverBg = MathF.Max(0.64f, bgOpacity);
                var bgAlpha = (byte)Math.Clamp((int)Math.Round(hoverBg * 255f), 1, 248);
                ds.FillRoundedRectangle(cardRect, 14, 14, Color.FromArgb(bgAlpha, 18, 22, 28));
                ds.DrawRoundedRectangle(cardRect, 14, 14, Color.FromArgb(44, 255, 255, 255), 1f);
            }
            else if (bgOpacity > 0.004f)
            {
                var bgAlpha = (byte)Math.Clamp((int)Math.Round(bgOpacity * 240f), 1, 245);
                ds.FillRoundedRectangle(cardRect, 14, 14, Color.FromArgb(bgAlpha, 16, 20, 28));
                var borderAlpha = (byte)Math.Clamp((int)Math.Round(bgOpacity * 36f), 0, 44);
                if (borderAlpha > 0)
                {
                    ds.DrawRoundedRectangle(cardRect, 14, 14, Color.FromArgb(borderAlpha, 255, 255, 255), 1f);
                }
            }
            else if (!locked)
            {
                // Imperceptible alpha=1 hit-test surface so moving the mouse onto the lyrics immediately activates hover
                ds.FillRoundedRectangle(cardRect, 14, 14, Color.FromArgb(1, 0, 0, 0));
            }

            // Lyrics area sits comfortably below the inner top toolbar region (zero overlap!)
            var lyricsRect = new Rect(
                cardRect.X + 20,
                cardRect.Y + InnerToolbarHeight + 4,
                cardRect.Width - 40,
                Math.Max(20, cardRect.Height - InnerToolbarHeight - 16));

            DrawLyricLines(ds, lyricsRect, slots, hasActiveLyric, style, fontSize, textOpacity, colors, sweepProgress);

            // Draw the 6 pure-vector icons neatly inside the top-center of the card (instant show on hover)
            DrawInnerToolbar(ds, cardRect, showHoverChrome);
        }

        var expectedBytes = pixelW * pixelH * 4;
        if (_pixelIBuffer is not null && _pixelScratch is not null && _pixelScratch.Length >= expectedBytes)
        {
            _pixelIBuffer.Length = (uint)expectedBytes;
            _renderTarget.GetPixelBytes(_pixelIBuffer);
            System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.CopyTo(
                _pixelIBuffer, 0, _pixelScratch, 0, expectedBytes);
            Marshal.Copy(_pixelScratch, 0, _dibBits, expectedBytes);
        }
        else
        {
            var pixels = _renderTarget.GetPixelBytes();
            if (pixels.Length >= expectedBytes)
            {
                Marshal.Copy(pixels, 0, _dibBits, expectedBytes);
            }
        }

        var screenDc = GetDC(IntPtr.Zero);
        try
        {
            var ptSrc = new POINT { X = 0, Y = 0 };
            var ptDst = new POINT { X = _winX, Y = _winY };
            var sz = new SIZE { CX = pixelW, CY = pixelH };
            var blend = new BLENDFUNCTION
            {
                BlendOp = AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = AC_SRC_ALPHA,
            };
            UpdateLayeredWindow(_hwnd, screenDc, ref ptDst, ref sz, _memDc, ref ptSrc, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Resolves top/bottom desktop lyric slot text and which slot is active (highlighted/sweeping).
    /// In two-line modes (TWO_LINES and TWO_LINES_STAGGERED), even activeIndex stays on Top while
    /// Bottom previews activeIndex+1; odd activeIndex stays in place on Bottom while Top replaces
    /// the finished line with activeIndex+1 preview (or empty on the last line).
    /// </summary>
    public static DesktopLyricLineSlots ResolveLineSlots(
        IReadOnlyList<CueDto>? cues,
        int activeIndex,
        bool singleLine,
        string fallbackTitle)
    {
        var safeTitle = string.IsNullOrWhiteSpace(fallbackTitle) ? "Aurora Music" : fallbackTitle;
        if (cues is null || cues.Count == 0 || activeIndex < 0 || activeIndex >= cues.Count)
        {
            var introPreview = !singleLine && cues is not null && cues.Count > 0
                ? (cues[0].Text ?? "")
                : "";
            return new DesktopLyricLineSlots(safeTitle, introPreview, DesktopLyricActiveSlot.Top);
        }

        var currentText = cues[activeIndex].Text ?? "";
        if (singleLine)
        {
            return new DesktopLyricLineSlots(currentText, "", DesktopLyricActiveSlot.Top);
        }

        var nextText = activeIndex + 1 < cues.Count ? (cues[activeIndex + 1].Text ?? "") : "";
        if ((activeIndex & 1) == 0)
        {
            return new DesktopLyricLineSlots(currentText, nextText, DesktopLyricActiveSlot.Top);
        }

        return new DesktopLyricLineSlots(nextText, currentText, DesktopLyricActiveSlot.Bottom);
    }

    private void DrawLyricLines(
        CanvasDrawingSession ds,
        Rect lyricsRect,
        DesktopLyricLineSlots slots,
        bool hasActiveLyric,
        string style,
        int fontSize,
        float textOpacity,
        LyricColorState colors,
        double sweepProgress)
    {
        if (textOpacity <= 0.01f) return;

        var singleLine = style == "ONE_LINE";
        var staggered = style == "TWO_LINES_STAGGERED";

        // Both lines use the EXACT same font size and Bold weight
        var unifiedSize = Math.Clamp(fontSize, 18, 48);
        var lineGap = Math.Clamp(unifiedSize * 0.24f, 6f, 12f);

        var fullW = Math.Max(200f, (float)lyricsRect.Width);
        // Compact centered staggered zone so top-left & bottom-right stay comfortably near the center
        var stageW = staggered
            ? Math.Clamp(fullW * 0.86f, Math.Min(420f, fullW), Math.Min(560f, fullW))
            : fullW;
        var stageLeft = (float)lyricsRect.X + ((float)lyricsRect.Width - stageW) * 0.5f;

        var text1 = slots.TopText ?? "";
        var text2 = singleLine ? "" : (slots.BottomText ?? "");

        // Cache top and bottom CanvasTextLayouts independently so only the replaced preview line rebuilds.
        var key1 = !string.IsNullOrWhiteSpace(text1)
            ? $"{text1}\u0000{unifiedSize}|{stageW:F1}|{staggered}"
            : "";
        if (key1 != _cachedLayout1Key || (key1.Length > 0 && _cachedLayout1 is null))
        {
            DisposeTextLayout1();
            _cachedLayout1Key = key1;
            if (key1.Length > 0)
            {
                _cachedFmt1 = new CanvasTextFormat
                {
                    FontFamily = "Microsoft YaHei UI",
                    FontSize = unifiedSize,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = staggered ? CanvasHorizontalAlignment.Left : CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Top,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                    TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
                    TrimmingSign = CanvasTrimmingSign.Ellipsis,
                };
                _cachedLayout1 = new CanvasTextLayout(ds, text1, _cachedFmt1, stageW, unifiedSize * 1.5f);
            }
        }

        var key2 = !string.IsNullOrWhiteSpace(text2)
            ? $"{text2}\u0000{unifiedSize}|{stageW:F1}|{staggered}"
            : "";
        if (key2 != _cachedLayout2Key || (key2.Length > 0 && _cachedLayout2 is null))
        {
            DisposeTextLayout2();
            _cachedLayout2Key = key2;
            if (key2.Length > 0)
            {
                _cachedFmt2 = new CanvasTextFormat
                {
                    FontFamily = "Microsoft YaHei UI",
                    FontSize = unifiedSize,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = staggered ? CanvasHorizontalAlignment.Right : CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Top,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                    TrimmingGranularity = CanvasTextTrimmingGranularity.Character,
                    TrimmingSign = CanvasTrimmingSign.Ellipsis,
                };
                _cachedLayout2 = new CanvasTextLayout(ds, text2, _cachedFmt2, stageW, unifiedSize * 1.5f);
            }
        }

        var layout1 = _cachedLayout1;
        var layout2 = _cachedLayout2;
        if (layout1 is null && layout2 is null) return;

        // Desktop lyrics always use high-luminance analogous cover hue (never dark text + white border).
        static Color ScaleAlpha(Color c, float factor) =>
            Color.FromArgb((byte)Math.Clamp((int)Math.Round(c.A * factor), 0, 255), c.R, c.G, c.B);

        var baseLit = colors.EffectiveDesktopLit;
        var baseGlow = colors.EffectiveDesktopGlow;
        var baseUnsung = colors.EffectiveDesktopUnsung;

        var litCol = ScaleAlpha(baseLit, textOpacity);
        var glowCol = ScaleAlpha(baseGlow, textOpacity);
        var unsungBaseAlpha = Math.Max(baseUnsung.A, (byte)195);
        var unsungCol = Color.FromArgb(
            (byte)Math.Clamp((int)Math.Round(unsungBaseAlpha * textOpacity), 0, 255),
            baseUnsung.R,
            baseUnsung.G,
            baseUnsung.B);

        // Single-line mode or title-only idle state (no lyrics) centers the single line vertically.
        // Two-line modes with active lyrics (or intro preview) use fixed two-slot vertical coordinates
        // so the singing line never shifts vertically when the opposite preview slot is replaced or cleared.
        var useTwoSlotGeometry = !singleLine && (hasActiveLyric || layout2 is not null);
        float y1;
        float y2;
        if (useTwoSlotGeometry)
        {
            var slotH = unifiedSize * 1.32f;
            var totalH = slotH * 2f + lineGap;
            y1 = (float)lyricsRect.Y + ((float)lyricsRect.Height - totalH) * 0.5f;
            y2 = y1 + slotH + lineGap;
        }
        else
        {
            var h1 = layout1 is not null ? (float)Math.Max(unifiedSize * 1.18, layout1.LayoutBounds.Height) : unifiedSize * 1.18f;
            y1 = (float)lyricsRect.Y + ((float)lyricsRect.Height - h1) * 0.5f;
            y2 = y1;
        }

        if (layout1 is not null)
        {
            if (slots.ActiveSlot == DesktopLyricActiveSlot.Top)
            {
                DrawActiveLyricLine(ds, layout1, stageLeft, y1, textOpacity, litCol, glowCol, unsungCol, sweepProgress);
            }
            else
            {
                DrawPreviewLyricLine(ds, layout1, stageLeft, y1, textOpacity, unsungCol);
            }
        }

        if (layout2 is not null)
        {
            if (slots.ActiveSlot == DesktopLyricActiveSlot.Bottom)
            {
                DrawActiveLyricLine(ds, layout2, stageLeft, y2, textOpacity, litCol, glowCol, unsungCol, sweepProgress);
            }
            else
            {
                DrawPreviewLyricLine(ds, layout2, stageLeft, y2, textOpacity, unsungCol);
            }
        }
    }

    private static void DrawActiveLyricLine(
        CanvasDrawingSession ds,
        CanvasTextLayout layout,
        float stageLeft,
        float y,
        float textOpacity,
        Color litCol,
        Color glowCol,
        Color unsungCol,
        double sweepProgress)
    {
        DrawTextShadow(ds, layout, stageLeft, y, textOpacity);

        var bounds = layout.LayoutBounds;
        var sweepStartX = stageLeft + (float)bounds.Left;
        var sweepEndX = stageLeft + (float)Math.Max(bounds.Left + 1.0, bounds.Right);
        var p = (float)Math.Clamp(sweepProgress, 0.0, 1.0);

        // Wide feathered flowing-light gradient (matching LuminousLyricsView):
        // 11% half-width feather (~22% smooth transition band) with HighlightGlowColor at the frontier
        const float feather = 0.11f;
        var center = p * (1f + feather * 2f) - feather;
        var lead = Math.Clamp(center - feather, 0f, 1f);
        var mid = Math.Clamp(center, 0f, 1f);
        var trail = Math.Clamp(center + feather, 0f, 1f);

        var stops = new[]
        {
            new CanvasGradientStop { Position = 0f, Color = litCol },
            new CanvasGradientStop { Position = lead, Color = litCol },
            new CanvasGradientStop { Position = mid, Color = glowCol },
            new CanvasGradientStop { Position = trail, Color = unsungCol },
            new CanvasGradientStop { Position = 1f, Color = unsungCol },
        };
        using var sweepBrush = new CanvasLinearGradientBrush(ds, stops)
        {
            StartPoint = new Vector2(sweepStartX, y),
            EndPoint = new Vector2(sweepEndX, y),
        };
        ds.DrawTextLayout(layout, stageLeft, y, sweepBrush);
    }

    private static void DrawPreviewLyricLine(
        CanvasDrawingSession ds,
        CanvasTextLayout layout,
        float stageLeft,
        float y,
        float textOpacity,
        Color unsungCol)
    {
        DrawTextShadow(ds, layout, stageLeft, y, textOpacity * 0.90f);
        ds.DrawTextLayout(layout, stageLeft, y, unsungCol);
    }

    private static void DrawTextShadow(
        CanvasDrawingSession ds,
        CanvasTextLayout layout,
        float x,
        float y,
        float opacity)
    {
        // Soft, clean dark drop-shadow only — zero hard white outline on any cover.
        var shadowA = (byte)Math.Clamp((int)Math.Round(135f * opacity), 0, 175);
        var softA = (byte)Math.Clamp((int)Math.Round(72f * opacity), 0, 96);
        var shadowCol = Color.FromArgb(shadowA, 4, 8, 16);
        var softCol = Color.FromArgb(softA, 6, 10, 18);

        ds.DrawTextLayout(layout, x, y + 2.0f, shadowCol);
        ds.DrawTextLayout(layout, x + 0.8f, y + 1.4f, softCol);
        ds.DrawTextLayout(layout, x - 0.6f, y + 0.8f, softCol);
    }

    private void DrawInnerToolbar(CanvasDrawingSession ds, Rect cardRect, bool visible)
    {
        const float btnSize = 28f;
        const float btnGap = 10f;
        var totalW = ButtonCount * btnSize + (ButtonCount - 1) * btnGap;
        var startX = (float)cardRect.X + ((float)cardRect.Width - totalW) * 0.5f;
        var topY = (float)cardRect.Y + 6f;

        for (var i = 0; i < ButtonCount; i++)
        {
            _buttonRects[i] = new Rect(startX + i * (btnSize + btnGap), topY, btnSize, btnSize);
        }

        if (!visible) return;

        var playing = _state?.Playing == true;
        for (var i = 0; i < ButtonCount; i++)
        {
            var r = _buttonRects[i];
            var hovered = _hoveredButton == i;
            if (hovered)
            {
                var hoverBg = i == 5
                    ? Color.FromArgb(_pressedButton == i ? (byte)155 : (byte)115, 226, 68, 82)
                    : Color.FromArgb(_pressedButton == i ? (byte)95 : (byte)58, 255, 255, 255);
                ds.FillRoundedRectangle(r, 14, 14, hoverBg);
            }
            var iconCol = hovered
                ? Color.FromArgb(255, 255, 255, 255)
                : Color.FromArgb(228, 240, 244, 252);
            var cx = (float)(r.X + r.Width * 0.5);
            var cy = (float)(r.Y + r.Height * 0.5);
            DrawVectorIcon(ds, i, playing, cx, cy, iconCol);
        }

        // Crisp floating tooltip inside the card below the hovered icon
        if (_hoveredButton >= 0 && _hoveredButton < ButtonCount)
        {
            var tipText = _hoveredButton switch
            {
                0 => T("上一首", "Previous"),
                1 => playing ? T("暂停", "Pause") : T("播放", "Play"),
                2 => T("下一首", "Next"),
                3 => T("锁定桌面歌词", "Lock desktop lyrics"),
                4 => T("歌词设置", "Lyrics settings"),
                5 => T("关闭桌面歌词", "Close desktop lyrics"),
                _ => "",
            };
            if (!string.IsNullOrEmpty(tipText))
            {
                using var tipFmt = new CanvasTextFormat
                {
                    FontFamily = "Microsoft YaHei UI",
                    FontSize = 11.5f,
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                };
                using var tipLayout = new CanvasTextLayout(ds, tipText, tipFmt, 240, 24);
                var tipW = (float)tipLayout.LayoutBounds.Width + 16f;
                const float tipH = 22f;
                var btnRect = _buttonRects[_hoveredButton];
                var tipX = Math.Clamp((float)(btnRect.X + btnRect.Width * 0.5) - tipW * 0.5f,
                    (float)cardRect.X + 8f, (float)(cardRect.X + cardRect.Width) - tipW - 8f);
                var tipY = topY + btnSize + 4f;
                var tipRect = new Rect(tipX, tipY, tipW, tipH);
                ds.FillRoundedRectangle(tipRect, 6, 6, Color.FromArgb(232, 14, 18, 26));
                ds.DrawRoundedRectangle(tipRect, 6, 6, Color.FromArgb(48, 255, 255, 255), 1f);
                ds.DrawText(tipText, tipRect, Color.FromArgb(248, 245, 248, 255), tipFmt);
            }
        }
    }

    /// <summary>
    /// Draws all 6 toolbar icons using pure Win2D vector geometry (100% font-independent, never renders tofu boxes).
    /// </summary>
    private static void DrawVectorIcon(CanvasDrawingSession ds, int index, bool playing, float cx, float cy, Color color)
    {
        using var strokeStyle = new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round,
            EndCap = CanvasCapStyle.Round,
            LineJoin = CanvasLineJoin.Round,
        };

        switch (index)
        {
            case 0: // Previous (bar + left triangle)
            {
                ds.FillRoundedRectangle(cx - 6.2f, cy - 5.2f, 1.9f, 10.4f, 0.9f, 0.9f, color);
                using var pb = new CanvasPathBuilder(ds);
                pb.BeginFigure(cx - 2.6f, cy);
                pb.AddLine(cx + 5.6f, cy - 5.2f);
                pb.AddLine(cx + 5.6f, cy + 5.2f);
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var geo = CanvasGeometry.CreatePath(pb);
                ds.FillGeometry(geo, color);
                break;
            }
            case 1: // Play / Pause
            {
                if (playing)
                {
                    ds.FillRoundedRectangle(cx - 4.8f, cy - 5.6f, 3.2f, 11.2f, 1.2f, 1.2f, color);
                    ds.FillRoundedRectangle(cx + 1.6f, cy - 5.6f, 3.2f, 11.2f, 1.2f, 1.2f, color);
                }
                else
                {
                    using var pb = new CanvasPathBuilder(ds);
                    pb.BeginFigure(cx - 4.0f, cy - 6.0f);
                    pb.AddLine(cx + 6.2f, cy);
                    pb.AddLine(cx - 4.0f, cy + 6.0f);
                    pb.EndFigure(CanvasFigureLoop.Closed);
                    using var geo = CanvasGeometry.CreatePath(pb);
                    ds.FillGeometry(geo, color);
                }
                break;
            }
            case 2: // Next (right triangle + bar)
            {
                using var pb = new CanvasPathBuilder(ds);
                pb.BeginFigure(cx + 2.6f, cy);
                pb.AddLine(cx - 5.6f, cy - 5.2f);
                pb.AddLine(cx - 5.6f, cy + 5.2f);
                pb.EndFigure(CanvasFigureLoop.Closed);
                using var geo = CanvasGeometry.CreatePath(pb);
                ds.FillGeometry(geo, color);
                ds.FillRoundedRectangle(cx + 4.3f, cy - 5.2f, 1.9f, 10.4f, 0.9f, 0.9f, color);
                break;
            }
            case 3: // Lock (padlock shackle + rounded body)
            {
                // Shackle arc
                using var pb = new CanvasPathBuilder(ds);
                pb.BeginFigure(cx - 3.2f, cy - 1.2f);
                pb.AddLine(cx - 3.2f, cy - 3.4f);
                pb.AddArc(new Vector2(cx, cy - 3.4f), 3.2f, 3.2f, MathF.PI, MathF.PI);
                pb.AddLine(cx + 3.2f, cy - 1.2f);
                pb.EndFigure(CanvasFigureLoop.Open);
                using var shackle = CanvasGeometry.CreatePath(pb);
                ds.DrawGeometry(shackle, color, 1.6f, strokeStyle);
                // Lock body
                ds.DrawRoundedRectangle(cx - 5.0f, cy - 1.0f, 10.0f, 7.2f, 1.8f, 1.8f, color, 1.6f);
                // Keyhole dot
                ds.FillCircle(cx, cy + 2.6f, 1.15f, color);
                break;
            }
            case 4: // Settings (crisp 8-tooth vector gear)
            {
                ds.DrawCircle(cx, cy, 4.3f, color, 1.6f);
                ds.DrawCircle(cx, cy, 1.8f, color, 1.4f);
                for (var t = 0; t < 8; t++)
                {
                    var angle = t * MathF.PI / 4f;
                    var cos = MathF.Cos(angle);
                    var sin = MathF.Sin(angle);
                    ds.DrawLine(
                        cx + cos * 4.5f, cy + sin * 4.5f,
                        cx + cos * 6.5f, cy + sin * 6.5f,
                        color, 1.8f, strokeStyle);
                }
                break;
            }
            case 5: // Close (X)
            {
                ds.DrawLine(cx - 4.8f, cy - 4.8f, cx + 4.8f, cy + 4.8f, color, 1.8f, strokeStyle);
                ds.DrawLine(cx + 4.8f, cy - 4.8f, cx - 4.8f, cy + 4.8f, color, 1.8f, strokeStyle);
                break;
            }
        }
    }

    private int HitTestButton(float dipX, float dipY)
    {
        if (!_mouseInside || _settings?.OverlayLocked == true) return -1;
        for (var i = 0; i < ButtonCount; i++)
        {
            var r = _buttonRects[i];
            if (dipX >= r.X && dipX <= r.X + r.Width && dipY >= r.Y && dipY <= r.Y + r.Height)
            {
                return i;
            }
        }
        return -1;
    }

    private void TriggerButton(int index)
    {
        switch (index)
        {
            case 0:
                PreviousRequested?.Invoke();
                break;
            case 1:
                PlayPauseRequested?.Invoke();
                break;
            case 2:
                NextRequested?.Invoke();
                break;
            case 3:
                LockToggleRequested?.Invoke(true);
                break;
            case 4:
                SettingsRequested?.Invoke();
                break;
            case 5:
                Close(userInitiated: true);
                break;
        }
    }

    // ------------------------------------------------------------------ Win32 Window & WndProc

    private static void EnsureWindowClassRegistered()
    {
        if (_classRegistered) return;
        _staticWndProc = StaticWndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = 0,
            lpfnWndProc = _staticWndProc,
            hInstance = GetModuleHandle(null),
            hCursor = LoadCursor(IntPtr.Zero, new IntPtr(IDC_ARROW)),
            lpszClassName = WindowClassName,
        };
        RegisterClassEx(ref wc);
        _classRegistered = true;
    }

    private void CreateLayeredWindow()
    {
        var exStyle = WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        _hwnd = CreateWindowEx(
            exStyle,
            WindowClassName,
            "Aurora Music 桌面歌词",
            WS_POPUP,
            0, 0, _dipWidth, _dipHeight,
            IntPtr.Zero, IntPtr.Zero,
            GetModuleHandle(null), IntPtr.Zero);
        if (_hwnd != IntPtr.Zero)
        {
            _instances[_hwnd] = this;
        }
    }

    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hwnd, out var instance))
        {
            return instance.HandleMessage(hwnd, msg, wParam, lParam);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private IntPtr HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_NOACTIVATE);

            case WM_MOUSEMOVE:
            {
                var scale = _dpi / 96f;
                var px = (short)(lParam.ToInt64() & 0xFFFF);
                var py = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var dipX = px / scale;
                var dipY = py / scale;

                if (_dragging)
                {
                    if (GetCursorPos(out var cur))
                    {
                        _winX = _windowStart.X + (cur.X - _dragStartScreen.X);
                        _winY = _windowStart.Y + (cur.Y - _dragStartScreen.Y);
                        SetWindowPos(_hwnd, HWND_TOPMOST, _winX, _winY, 0, 0,
                            SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
                    }
                    return IntPtr.Zero;
                }

                var entered = !_mouseInside;
                if (entered)
                {
                    _mouseInside = true;
                }
                if (!_trackingMouseLeave)
                {
                    var tme = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = TME_LEAVE,
                        hwndTrack = hwnd,
                    };
                    TrackMouseEvent(ref tme);
                    _trackingMouseLeave = true;
                }

                var hit = HitTestButton(dipX, dipY);
                if (entered || hit != _hoveredButton)
                {
                    _hoveredButton = hit;
                    RequestRedraw();
                }
                return IntPtr.Zero;
            }

            case WM_MOUSELEAVE:
                _trackingMouseLeave = false;
                _mouseInside = false;
                _hoveredButton = -1;
                _pressedButton = -1;
                RequestRedraw();
                return IntPtr.Zero;

            case WM_LBUTTONDOWN:
            {
                if (_settings?.OverlayLocked == true) return IntPtr.Zero;
                var scale = _dpi / 96f;
                var px = (short)(lParam.ToInt64() & 0xFFFF);
                var py = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                var hit = HitTestButton(px / scale, py / scale);
                if (hit >= 0)
                {
                    _pressedButton = hit;
                    SetCapture(hwnd);
                    RequestRedraw();
                    return IntPtr.Zero;
                }
                if (GetCursorPos(out _dragStartScreen))
                {
                    _windowStart = new POINT { X = _winX, Y = _winY };
                    _dragging = true;
                    SetCapture(hwnd);
                }
                return IntPtr.Zero;
            }

            case WM_LBUTTONUP:
            {
                if (_pressedButton >= 0)
                {
                    var scale = _dpi / 96f;
                    var px = (short)(lParam.ToInt64() & 0xFFFF);
                    var py = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    var hit = HitTestButton(px / scale, py / scale);
                    var btn = _pressedButton;
                    _pressedButton = -1;
                    ReleaseCapture();
                    RequestRedraw();
                    if (hit == btn)
                    {
                        TriggerButton(btn);
                    }
                    return IntPtr.Zero;
                }
                if (_dragging)
                {
                    _dragging = false;
                    ReleaseCapture();
                    if (_winX != _windowStart.X || _winY != _windowStart.Y)
                    {
                        PositionChanged?.Invoke(_winX, _winY);
                    }
                }
                return IntPtr.Zero;
            }

            case WM_CAPTURECHANGED:
                _dragging = false;
                _pressedButton = -1;
                return IntPtr.Zero;

            case WM_DPICHANGED:
                ApplyWindowMetricsAndLock();
                RequestRedraw();
                return IntPtr.Zero;
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void DisposeDib()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero)
        {
            SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }
        if (_dibBitmap != IntPtr.Zero)
        {
            DeleteObject(_dibBitmap);
            _dibBitmap = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _dibPixelW = 0;
        _dibPixelH = 0;
    }

    private void DisposeTextLayout1()
    {
        _cachedLayout1?.Dispose(); _cachedLayout1 = null;
        _cachedFmt1?.Dispose(); _cachedFmt1 = null;
        _cachedLayout1Key = "";
    }

    private void DisposeTextLayout2()
    {
        _cachedLayout2?.Dispose(); _cachedLayout2 = null;
        _cachedFmt2?.Dispose(); _cachedFmt2 = null;
        _cachedLayout2Key = "";
    }

    private void DisposeTextLayouts()
    {
        DisposeTextLayout1();
        DisposeTextLayout2();
    }

    private void DisposeGraphics()
    {
        DisposeTextLayouts();
        _renderTarget?.Dispose();
        _renderTarget = null;
        _pixelIBuffer = null;
        _pixelScratch = null;
        _device = null;
        DisposeDib();
    }

    private static RECT GetPrimaryWorkArea()
    {
        var rect = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
        SystemParametersInfo(SPI_GETWORKAREA, 0, ref rect, 0);
        return rect;
    }

    private static RECT GetCurrentMonitorWorkArea(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero)
        {
            var hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMon, ref info)) return info.rcWork;
            }
        }
        return GetPrimaryWorkArea();
    }

    private static RECT GetWorkAreaForPoint(int x, int y)
    {
        var hMon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        if (hMon != IntPtr.Zero)
        {
            var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref info)) return info.rcWork;
        }
        return GetPrimaryWorkArea();
    }

    // ------------------------------------------------------------------ Win32 P/Invoke

    private const uint WS_POPUP = 0x80000000;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int SW_SHOWNOACTIVATE = 4;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_CAPTURECHANGED = 0x0215;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint WM_DPICHANGED = 0x02E0;
    private const int MA_NOACTIVATE = 3;
    private const uint TME_LEAVE = 0x00000002;
    private const int IDC_ARROW = 32512;

    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x00000002;
    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int CX; public int CY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

    [DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
