using System;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Optional Win2D blur for the custom background. The sharp image stays in the XAML Image for
/// radius 0; for a positive radius the image is drawn through a composition effect brush.
/// </summary>
public sealed partial class MainWindow
{
    private SpriteVisual? _settingsGlass;

    private void SettingsBlur_Loaded(object sender, RoutedEventArgs args)
    {
        if (_settingsGlass != null) return;
        var host = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(SettingsBlur);
        var compositor = host.Compositor;
        try
        {
            using var factory = compositor.CreateEffectFactory(new GaussianBlurEffect
            {
                BlurAmount = 24f,
                BorderMode = EffectBorderMode.Hard,
                Source = new CompositionEffectSourceParameter("backdrop"),
            });
            var brush = factory.CreateBrush();
            brush.SetSourceParameter("backdrop", compositor.CreateBackdropBrush());
            _settingsGlass = compositor.CreateSpriteVisual();
            _settingsGlass.RelativeSizeAdjustment = Vector2.One;
            _settingsGlass.Brush = brush;
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(SettingsBlur, _settingsGlass);
        }
        catch (Exception)
        {
            // The XAML tint remains available when composition effects are unavailable.
            SettingsBlur_Unloaded(sender, args);
        }
    }

    private void SettingsBlur_Unloaded(object sender, RoutedEventArgs args)
    {
        if (_settingsGlass == null) return;
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(SettingsBlur, null);
        _settingsGlass.Brush?.Dispose();
        _settingsGlass.Dispose();
        _settingsGlass = null;
    }
    private SpriteVisual? _backdropBlurVisual;
    private CompositionEffectBrush? _backdropBlurBrush;
    private string _backdropBlurUri = "";
    private float _backdropBlurRadius;
    private BitmapImage? _backdropBitmap;

    /// <summary>
    /// Maps UI slider value (0..48) to a gentle perceptual Gaussian sigma (0..28 DIPs):
    /// 1 -> ~0.07 (barely softened), 6 -> ~1.1, 12 -> ~3.3, 24 -> ~9.6, 48 -> 28.0.
    /// </summary>
    private static float MapBlurSigma(float sliderValue)
    {
        var clamped = Math.Clamp(sliderValue, 0f, 48f);
        if (clamped <= 0.01f) return 0f;
        var t = clamped / 48.0;
        return (float)(Math.Pow(t, 1.55) * 28.0);
    }

    private void ApplyBackdropBlur()
    {
        var backdropActive = _hasCustomBackground || ShouldShowGlobalCoverBackdrop();
        if (!backdropActive || _backdropBitmap is null || _backdropBlurRadius <= 0.01f)
        {
            ClearBackdropBlur();
            if (backdropActive && BackdropImage.Source is null && _backdropBitmap is not null)
            {
                BackdropImage.Source = _backdropBitmap;
            }
            return;
        }

        // Always keep the decoded BitmapImage visible on BackdropImage; blur it smoothly via
        // a CompositionBackdropBrush on BackdropScrim so it works for all paths (including
        // non-ASCII folders and HTTPS URLs) with zero reload flicker.
        if (BackdropImage.Source is null)
        {
            BackdropImage.Source = _backdropBitmap;
        }

        var sigma = MapBlurSigma(_backdropBlurRadius);
        try
        {
            if (_backdropBlurVisual is not null && _backdropBlurBrush is not null)
            {
                _backdropBlurBrush.Properties.InsertScalar("Blur.BlurAmount", sigma);
                return;
            }

            var compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                .GetElementVisual(BackdropScrim).Compositor;
            var effect = new GaussianBlurEffect
            {
                Name = "Blur",
                BlurAmount = sigma,
                BorderMode = EffectBorderMode.Hard,
                Optimization = EffectOptimization.Quality,
                Source = new CompositionEffectSourceParameter("backdrop"),
            };
            using var factory = compositor.CreateEffectFactory(effect, new[] { "Blur.BlurAmount" });
            _backdropBlurBrush = factory.CreateBrush();
            _backdropBlurBrush.SetSourceParameter("backdrop", compositor.CreateBackdropBrush());

            _backdropBlurVisual = compositor.CreateSpriteVisual();
            _backdropBlurVisual.RelativeSizeAdjustment = Vector2.One;
            _backdropBlurVisual.Brush = _backdropBlurBrush;
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview
                .SetElementChildVisual(BackdropScrim, _backdropBlurVisual);
        }
        catch
        {
            ClearBackdropBlur();
        }
    }

    private void UpdateBackdropBlurSize()
    {
        // _backdropBlurVisual uses RelativeSizeAdjustment = Vector2.One, so it resizes automatically.
    }

    private void ClearBackdropBlur()
    {
        try
        {
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(BackdropScrim, null);
        }
        catch
        {
            // The composition tree may already be detached.
        }
        _backdropBlurVisual?.Dispose();
        _backdropBlurVisual = null;
        _backdropBlurBrush?.Dispose();
        _backdropBlurBrush = null;
    }
}
