using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Compact square playlist card showing a 2x2 collage of up to four album covers,
/// playlist title and subtitle. Shared by "My playlists" and the server playlists tab.
/// </summary>
public sealed class PlaylistMosaicCard : Button
{
    private readonly Image[] _tiles = new Image[4];
    private readonly FontIcon[] _placeholders = new FontIcon[4];
    private readonly Border _mosaicHost;
    private readonly StackPanel _contentStack;
    private readonly TextBlock _titleBlock;
    private readonly TextBlock _subtitleBlock;
    private double _coverSize = 150;
    private readonly Border _selectBadge;
    private readonly FontIcon _selectGlyph;
    private bool _selectionMode;
    private bool _isSelected;

    public bool SelectionMode
    {
        get => _selectionMode;
        set
        {
            _selectionMode = value;
            UpdateSelectionVisual();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            UpdateSelectionVisual();
        }
    }

    private void UpdateSelectionVisual()
    {
        _selectBadge.Visibility = _selectionMode ? Visibility.Visible : Visibility.Collapsed;
        if (_selectionMode && _isSelected)
        {
            var accent = (Brush)Application.Current.Resources["AccentBrush"];
            _selectBadge.Background = accent;
            _selectBadge.BorderBrush = accent;
            _selectGlyph.Visibility = Visibility.Visible;
            _mosaicHost.BorderBrush = accent;
            _mosaicHost.BorderThickness = new Thickness(2);
        }
        else
        {
            _selectBadge.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(165, 20, 24, 32));
            _selectBadge.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(210, 255, 255, 255));
            _selectGlyph.Visibility = Visibility.Collapsed;
            _mosaicHost.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            _mosaicHost.BorderThickness = new Thickness(2);
        }
    }

    public PlaylistMosaicCard(string title, string subtitle, string badgeGlyph = "")
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        BorderThickness = new Thickness(0);
        Padding = new Thickness(4);
        CornerRadius = new CornerRadius(12);
        HorizontalContentAlignment = HorizontalAlignment.Left;
        VerticalContentAlignment = VerticalAlignment.Top;

        _contentStack = new StackPanel { Width = 150, Spacing = 5 };

        _mosaicHost = new Border
        {
            Width = 150,
            Height = 150,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["HoverBrush"],
        };

        var rootGrid = new Grid();
        var grid = new Grid { RowSpacing = 1.5, ColumnSpacing = 1.5 };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < 4; i++)
        {
            var cell = new Border
            {
                Background = (Brush)Application.Current.Resources["HoverBrush"],
            };
            var cellGrid = new Grid();
            var glyph = new FontIcon
            {
                Glyph = "\uE8D6",
                FontSize = 16,
                Foreground = (Brush)Application.Current.Resources["FaintBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var image = new Image { Stretch = Stretch.UniformToFill };
            cellGrid.Children.Add(glyph);
            cellGrid.Children.Add(image);
            cell.Child = cellGrid;
            Grid.SetRow(cell, i / 2);
            Grid.SetColumn(cell, i % 2);
            grid.Children.Add(cell);
            _tiles[i] = image;
            _placeholders[i] = glyph;
        }
        rootGrid.Children.Add(grid);

        if (!string.IsNullOrEmpty(badgeGlyph))
        {
            var badge = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["CardBackgroundBrush"],
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 5, 5),
                Child = new FontIcon
                {
                    Glyph = badgeGlyph,
                    FontSize = 11,
                    Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            rootGrid.Children.Add(badge);
        }

        _selectGlyph = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _selectBadge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 6, 0, 0),
            Visibility = Visibility.Collapsed,
            Child = _selectGlyph,
        };
        rootGrid.Children.Add(_selectBadge);
        UpdateSelectionVisual();

        _mosaicHost.Child = rootGrid;
        _contentStack.Children.Add(_mosaicHost);

        _titleBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? "未命名歌单" : title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        ToolTipService.SetToolTip(_titleBlock, title);
        _contentStack.Children.Add(_titleBlock);

        _subtitleBlock = new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MaxWidth = 150,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        _contentStack.Children.Add(_subtitleBlock);

        Content = _contentStack;
    }

    public void SetCardSize(double coverSize)
    {
        var clamped = Math.Clamp(Math.Floor(coverSize), 112, 240);
        if (Math.Abs(clamped - _coverSize) < 0.5) return;
        _coverSize = clamped;
        _contentStack.Width = clamped;
        _mosaicHost.Width = clamped;
        _mosaicHost.Height = clamped;
        _titleBlock.MaxWidth = clamped;
        _subtitleBlock.MaxWidth = clamped;
    }

    public async Task LoadCoversAsync(CoverCache? covers, IReadOnlyList<string> keys)
    {
        if (covers is null || keys is null || keys.Count == 0) return;
        var count = Math.Min(4, keys.Count);
        for (var i = 0; i < count; i++)
        {
            var slot = i;
            var key = keys[slot];
            if (string.IsNullOrWhiteSpace(key)) continue;
            var image = await covers.GetAsync(key, 128);
            if (image is not null)
            {
                _tiles[slot].Source = image;
                _placeholders[slot].Visibility = Visibility.Collapsed;
            }
        }
    }
}
