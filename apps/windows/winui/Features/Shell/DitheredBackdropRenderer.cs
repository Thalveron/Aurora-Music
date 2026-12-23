using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Renders a banding-free ambient backdrop in float32 using a gentle vertical base gradient
/// plus soft multi-point radial ambient glows (replacing 8-bit diagonal LinearGradientBrush),
/// then applies Interleaved Gradient Noise triangular-PDF (+/-1 LSB) dithering before 8-bit
/// BGRA quantization. Eliminates diagonal color banding on dark and low-saturation palettes.
/// </summary>
public sealed class DitheredBackdropRenderer
{
    private const int FixedWidth = 512;
    private const int FixedHeight = 288;

    private WriteableBitmap? _bitmap;
    private byte[]? _buffer;

    public WriteableBitmap Render(
        Color topColor,
        Color midColor,
        Color bottomColor,
        Color orbPrimary,
        Color orbSecondary,
        bool showOrbs,
        bool darkBottomScrim,
        float orbAX = 0.18f,
        float orbAY = 0.18f,
        float orbBX = 0.82f,
        float orbBY = 0.84f,
        int width = FixedWidth,
        int height = FixedHeight)
    {
        // Always reuse one single fixed-size WriteableBitmap (512x288) so rapid track switches
        // never reallocate WinRT WriteableBitmap surfaces or churn D3D textures.
        if (_bitmap is null || _buffer is null)
        {
            _bitmap = new WriteableBitmap(FixedWidth, FixedHeight);
            _buffer = new byte[FixedWidth * FixedHeight * 4];
        }

        var buf = _buffer;
        FillDitheredBuffer(
            buf, FixedWidth, FixedHeight,
            topColor, midColor, bottomColor,
            orbPrimary, orbSecondary,
            showOrbs, darkBottomScrim,
            orbAX, orbAY, orbBX, orbBY);

        using var stream = _bitmap.PixelBuffer.AsStream();
        stream.Position = 0;
        stream.Write(buf, 0, buf.Length);
        _bitmap.Invalidate();
        return _bitmap;
    }

    /// <summary>
    /// Pure float32 ambient field + Interleaved Gradient Noise TPDF dithering into BGRA8.
    /// </summary>
    public static void FillDitheredBuffer(
        byte[] bgra,
        int width,
        int height,
        Color topColor,
        Color midColor,
        Color bottomColor,
        Color orbPrimary,
        Color orbSecondary,
        bool showOrbs,
        bool darkBottomScrim,
        float orbAX = 0.18f,
        float orbAY = 0.18f,
        float orbBX = 0.82f,
        float orbBY = 0.84f)
    {
        float tR = topColor.R, tG = topColor.G, tB = topColor.B;
        float mR = midColor.R, mG = midColor.G, mB = midColor.B;
        float bR = bottomColor.R, bG = bottomColor.G, bB = bottomColor.B;

        float o1R = orbPrimary.R, o1G = orbPrimary.G, o1B = orbPrimary.B;
        float o1A = showOrbs ? (orbPrimary.A / 255f) * 0.88f : 0f;

        float o2R = orbSecondary.R, o2G = orbSecondary.G, o2B = orbSecondary.B;
        float o2A = showOrbs ? (orbSecondary.A / 255f) * 0.82f : 0f;

        float aspect = (float)width / Math.Max(1, height);
        float invW = 1f / Math.Max(1, width - 1);
        float invH = 1f / Math.Max(1, height - 1);

        // Soft large-radius radial glow falloff constants (smooth Gaussian-like decay, zero hard rings)
        const float invRadA2 = 1f / (0.78f * 0.78f);
        const float invRadB2 = 1f / (0.74f * 0.74f);

        // Single-threaded scanline loop: 512x288 takes ~1.2ms and never stalls the UI thread
        // waiting on ThreadPool contention during rapid cover/palette transitions.
        for (int y = 0; y < height; y++)
        {
            float v = y * invH;
            // Gentle vertical 3-stop smoothstep interpolation (no diagonal 45-degree linear axis)
            float baseR, baseG, baseB;
            if (v <= 0.52f)
            {
                float s = v / 0.52f;
                s = s * s * (3f - 2f * s);
                baseR = tR + (mR - tR) * s;
                baseG = tG + (mG - tG) * s;
                baseB = tB + (mB - tB) * s;
            }
            else
            {
                float s = (v - 0.52f) / 0.48f;
                s = s * s * (3f - 2f * s);
                baseR = mR + (bR - mR) * s;
                baseG = mG + (bG - mG) * s;
                baseB = mB + (bB - mB) * s;
            }

            // Optional subtle bottom depth scrim baked in float32 (zero 8-bit scrim banding)
            float scrimAlpha = 0f;
            if (darkBottomScrim && v > 0.55f)
            {
                float sv = (v - 0.55f) / 0.45f;
                scrimAlpha = sv * sv * 0.15f;
            }

            float dyA = v - orbAY;
            float dyA2 = dyA * dyA;
            float dyB = v - orbBY;
            float dyB2 = dyB * dyB;

            int rowOffset = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                float u = x * invW;
                float r = baseR;
                float g = baseG;
                float b = baseB;

                if (o1A > 0.001f)
                {
                    float dxA = (u - orbAX) * aspect * 0.65f;
                    float d2 = (dxA * dxA + dyA2) * invRadA2;
                    if (d2 < 4.5f)
                    {
                        float w = o1A * MathF.Exp(-d2 * 1.45f);
                        r += (o1R - r) * w;
                        g += (o1G - g) * w;
                        b += (o1B - b) * w;
                    }
                }

                if (o2A > 0.001f)
                {
                    float dxB = (u - orbBX) * aspect * 0.65f;
                    float d2 = (dxB * dxB + dyB2) * invRadB2;
                    if (d2 < 4.5f)
                    {
                        float w = o2A * MathF.Exp(-d2 * 1.45f);
                        r += (o2R - r) * w;
                        g += (o2G - g) * w;
                        b += (o2B - b) * w;
                    }
                }

                if (scrimAlpha > 0.0001f)
                {
                    float invS = 1f - scrimAlpha;
                    r = r * invS + 5f * scrimAlpha;
                    g = g * invS + 8f * scrimAlpha;
                    b = b * invS + 16f * scrimAlpha;
                }

                // Triangular-PDF Interleaved Gradient Noise dithering (+/- 1.0 LSB)
                // Completely breaks 8-bit color banding without visible grain or directional stripes.
                float n1 = Ign(x, y);
                float n2 = Ign(x + 17, y + 31);
                float dither = n1 + n2 - 1.0f;

                int idx = rowOffset + (x << 2);
                bgra[idx] = ClampByte(b + dither);
                bgra[idx + 1] = ClampByte(g + dither);
                bgra[idx + 2] = ClampByte(r + dither);
                bgra[idx + 3] = 255;
            }
        }
    }

    private static float Ign(int x, int y)
    {
        float v = 0.06711056f * x + 0.00583715f * y;
        v -= MathF.Floor(v);
        v *= 52.9829189f;
        return v - MathF.Floor(v);
    }

    private static byte ClampByte(float value)
    {
        int iv = (int)MathF.Floor(value + 0.5f);
        if (iv <= 0) return 0;
        if (iv >= 255) return 255;
        return (byte)iv;
    }
}
