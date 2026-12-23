using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using AuroraWinUI.Core;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>
/// Computes smooth karaoke sweep progress (word-timed when available, phrase-interpolated otherwise)
/// and updates a reusable feathered LinearGradientBrush for QQ-Music-style left-to-right lighting.
/// </summary>
public static class LyricSweepHelper
{
    public const double FeatherHalfWidth = 0.055;

    public static double ComputeLineProgress(IReadOnlyList<CueDto> cues, int index, double positionMs, long trackLengthMs)
    {
        if (index < 0 || index >= cues.Count) return 0.0;
        var cue = cues[index];
        if (cue.At < 0) return 1.0;

        var lineStart = (double)cue.At;
        double lineEnd;
        if (index + 1 < cues.Count && cues[index + 1].At > cue.At)
        {
            lineEnd = cues[index + 1].At;
        }
        else if (trackLengthMs > cue.At)
        {
            lineEnd = Math.Min(trackLengthMs, cue.At + 6000.0);
        }
        else
        {
            lineEnd = cue.At + 4200.0;
        }

        // Word-level timestamps (enhanced LRC): compute exact character-weighted sweep progress.
        if (cue.Words.Count > 0)
        {
            var totalChars = 0;
            for (var i = 0; i < cue.Words.Count; i++)
            {
                totalChars += Math.Max(1, cue.Words[i].Text.Length);
            }
            if (totalChars > 0)
            {
                double completedChars = 0;
                for (var i = 0; i < cue.Words.Count; i++)
                {
                    var w = cue.Words[i];
                    var wLen = Math.Max(1, w.Text.Length);
                    var wStart = (double)w.At;
                    var wEnd = i + 1 < cue.Words.Count && cue.Words[i + 1].At > w.At
                        ? (double)cue.Words[i + 1].At
                        : Math.Max(wStart + 260.0, Math.Min(lineEnd, wStart + 900.0));
                    if (positionMs >= wEnd)
                    {
                        completedChars += wLen;
                    }
                    else if (positionMs > wStart)
                    {
                        var frac = Math.Clamp((positionMs - wStart) / Math.Max(60.0, wEnd - wStart), 0.0, 1.0);
                        completedChars += wLen * frac;
                        break;
                    }
                    else
                    {
                        break;
                    }
                }
                return Math.Clamp(completedChars / totalChars, 0.0, 1.0);
            }
        }

        // Standard line-by-line LRC: strictly follow real playback interval (nextLine.Start - currentLine.Start).
        // Only cap genuine long instrumental breaks (> 10s) so short lines don't crawl for 20+ seconds.
        var rawDuration = Math.Max(400.0, lineEnd - lineStart);
        double effectiveDuration;
        if (rawDuration > 10000.0)
        {
            var spokenChars = 0;
            for (var i = 0; i < cue.Text.Length; i++)
            {
                if (!char.IsWhiteSpace(cue.Text[i])) spokenChars++;
            }
            effectiveDuration = Math.Clamp(Math.Max(1, spokenChars) * 480.0, 4500.0, 9500.0);
        }
        else
        {
            effectiveDuration = rawDuration;
        }
        return Math.Clamp((positionMs - lineStart) / Math.Max(400.0, effectiveDuration), 0.0, 1.0);
    }

    public static LinearGradientBrush CreateSweepBrush(Color sungColor, Color unsungColor, double progress)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = sungColor });
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = sungColor });
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = unsungColor });
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = unsungColor });
        UpdateSweepBrush(brush, sungColor, unsungColor, progress);
        return brush;
    }

    public static void UpdateSweepBrush(LinearGradientBrush brush, Color sungColor, Color unsungColor, double progress)
    {
        if (brush.GradientStops.Count < 4) return;
        progress = Math.Clamp(progress, 0.0, 1.0);
        // Sweep from slightly before 0 to slightly past 1 so 0% is fully unsung and 100% is fully lit.
        var center = progress * (1.0 + FeatherHalfWidth * 2.0) - FeatherHalfWidth;
        var lead = Math.Clamp(center - FeatherHalfWidth, 0.0, 1.0);
        var trail = Math.Clamp(center + FeatherHalfWidth, 0.0, 1.0);

        brush.GradientStops[0].Color = sungColor;
        brush.GradientStops[0].Offset = 0.0;
        brush.GradientStops[1].Color = sungColor;
        brush.GradientStops[1].Offset = lead;
        brush.GradientStops[2].Color = unsungColor;
        brush.GradientStops[2].Offset = trail;
        brush.GradientStops[3].Color = unsungColor;
        brush.GradientStops[3].Offset = 1.0;
    }
}
