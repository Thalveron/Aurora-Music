using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Home;

/// <summary>
/// Data-bound view model for a single Home grid card.
/// Bound to a fixed ObservableCollection so Home updates in place without clearing or
/// tearing down GridView UIElement trees.
/// </summary>
public sealed class HomeCardItem : INotifyPropertyChanged
{
    private string _title = "";
    private string _subtitle = "";
    private ImageSource? _cover;
    private double _cardWidth = 156;

    public string CardId { get; set; } = "";
    public bool IsOnline { get; set; }
    public string RawAlbum { get; set; } = "";
    public string Artist { get; set; } = "";
    public IReadOnlyList<string> TrackKeys { get; set; } = Array.Empty<string>();
    public TrackDto? CoverTrack { get; set; }
    public PluginTrackDto? OnlineTrack { get; set; }
    public string CoverIdentity { get; set; } = "";
    public string RemoteCoverUrl { get; set; } = "";
    public bool CoverLoading { get; set; }
    public long CoverFailedTicks { get; set; }

    public string Title
    {
        get => _title;
        set
        {
            if (string.Equals(_title, value, StringComparison.Ordinal)) return;
            _title = value;
            OnPropertyChanged();
        }
    }

    public string Subtitle
    {
        get => _subtitle;
        set
        {
            if (string.Equals(_subtitle, value, StringComparison.Ordinal)) return;
            _subtitle = value;
            OnPropertyChanged();
        }
    }

    public ImageSource? Cover
    {
        get => _cover;
        set
        {
            if (ReferenceEquals(_cover, value)) return;
            _cover = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PlaceholderVisibility));
        }
    }

    public double CardWidth
    {
        get => _cardWidth;
        set
        {
            if (Math.Abs(_cardWidth - value) < 0.5) return;
            _cardWidth = value;
            OnPropertyChanged();
        }
    }

    public Visibility PlaceholderVisibility => _cover is null ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
