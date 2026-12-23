using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>
/// Standalone GPU-accelerated "Luminous Lyrics" (流光歌词) renderer inspired by QQ Music:
/// - Independent per-line spring physics with staggered cascading wave delay & elastic inertia
/// - Tempo-adaptive animation cadence derived from actual cue intervals
/// - Continuous feathered flowing-light gradient sweep (real word timing or smooth LRC simulation)
/// - Subtle active-line upward float and distance-based progressive opacity + Gaussian depth-of-field blur
/// - Crisp modern bold Chinese sans-serif typography and seamless top/bottom viewport fade
/// </summary>
public sealed class LuminousLyricsView : Grid
{
    private static readonly string PreferredFontFamily = ResolvePreferredFontFamily();

    private sealed class LineState
    {
        public string Text = "";
        public long At;
        public float BaseY;
        public float Height = 36f;
        public float CurrentY;
        public float VelocityY;
        public float TargetY;
        public double StaggerMs;
        public float FloatY;
        public float CurrentOpacity = 0.35f;
        public float CurrentBlur;
        public float CurrentScale = 1.0f;
        public float ScaleVelocity;
        public double WaveEntryElapsedMs = 1000.0;
        public float WaveTiltDir = 1.0f;
        public float WaveFloatY;
        public float WaveRotDeg;
        public CanvasTextLayout? Layout;
        public CanvasTextLayout? ActiveLayout;
    }

    private CanvasControl? _canvas;
    private bool _disposed;
    private readonly List<LineState> _lines = new();
    private IReadOnlyList<CueDto> _cues = Array.Empty<CueDto>();
    private LuminousPalette _palette = LuminousPalette.Default;

    private int _activeIndex = -1;
    private int _hoverIndex = -1;
    private long _trackLengthMs;
    private double _currentPosMs;
    private bool _isPlaying;
    private bool _autoScroll = true;
    private bool _waveAnimationEnabled = true;
    private float _fontSize = 22f;
    private float _lineSpacing = 22f;
    private CanvasHorizontalAlignment _alignment = CanvasHorizontalAlignment.Left;

    // Manual wheel scrolling state (temporarily lifts blur and returns smoothly to active line after idle)
    private float _manualScrollOffset;
    private long _manualScrollTicks;
    private bool _manualScrolling;

    // Animation loop state
    private long _lastFrameTicks;
    private bool _springActive;
    private float _springStiffness = 152f;
    private float _springDamping = 21.0f;
    private float _lastLayoutWidth;
    private bool _layoutsDirty = true;

    public event Action<long>? SeekRequested;
    public event Action? AnimationRequested;

    public LuminousLyricsView()
    {
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _canvas = new CanvasControl
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ClearColor = Color.FromArgb(0, 0, 0, 0),
        };
        _canvas.Draw += Canvas_Draw;
        _canvas.CreateResources += Canvas_CreateResources;
        _canvas.SizeChanged += Canvas_SizeChanged;
        Children.Add(_canvas);

        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) =>
        {
            if (_hoverIndex != -1)
            {
                _hoverIndex = -1;
                WakeAnimation();
            }
        };
        Tapped += OnTapped;
        PointerWheelChanged += OnPointerWheelChanged;
        Loaded += (_, _) =>
        {
            if (_disposed) return;
            _layoutsDirty = true;
            WakeAnimation();
        };
        Unloaded += (_, _) =>
        {
            DisposeLayouts();
            if (App.Main?.IsCleaningUp == true)
            {
                CleanupForExit();
            }
        };
    }

    private void Canvas_CreateResources(CanvasControl sender, Microsoft.Graphics.Canvas.UI.CanvasCreateResourcesEventArgs args)
    {
        if (_disposed) return;
        _layoutsDirty = true;
        InvalidateCanvas();
    }

    private void Canvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed || _canvas is null) return;
        var w = (float)_canvas.ActualWidth;
        if (Math.Abs(w - _lastLayoutWidth) > 1.0f)
        {
            _layoutsDirty = true;
            InvalidateCanvas();
        }
    }

    private void InvalidateCanvas()
    {
        if (_disposed) return;
        _canvas?.Invalidate();
    }

    private void WakeAnimation()
    {
        if (_disposed) return;
        if (!_springActive) _lastFrameTicks = Stopwatch.GetTimestamp();
        _springActive = true;
        InvalidateCanvas();
        AnimationRequested?.Invoke();
    }

    /// <summary>
    /// Permanently tears down the Win2D CanvasControl on application exit so D2D/DXGI
    /// COM cycles never outlive the XAML Island. Do not call during normal navigation/reparent.
    /// </summary>
    public void CleanupForExit()
    {
        if (_disposed) return;
        _disposed = true;
        PauseAnimations();
        DisposeLayouts();
        var canvas = _canvas;
        _canvas = null;
        if (canvas is not null)
        {
            canvas.Draw -= Canvas_Draw;
            canvas.CreateResources -= Canvas_CreateResources;
            canvas.SizeChanged -= Canvas_SizeChanged;
            try
            {
                canvas.RemoveFromVisualTree();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("LuminousLyricsView.Cleanup", "RemoveFromVisualTree failed", ex);
            }
            try
            {
                Children.Remove(canvas);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("LuminousLyricsView.Cleanup", "Remove canvas child failed", ex);
            }
        }
    }

    public void SetWaveAnimationEnabled(bool enabled)
    {
        if (_waveAnimationEnabled == enabled) return;
        _waveAnimationEnabled = enabled;
        if (!enabled)
        {
            for (var i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i];
                line.StaggerMs = 0.0;
                line.VelocityY = 0f;
                line.CurrentY = line.TargetY;
                line.CurrentScale = 1.0f;
                line.ScaleVelocity = 0f;
                line.FloatY = 0f;
                line.WaveFloatY = 0f;
                line.WaveRotDeg = 0f;
                line.WaveEntryElapsedMs = 1000.0;
            }
            _springActive = false;
        }
        else
        {
            _springActive = true;
        }
        if (Visibility == Visibility.Visible) InvalidateCanvas();
    }

    public void PauseAnimations()
    {
        _isPlaying = false;
        _lastFrameTicks = 0;
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].WaveEntryElapsedMs = 1000.0;
            _lines[i].WaveFloatY = 0f;
            _lines[i].WaveRotDeg = 0f;
        }
    }

    public void RefreshView()
    {
        _layoutsDirty = true;
        _springActive = true;
        if (Visibility == Visibility.Visible) InvalidateCanvas();
    }

    public bool NeedsAnimation =>
        !_disposed && _canvas is not null && Visibility == Visibility.Visible && (_isPlaying || _springActive || _manualScrolling);

    public void SetPalette(LuminousPalette palette)
    {
        _palette = palette;
        if (Visibility == Visibility.Visible) InvalidateCanvas();
    }

    public void SetTypography(double fontSize, double lineSpacing, TextAlignment alignment, bool autoScroll)
    {
        var fs = (float)Math.Clamp(fontSize, 14.0, 38.0);
        var ls = (float)Math.Clamp(lineSpacing, 12.0, 40.0);
        var align = alignment switch
        {
            TextAlignment.Center => CanvasHorizontalAlignment.Center,
            TextAlignment.Right => CanvasHorizontalAlignment.Right,
            _ => CanvasHorizontalAlignment.Left,
        };
        var changed = Math.Abs(fs - _fontSize) > 0.25f || Math.Abs(ls - _lineSpacing) > 0.25f || align != _alignment;
        _fontSize = fs;
        _lineSpacing = ls;
        _alignment = align;
        _autoScroll = autoScroll;
        if (changed)
        {
            _layoutsDirty = true;
            _springActive = true;
            if (Visibility == Visibility.Visible) InvalidateCanvas();
        }
    }

    public void SetCues(IReadOnlyList<CueDto> cues, int activeIndex, double positionMs, long trackLengthMs)
    {
        DisposeLayouts();
        _lines.Clear();
        _cues = cues;
        _trackLengthMs = trackLengthMs;
        _currentPosMs = positionMs;
        _activeIndex = activeIndex;
        _manualScrolling = false;
        _manualScrollOffset = 0f;

        for (var i = 0; i < cues.Count; i++)
        {
            _lines.Add(new LineState
            {
                Text = string.IsNullOrWhiteSpace(cues[i].Text) ? " " : cues[i].Text,
                At = cues[i].At,
            });
        }
        _layoutsDirty = true;
        _springActive = true;
        if (Visibility == Visibility.Visible) InvalidateCanvas();
    }

    public void SetActiveIndex(int index, double positionMs, long trackLengthMs, bool snapImmediate = false)
    {
        _currentPosMs = positionMs;
        _trackLengthMs = trackLengthMs;
        if (index == _activeIndex && !snapImmediate) return;

        var oldIndex = _activeIndex;
        _activeIndex = index;

        if (_lines.Count == 0) return;

        // Adaptive spring cadence derived from real lyric line interval:
        // Fast lines (< 1.5s) tighten wave delay & spring stiffness; slow ballads relax for lush inertia.
        double lineIntervalMs = 2800.0;
        if (index >= 0 && index + 1 < _cues.Count && _cues[index].At >= 0 && _cues[index + 1].At > _cues[index].At)
        {
            lineIntervalMs = Math.Clamp(_cues[index + 1].At - _cues[index].At, 650.0, 5500.0);
        }
        var cadence = Math.Clamp((lineIntervalMs - 700.0) / 2600.0, 0.38, 1.15);
        _springStiffness = (float)(215.0 - cadence * 72.0); // ~132 (ballad) .. ~188 (fast)
        _springDamping = (float)(2.0 * 0.86 * Math.Sqrt(_springStiffness)); // silky slightly-elastic settle

        var jumpSize = oldIndex < 0 ? 99 : Math.Abs(index - oldIndex);
        var shouldSnap = snapImmediate || !_waveAnimationEnabled || jumpSize > 12;
        var staggerUnitMs = shouldSnap ? 0.0 : Math.Clamp(40.0 * cadence, 35.0, 45.0);

        if (index >= 0 && index < _lines.Count)
        {
            var activeLine = _lines[index];
            if (!shouldSnap && _waveAnimationEnabled)
            {
                activeLine.WaveEntryElapsedMs = 0.0;
                activeLine.WaveTiltDir = (index % 2 == 0) ? 1.0f : -1.0f;
            }
            else
            {
                activeLine.WaveEntryElapsedMs = 1000.0;
                activeLine.WaveFloatY = 0f;
                activeLine.WaveRotDeg = 0f;
            }
        }

        if (_autoScroll && !_manualScrolling)
        {
            UpdateTargets(snapImmediate: shouldSnap, staggerUnitMs: staggerUnitMs);
        }
        _springActive = !shouldSnap;
        if (Visibility == Visibility.Visible) InvalidateCanvas();
    }

    public void StepFrame(double positionMs, long trackLengthMs, bool isPlaying)
    {
        _currentPosMs = positionMs;
        _trackLengthMs = trackLengthMs;
        _isPlaying = isPlaying;

        if (Visibility != Visibility.Visible) return;

        var now = Stopwatch.GetTimestamp();
        if (_lastFrameTicks == 0) _lastFrameTicks = now;
        var dt = (now - _lastFrameTicks) / (double)Stopwatch.Frequency;
        _lastFrameTicks = now;
        dt = Math.Clamp(dt, 0.001, 0.033);

        // Return from manual wheel browsing after 2.6 seconds of idle
        if (_manualScrolling)
        {
            var idleSec = (now - _manualScrollTicks) / (double)Stopwatch.Frequency;
            if (idleSec >= 2.6)
            {
                _manualScrolling = false;
                _manualScrollOffset = 0f;
                UpdateTargets(snapImmediate: false, staggerUnitMs: 24.0);
                _springActive = true;
            }
        }

        if (_lines.Count > 0 && !_layoutsDirty)
        {
            var anyMoving = StepPhysics(dt);
            _springActive = anyMoving;
        }

        if (_isPlaying || _springActive || _manualScrolling || _layoutsDirty)
        {
            InvalidateCanvas();
        }
    }

    private bool StepPhysics(double dt)
    {
        var dtF = (float)dt;
        var dtMs = dt * 1000.0;
        var anyMoving = false;
        var smoothRate = 1.0f - MathF.Exp(-10.5f * dtF);
        var floatRate = 1.0f - MathF.Exp(-8.5f * dtF);

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (line.StaggerMs > 0.0)
            {
                line.StaggerMs = Math.Max(0.0, line.StaggerMs - dtMs);
                anyMoving = true;
            }
            else
            {
                var diff = line.TargetY - line.CurrentY;
                if (MathF.Abs(diff) > 0.08f || MathF.Abs(line.VelocityY) > 0.45f)
                {
                    var accel = _springStiffness * diff - _springDamping * line.VelocityY;
                    line.VelocityY += accel * dtF;
                    line.CurrentY += line.VelocityY * dtF;
                    anyMoving = true;
                }
                else
                {
                    line.CurrentY = line.TargetY;
                    line.VelocityY = 0f;
                }
            }

            var isActive = i == _activeIndex;
            var dist = _activeIndex < 0 ? 0 : Math.Abs(i - _activeIndex);

            // Active line gently floats upward by -2.5px while singing (only when wave animation enabled)
            var targetFloat = (isActive && _waveAnimationEnabled) ? -2.5f : 0f;
            if (MathF.Abs(targetFloat - line.FloatY) > 0.05f)
            {
                line.FloatY += (targetFloat - line.FloatY) * floatRate;
                anyMoving = true;
            }
            else
            {
                line.FloatY = targetFloat;
            }

            // Layer 1: Active line elastic spring zoom (1.0 -> 1.095 with visible elastic overshoot)
            var targetScale = (isActive && _waveAnimationEnabled) ? 1.095f : 1.0f;
            if (_waveAnimationEnabled)
            {
                var scaleDiff = targetScale - line.CurrentScale;
                if (MathF.Abs(scaleDiff) > 0.0008f || MathF.Abs(line.ScaleVelocity) > 0.004f)
                {
                    const float scaleStiffness = 245f;
                    const float scaleDamping = 17.5f;
                    var sAccel = scaleStiffness * scaleDiff - scaleDamping * line.ScaleVelocity;
                    line.ScaleVelocity += sAccel * dtF;
                    line.CurrentScale += line.ScaleVelocity * dtF;
                    anyMoving = true;
                }
                else
                {
                    line.CurrentScale = targetScale;
                    line.ScaleVelocity = 0f;
                }
            }
            else
            {
                line.CurrentScale = 1.0f;
                line.ScaleVelocity = 0f;
            }

            // Layer 2: Buoyant elastic wave entry (+11px -> -4.2px -> 0px) & subtle wobble (±1.9° -> 0°)
            const double waveDurationMs = 460.0;
            if (_waveAnimationEnabled && isActive && line.WaveEntryElapsedMs < waveDurationMs)
            {
                line.WaveEntryElapsedMs = Math.Min(waveDurationMs, line.WaveEntryElapsedMs + dtMs);
                var p = (float)(line.WaveEntryElapsedMs / waveDurationMs);
                var env = MathF.Pow(1f - p, 1.55f);
                line.WaveFloatY = env * (11.0f * MathF.Cos(p * MathF.PI * 1.55f) - 2.2f * MathF.Sin(p * MathF.PI * 2.0f));
                line.WaveRotDeg = line.WaveTiltDir * env * 1.9f * MathF.Cos(p * MathF.PI * 1.65f);
                if (p >= 0.999f)
                {
                    line.WaveFloatY = 0f;
                    line.WaveRotDeg = 0f;
                }
                else
                {
                    anyMoving = true;
                }
            }
            else
            {
                line.WaveFloatY = 0f;
                line.WaveRotDeg = 0f;
            }

            var targetOpacity = ResolveTargetOpacity(i, dist);
            if (MathF.Abs(targetOpacity - line.CurrentOpacity) > 0.004f)
            {
                line.CurrentOpacity += (targetOpacity - line.CurrentOpacity) * smoothRate;
                anyMoving = true;
            }
            else
            {
                line.CurrentOpacity = targetOpacity;
            }

            var targetBlur = ResolveTargetBlur(i, dist);
            if (MathF.Abs(targetBlur - line.CurrentBlur) > 0.03f)
            {
                line.CurrentBlur += (targetBlur - line.CurrentBlur) * smoothRate;
                anyMoving = true;
            }
            else
            {
                line.CurrentBlur = targetBlur;
            }
        }
        return anyMoving;
    }

    private bool IsUntimed => _lines.Count > 0 && _lines.TrueForAll(l => l.At < 0);

    private float ResolveTargetOpacity(int index, int dist)
    {
        if (IsUntimed) return index == _hoverIndex ? 0.96f : 0.84f;
        if (index == _activeIndex) return 1.0f;
        if (index == _hoverIndex) return 0.88f;
        if (_manualScrolling) return 0.68f;
        return dist switch
        {
            0 => 1.0f,
            1 => 0.62f,
            2 => 0.48f,
            3 => 0.36f,
            4 => 0.25f,
            _ => 0.15f,
        };
    }

    private float ResolveTargetBlur(int index, int dist)
    {
        if (IsUntimed || index == _activeIndex || index == _hoverIndex || _manualScrolling) return 0f;
        return dist switch
        {
            0 => 0f,
            1 => 0f,
            2 => 0.45f,
            3 => 0.95f,
            4 => 1.45f,
            _ => 2.0f,
        };
    }

    private void RebuildLayouts(CanvasControl sender)
    {
        DisposeLayouts();
        var width = MathF.Max(120f, (float)sender.ActualWidth - 16f);
        _lastLayoutWidth = (float)sender.ActualWidth;

        using var normalFmt = new CanvasTextFormat
        {
            FontFamily = PreferredFontFamily,
            FontSize = _fontSize,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = _alignment,
            WordWrapping = CanvasWordWrapping.Wrap,
            LineSpacingMode = CanvasLineSpacingMode.Uniform,
            LineSpacing = _fontSize * 1.36f,
            LineSpacingBaseline = _fontSize * 1.06f,
        };
        using var activeFmt = new CanvasTextFormat
        {
            FontFamily = PreferredFontFamily,
            FontSize = _fontSize,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = _alignment,
            WordWrapping = CanvasWordWrapping.Wrap,
            LineSpacingMode = CanvasLineSpacingMode.Uniform,
            LineSpacing = _fontSize * 1.36f,
            LineSpacingBaseline = _fontSize * 1.06f,
        };

        var y = 0f;
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            line.Layout = new CanvasTextLayout(sender, line.Text, normalFmt, width, 400f);
            line.ActiveLayout = new CanvasTextLayout(sender, line.Text, activeFmt, width, 400f);
            var h = MathF.Max(_fontSize * 1.35f, (float)line.ActiveLayout.LayoutBounds.Height);
            line.BaseY = y;
            line.Height = h;
            y += h + _lineSpacing;
        }

        _layoutsDirty = false;
        UpdateTargets(snapImmediate: true, staggerUnitMs: 0.0);
    }

    private void UpdateTargets(bool snapImmediate, double staggerUnitMs)
    {
        if (_lines.Count == 0) return;
        var viewportH = MathF.Max(200f, (float)(_canvas?.ActualHeight ?? ActualHeight));
        const float initialTopPad = 14f;
        var steadyAnchorY = viewportH * 0.36f;

        var activeIdx = Math.Clamp(_activeIndex < 0 ? 0 : _activeIndex, 0, _lines.Count - 1);
        var activeBaseY = _lines[activeIdx].BaseY;
        // Keep early lines (0-1) neatly aligned below the title/subtitle instead of leaving a
        // large empty gap; once activeBaseY passes (steadyAnchorY - initialTopPad), smoothly
        // transition to the 36% steady anchor.
        var baseOffset = MathF.Min(initialTopPad, steadyAnchorY - activeBaseY) + _manualScrollOffset;

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            line.TargetY = line.BaseY + baseOffset;
            if (snapImmediate)
            {
                line.CurrentY = line.TargetY;
                line.VelocityY = 0f;
                line.StaggerMs = 0.0;
                var dist = _activeIndex < 0 ? 0 : Math.Abs(i - _activeIndex);
                line.CurrentOpacity = ResolveTargetOpacity(i, dist);
                line.CurrentBlur = ResolveTargetBlur(i, dist);
                line.CurrentScale = (i == _activeIndex && _waveAnimationEnabled) ? 1.08f : 1.0f;
                line.ScaleVelocity = 0f;
                line.FloatY = (i == _activeIndex && _waveAnimationEnabled) ? -2.5f : 0f;
                line.WaveFloatY = 0f;
                line.WaveRotDeg = 0f;
                line.WaveEntryElapsedMs = 1000.0;
            }
            else if (staggerUnitMs > 0.0)
            {
                var signed = i - activeIdx;
                if (signed == 0)
                {
                    line.StaggerMs = 0.0;
                }
                else if (signed > 0)
                {
                    // Cascading wave below the active line (QQ Music / Apple Music signature accordion follow)
                    line.StaggerMs = Math.Min(signed, 7) * staggerUnitMs;
                }
                else
                {
                    // Gentle leading drift for lines moving above
                    line.StaggerMs = Math.Min(-signed, 4) * (staggerUnitMs * 0.42);
                }
            }
        }
    }

    private void Canvas_Draw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_disposed || _canvas is null) return;
        try
        {
            CanvasDrawCore(sender, args);
        }
        catch (Exception ex)
        {
            AppLogger.Error("LuminousLyricsView.Canvas_Draw", "Draw failed", ex);
        }
    }

    private void CanvasDrawCore(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (_lines.Count == 0) return;
        if (_layoutsDirty || _lines[0].Layout is null || Math.Abs((float)sender.ActualWidth - _lastLayoutWidth) > 1.0f)
        {
            RebuildLayouts(sender);
        }

        var ds = args.DrawingSession;
        ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;

        var viewportW = (float)sender.ActualWidth;
        var viewportH = (float)sender.ActualHeight;
        if (viewportW <= 0 || viewportH <= 0) return;

        const float padX = 4f;
        const float initialTopPad = 14f;
        const float topFade = 72f;
        const float bottomFade = 96f;
        var topFadeStrength = Math.Clamp((initialTopPad - _lines[0].CurrentY) / 48f, 0f, 1f);

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var drawY = line.CurrentY + line.FloatY + line.WaveFloatY;
            if (drawY + line.Height < -40f || drawY > viewportH + 40f) continue;

            // Smooth top & bottom edge fade (cubic smoothstep); only engage top fade once
            // line 0 has actually scrolled upward past initialTopPad.
            var centerY = drawY + line.Height * 0.5f;
            float edgeFade = 1.0f;
            if (centerY < topFade && topFadeStrength > 0.001f)
            {
                var t = Math.Clamp(centerY / topFade, 0f, 1f);
                var smooth = t * t * (3f - 2f * t);
                edgeFade = 1.0f - topFadeStrength * (1.0f - smooth);
            }
            else if (centerY > viewportH - bottomFade)
            {
                var t = Math.Clamp((viewportH - centerY) / bottomFade, 0f, 1f);
                edgeFade = t * t * (3f - 2f * t);
            }

            var finalOpacity = Math.Clamp(line.CurrentOpacity * edgeFade, 0f, 1f);
            if (finalOpacity < 0.01f) continue;

            var isActive = i == _activeIndex;
            if (isActive && _waveAnimationEnabled && _isPlaying && i < _cues.Count && _cues[i].Words.Count == 0)
            {
                // Standard line-by-line LRC: gentle breathing shimmer while playing
                var sec = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                var breath = 0.94f + 0.06f * (0.5f + 0.5f * MathF.Sin((float)(sec * 2.8)));
                finalOpacity = Math.Clamp(finalOpacity * breath, 0f, 1f);
            }
            var layout = isActive ? line.ActiveLayout : line.Layout;
            if (layout is null) continue;

            var scale = line.CurrentScale;
            var rotDeg = line.WaveRotDeg;
            var anchorX = _alignment switch
            {
                CanvasHorizontalAlignment.Center => (viewportW - 16f) * 0.5f + padX,
                CanvasHorizontalAlignment.Right => viewportW - 16f + padX,
                _ => padX,
            };
            var anchorY = drawY + line.Height * 0.5f;
            var anchor = new Vector2(anchorX, anchorY);
            var prevTransform = ds.Transform;
            if (MathF.Abs(scale - 1.0f) > 0.001f || MathF.Abs(rotDeg) > 0.01f)
            {
                var local = Matrix3x2.Identity;
                if (MathF.Abs(rotDeg) > 0.01f)
                {
                    local *= Matrix3x2.CreateRotation(rotDeg * (MathF.PI / 180f), anchor);
                }
                if (MathF.Abs(scale - 1.0f) > 0.001f)
                {
                    local *= Matrix3x2.CreateScale(scale, scale, anchor);
                }
                ds.Transform = local * prevTransform;
            }

            if (isActive)
            {
                DrawActiveLuminousLine(sender, ds, layout, padX, drawY, finalOpacity);
            }
            else
            {
                DrawNormalDepthLine(sender, ds, layout, padX, drawY, finalOpacity, line.CurrentBlur);
            }

            ds.Transform = prevTransform;
        }
    }

    private void DrawActiveLuminousLine(
        CanvasControl sender,
        CanvasDrawingSession ds,
        CanvasTextLayout layout,
        float x,
        float y,
        float opacity)
    {
        var progress = LyricSweepHelper.ComputeLineProgress(_cues, _activeIndex, _currentPosMs, _trackLengthMs);
        var sung = ApplyAlpha(_palette.SungColor, opacity);
        var edge = ApplyAlpha(_palette.SweepEdgeColor, opacity);
        var unsung = ApplyAlpha(_palette.UnsungActiveColor, opacity);

        var lineMetrics = layout.LineMetrics;
        if (_waveAnimationEnabled && _activeIndex >= 0 && _activeIndex < _cues.Count && _cues[_activeIndex].Words.Count > 0)
        {
            if (TryDrawWordTimedLuminousLine(sender, ds, layout, _cues[_activeIndex], x, y, sung, edge, unsung))
            {
                return;
            }
        }
        if (lineMetrics.Length <= 1)
        {
            var bounds = layout.LayoutBounds;
            var startX = x + (float)bounds.Left;
            var endX = startX + MathF.Max(12f, (float)bounds.Width);
            using var brush = CreateLuminousSweepBrush(sender, startX, endX, sung, edge, unsung, (float)progress);
            ds.DrawTextLayout(layout, x, y, brush);
            return;
        }

        // Multi-line wrapped active lyric: sweep cleanly line-by-line across wrapped visual rows
        // using actual DirectWrite character region bounds so row 0 ascenders are NEVER clipped.
        var totalChars = 0;
        for (var r = 0; r < lineMetrics.Length; r++) totalChars += Math.Max(1, lineMetrics[r].CharacterCount);
        var targetChars = progress * totalChars;

        var drawBounds = layout.DrawBounds;
        var rowTops = new float[lineMetrics.Length];
        var rowBottoms = new float[lineMetrics.Length];
        float fallbackY = y;
        int scanOffset = 0;
        for (var r = 0; r < lineMetrics.Length; r++)
        {
            var rowChars = Math.Max(1, lineMetrics[r].CharacterCount);
            var rowH = MathF.Max(1f, lineMetrics[r].Height);
            try
            {
                var regions = layout.GetCharacterRegions(scanOffset, rowChars);
                if (regions.Length > 0)
                {
                    float minT = float.MaxValue, maxB = float.MinValue;
                    for (var k = 0; k < regions.Length; k++)
                    {
                        var rb = regions[k].LayoutBounds;
                        minT = MathF.Min(minT, y + (float)rb.Top);
                        maxB = MathF.Max(maxB, y + (float)(rb.Top + rb.Height));
                    }
                    rowTops[r] = minT;
                    rowBottoms[r] = maxB;
                }
                else
                {
                    rowTops[r] = fallbackY;
                    rowBottoms[r] = fallbackY + rowH;
                }
            }
            catch
            {
                rowTops[r] = fallbackY;
                rowBottoms[r] = fallbackY + rowH;
            }
            fallbackY += rowH;
            scanOffset += rowChars;
        }

        int charOffset = 0;
        for (var r = 0; r < lineMetrics.Length; r++)
        {
            var lm = lineMetrics[r];
            var rowChars = Math.Max(1, lm.CharacterCount);
            var rowProg = (float)Math.Clamp((targetChars - charOffset) / rowChars, 0.0, 1.0);

            var clipTop = r == 0
                ? MathF.Min(rowTops[r], y + (float)drawBounds.Top) - 16f
                : (rowBottoms[r - 1] + rowTops[r]) * 0.5f;
            var clipBottom = r == lineMetrics.Length - 1
                ? MathF.Max(rowBottoms[r], y + (float)(drawBounds.Top + drawBounds.Height)) + 16f
                : (rowBottoms[r] + rowTops[r + 1]) * 0.5f;
            var clipH = MathF.Max(1f, clipBottom - clipTop);

            var clipRect = new Rect(-16, clipTop, sender.ActualWidth + 32, clipH);
            using (ds.CreateLayer(1.0f, clipRect))
            {
                if (rowProg >= 0.999f)
                {
                    using var solid = new CanvasSolidColorBrush(sender, sung);
                    ds.DrawTextLayout(layout, x, y, solid);
                }
                else if (rowProg <= 0.001f)
                {
                    using var solid = new CanvasSolidColorBrush(sender, unsung);
                    ds.DrawTextLayout(layout, x, y, solid);
                }
                else
                {
                    var bounds = layout.LayoutBounds;
                    var startX = x + (float)bounds.Left;
                    var endX = startX + MathF.Max(12f, (float)bounds.Width);
                    using var brush = CreateLuminousSweepBrush(sender, startX, endX, sung, edge, unsung, rowProg);
                    ds.DrawTextLayout(layout, x, y, brush);
                }
            }
            charOffset += rowChars;
        }
    }

    private bool TryDrawWordTimedLuminousLine(
        CanvasControl sender,
        CanvasDrawingSession ds,
        CanvasTextLayout layout,
        CueDto cue,
        float x,
        float y,
        Color sung,
        Color edge,
        Color unsung)
    {
        var words = cue.Words;
        if (words.Count == 0 || string.IsNullOrEmpty(cue.Text)) return false;

        double lineEnd;
        if (_activeIndex + 1 < _cues.Count && _cues[_activeIndex + 1].At > cue.At)
        {
            lineEnd = _cues[_activeIndex + 1].At;
        }
        else if (_trackLengthMs > cue.At)
        {
            lineEnd = Math.Min(_trackLengthMs, cue.At + 6000.0);
        }
        else
        {
            lineEnd = cue.At + 4200.0;
        }

        var text = cue.Text;
        var cursor = 0;
        var ranges = new List<(int Start, int Length, float Progress)>(words.Count);
        for (var i = 0; i < words.Count; i++)
        {
            var wt = words[i].Text ?? "";
            if (wt.Length == 0) continue;
            var found = text.IndexOf(wt, cursor, StringComparison.Ordinal);
            if (found < 0) return false;
            var wStart = (double)words[i].At;
            var wEnd = i + 1 < words.Count && words[i + 1].At > words[i].At
                ? (double)words[i + 1].At
                : Math.Max(wStart + 240.0, Math.Min(lineEnd, wStart + 900.0));
            var prog = _currentPosMs >= wEnd
                ? 1f
                : _currentPosMs <= wStart
                    ? 0f
                    : (float)Math.Clamp((_currentPosMs - wStart) / Math.Max(60.0, wEnd - wStart), 0.0, 1.0);
            ranges.Add((found, wt.Length, prog));
            cursor = found + wt.Length;
        }
        if (ranges.Count == 0) return false;

        using var sungBrush = new CanvasSolidColorBrush(sender, sung);
        using var unsungBrush = new CanvasSolidColorBrush(sender, unsung);
        foreach (var (start, length, prog) in ranges)
        {
            var regions = layout.GetCharacterRegions(start, length);
            if (regions.Length == 0) continue;
            // Gentle 2.6px buoyant rise while this word is being sung
            var liftY = (prog > 0.001f && prog < 0.999f) ? -2.6f * MathF.Sin(prog * MathF.PI) : 0f;
            for (var r = 0; r < regions.Length; r++)
            {
                var rb = regions[r].LayoutBounds;
                var rx = x + (float)rb.Left;
                var ry = y + (float)rb.Top;
                var rw = MathF.Max(1f, (float)rb.Width);
                var rh = MathF.Max(1f, (float)rb.Height);
                var clip = new Rect(rx - 2f, ry + liftY - 6f, rw + 4f, rh + 12f);
                using (ds.CreateLayer(1.0f, clip))
                {
                    if (prog >= 0.999f)
                    {
                        ds.DrawTextLayout(layout, x, y + liftY, sungBrush);
                    }
                    else if (prog <= 0.001f)
                    {
                        ds.DrawTextLayout(layout, x, y, unsungBrush);
                    }
                    else
                    {
                        using var sweep = CreateLuminousSweepBrush(sender, rx, rx + rw, sung, edge, unsung, prog);
                        ds.DrawTextLayout(layout, x, y + liftY, sweep);
                    }
                }
            }
        }
        // Draw any trailing translation lines (e.g. after '\n') that are not part of timed word segments
        if (cursor < text.Length)
        {
            var tailRegions = layout.GetCharacterRegions(cursor, text.Length - cursor);
            var tailColor = Color.FromArgb((byte)Math.Clamp((int)(sung.A * 0.78), 120, 255), sung.R, sung.G, sung.B);
            using var tailBrush = new CanvasSolidColorBrush(sender, tailColor);
            for (var r = 0; r < tailRegions.Length; r++)
            {
                var rb = tailRegions[r].LayoutBounds;
                var rx = x + (float)rb.Left;
                var ry = y + (float)rb.Top;
                var rw = MathF.Max(1f, (float)rb.Width);
                var rh = MathF.Max(1f, (float)rb.Height);
                var clip = new Rect(rx - 2f, ry - 4f, rw + 4f, rh + 8f);
                using (ds.CreateLayer(1.0f, clip))
                {
                    ds.DrawTextLayout(layout, x, y, tailBrush);
                }
            }
        }
        return true;
    }

    private static CanvasLinearGradientBrush CreateLuminousSweepBrush(
        ICanvasResourceCreator creator,
        float startX,
        float endX,
        Color sung,
        Color sweepEdge,
        Color unsung,
        float progress)
    {
        const float feather = 0.085f;
        progress = Math.Clamp(progress, 0f, 1f);
        var center = progress * (1f + feather * 2f) - feather;
        var lead = Math.Clamp(center - feather, 0f, 1f);
        var mid = Math.Clamp(center, 0f, 1f);
        var trail = Math.Clamp(center + feather, 0f, 1f);

        var stops = new[]
        {
            new CanvasGradientStop { Position = 0f, Color = sung },
            new CanvasGradientStop { Position = lead, Color = sung },
            new CanvasGradientStop { Position = mid, Color = sweepEdge },
            new CanvasGradientStop { Position = trail, Color = unsung },
            new CanvasGradientStop { Position = 1f, Color = unsung },
        };
        return new CanvasLinearGradientBrush(creator, stops)
        {
            StartPoint = new Vector2(startX, 0f),
            EndPoint = new Vector2(endX, 0f),
        };
    }

    private void DrawNormalDepthLine(
        CanvasControl sender,
        CanvasDrawingSession ds,
        CanvasTextLayout layout,
        float x,
        float y,
        float opacity,
        float blurAmount)
    {
        var color = ApplyAlpha(_palette.NormalLyricColor, opacity);
        if (blurAmount <= 0.28f)
        {
            using var brush = new CanvasSolidColorBrush(sender, color);
            ds.DrawTextLayout(layout, x, y, brush);
            return;
        }

        // True GPU-accelerated Gaussian depth-of-field blur per line
        using var cl = new CanvasCommandList(sender);
        using (var clDs = cl.CreateDrawingSession())
        {
            clDs.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
            using var brush = new CanvasSolidColorBrush(sender, color);
            clDs.DrawTextLayout(layout, x, y, brush);
        }
        using var blur = new GaussianBlurEffect
        {
            Source = cl,
            BlurAmount = blurAmount,
            BorderMode = EffectBorderMode.Soft,
            Optimization = EffectOptimization.Speed,
        };
        ds.DrawImage(blur);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this).Position;
        var hit = HitTestLine((float)pt.Y);
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            WakeAnimation();
        }
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        var pt = e.GetPosition(this);
        var hit = HitTestLine((float)pt.Y);
        if (hit >= 0 && hit < _lines.Count && _lines[hit].At >= 0)
        {
            var wasManual = _manualScrolling;
            _manualScrolling = false;
            _manualScrollOffset = 0f;
            if (wasManual)
            {
                UpdateTargets(snapImmediate: false, staggerUnitMs: 0.0);
                WakeAnimation();
            }
            SeekRequested?.Invoke(_lines[hit].At);
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_lines.Count == 0) return;
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta == 0) return;
        e.Handled = true;

        _manualScrolling = true;
        _manualScrollTicks = Stopwatch.GetTimestamp();
        _manualScrollOffset += delta * 0.55f;

        var totalHeight = _lines[^1].BaseY + _lines[^1].Height;
        var activeIdx = Math.Clamp(_activeIndex < 0 ? 0 : _activeIndex, 0, _lines.Count - 1);
        var activeBaseY = _lines[activeIdx].BaseY;
        var maxUp = activeBaseY + 80f;
        var maxDown = -(totalHeight - activeBaseY + 80f);
        _manualScrollOffset = Math.Clamp(_manualScrollOffset, maxDown, maxUp);

        UpdateTargets(snapImmediate: false, staggerUnitMs: 0.0);
        WakeAnimation();
    }

    private int HitTestLine(float y)
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            var top = line.CurrentY + line.FloatY - 6f;
            var bottom = top + line.Height + 12f;
            if (y >= top && y <= bottom) return i;
        }
        return -1;
    }

    private static Color ApplyAlpha(Color c, float factor) => Color.FromArgb(
        (byte)Math.Clamp(Math.Round(c.A * factor), 0, 255),
        c.R, c.G, c.B);

    private void DisposeLayouts()
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            _lines[i].Layout?.Dispose();
            _lines[i].Layout = null;
            _lines[i].ActiveLayout?.Dispose();
            _lines[i].ActiveLayout = null;
        }
        _layoutsDirty = true;
    }

    private static string ResolvePreferredFontFamily()
    {
        try
        {
            using var collection = new System.Drawing.Text.InstalledFontCollection();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in collection.Families) names.Add(f.Name);
            foreach (var candidate in new[]
                     {
                         "HarmonyOS Sans SC",
                         "PingFang SC",
                         "MiSans",
                         "Alibaba PuHuiTi 3.0",
                         "Noto Sans SC",
                         "Source Han Sans SC",
                         "Microsoft YaHei UI",
                     })
            {
                if (names.Contains(candidate)) return candidate;
            }
        }
        catch { }
        return "Microsoft YaHei UI";
    }
}
