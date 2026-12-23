using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AuroraWinUI.Features.Library;

/// <summary>Shared album/artist artwork card used by Home and collection grids.</summary>
public sealed partial class AlbumCard : UserControl
{
    public event EventHandler? Invoked;

    public AlbumCard()
    {
        InitializeComponent();
    }

    private double _cardWidth = 156;

    public double CardWidth
    {
        get => _cardWidth;
        set => SetCardSize(value);
    }

    public void SetCardSize(double coverSize)
    {
        var clamped = Math.Clamp(Math.Floor(coverSize), 120, 260);
        if (Math.Abs(clamped - _cardWidth) < 0.5) return;
        _cardWidth = clamped;
        CardStack.Width = clamped;
        Cover.Width = clamped;
        Cover.Height = clamped;
        TitleText.MaxWidth = clamped;
        SubtitleText.MaxWidth = clamped;
    }

    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value;
    }

    public string Subtitle
    {
        get => SubtitleText.Text;
        set => SubtitleText.Text = value;
    }

    public double ArtworkCornerRadius
    {
        get => Cover.CoverCornerRadius;
        set => Cover.CoverCornerRadius = value;
    }

    public ImageSource? Source
    {
        get => Cover.Source;
        set => Cover.Source = value;
    }

    private void Root_Click(object sender, RoutedEventArgs e) => Invoked?.Invoke(this, EventArgs.Empty);
}
