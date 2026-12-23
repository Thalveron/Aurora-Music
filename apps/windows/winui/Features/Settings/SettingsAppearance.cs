using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Compact appearance settings: standard selectors, complete colour presets/picker,
/// responsive background management and one reset row. No decorative app previews.
/// </summary>
public sealed partial class MainWindow
{
    private void BuildAppearanceSettingsPage()
    {
        _buildingExtraSettings = true;
        try
        {
            BuildAppearanceThemeRows();
            BuildAppearanceFamilyRows();
            BuildAppearanceColorRows();
            BuildAppearanceBackgroundRows();
            BuildAppearanceLayoutRows();
        }
        finally
        {
            _buildingExtraSettings = false;
        }
    }

    private static Border AppearanceLine(UIElement content)
    {
        var host = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 5, 10, 5),
            Child = content,
        };
        SettingsRow.ApplyHover(host, brush => host.Background = brush);
        return host;
    }

    private Border AppearanceSettingRow(string title, FrameworkElement control, string? description = null)
    {
        var grid = new Grid
        {
            ColumnSpacing = 16,
            MinHeight = string.IsNullOrWhiteSpace(description) ? 44 : 54,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            info.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
        }
        grid.Children.Add(info);
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        AdaptSettingsControl(grid, info, control, control is ComboBox ? 335 : 430);
        return AppearanceLine(grid);
    }

    private ComboBox AppearanceCombo((string Value, string Label)[] options, string selected,
        Func<string, Task?> changed)
    {
        var combo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox
        {
            Style = (Style)Application.Current.Resources["SettingsComboStyle"],
            Width = 220,
            MinHeight = 34,
        });
        for (var i = 0; i < options.Length; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[i].Label, Tag = options[i].Value });
            if (options[i].Value == selected) combo.SelectedIndex = i;
        }
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        combo.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string value)
            {
                await ThemedDialogs.RunSafeAsync(() => changed(value) ?? Task.CompletedTask, "SettingsAppearance.Combo");
            }
        };
        return combo;
    }

    private void BuildAppearanceThemeRows()
    {
        _appearanceThemeRows.Children.Clear();
        var options = new[]
        {
            ("SYSTEM", T("跟随系统", "System")),
            ("DARK", T("深色", "Dark")),
            ("LIGHT", T("浅色", "Light")),
            ("LIGHT_BLUE", T("浅蓝色", "Light blue")),
            ("LIGHT_PINK", T("浅粉色", "Light pink")),
        };
        _appearanceThemeRows.Children.Add(AppearanceSettingRow(
            T("主题模式", "Theme mode"),
            AppearanceCombo(options, _appearanceOverride ?? _state.Appearance,
                value => SetAppearanceAsync(value))));
    }

    private void BuildAppearanceFamilyRows()
    {
        _appearanceFamilyRows.Children.Clear();
        var options = new[]
        {
            ("CLASSIC", T("经典主题", "Classic")),
            ("GLASS", T("毛玻璃主题", "Frosted glass")),
        };
        _appearanceFamilyRows.Children.Add(AppearanceSettingRow(
            T("主题风格", "Theme style"),
            AppearanceCombo(options, _familyOverride ?? _state.ThemeFamily,
                value => SetThemeFamilyAsync(value))));
    }

    private void BuildAppearanceColorRows()
    {
        _appearanceColorRows.Children.Clear();
        var accentOptions = new (string Value, string Zh, string En, Color Color)[]
        {
            ("SAKURA", "樱花粉", "Sakura", Color.FromArgb(255, 0xF2, 0x8F, 0xB8)),
            ("OCEAN", "深海蓝", "Ocean", Color.FromArgb(255, 0x7E, 0xA9, 0xFF)),
            ("VIOLET", "紫罗兰", "Violet", Color.FromArgb(255, 0xA9, 0x8C, 0xFF)),
            ("MINT", "薄荷绿", "Mint", Color.FromArgb(255, 0x5F, 0xD6, 0xB0)),
        };
        var interactionOptions = new (string Value, string Zh, string En, Color Color)[]
        {
            ("PINK", "粉色", "Pink", Color.FromArgb(255, 0xE0, 0x5C, 0x93)),
            ("LIGHT_BLUE", "浅蓝色", "Light blue", Color.FromArgb(255, 0x6E, 0xA8, 0xE8)),
            ("BLUE", "蓝色", "Blue", Color.FromArgb(255, 0x1E, 0x5F, 0xBF)),
            ("PURPLE", "紫色", "Purple", Color.FromArgb(255, 0x7A, 0x4F, 0xD0)),
            ("WHITE", "白色", "White", Colors.White),
        };
        _appearanceColorRows.Children.Add(ColorSettingRow(
            T("强调色", "Accent colour"), accentOptions, _state.Style, _state.AccentColorHex,
            "style", "accentColorHex"));
        _appearanceColorRows.Children.Add(ColorSettingRow(
            T("鼠标悬停颜色", "Hover colour"), interactionOptions, _state.HoverColor, _state.HoverColorHex,
            "hoverColor", "hoverColorHex"));
        _appearanceColorRows.Children.Add(ColorSettingRow(
            T("点击选中颜色", "Selection colour"), interactionOptions, _state.SelectionColor, _state.SelectionColorHex,
            "selectionColor", "selectionColorHex"));
        var reset = ActionButton(T("恢复默认交互颜色", "Reset interaction colours"));
        reset.MinHeight = 32;
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                await _backend.SendAsync("hoverColor", ("value", ""));
                await _backend.SendAsync("selectionColor", ("value", ""));
                await _backend.SendAsync("hoverColorHex", ("value", ""));
                await _backend.SendAsync("selectionColorHex", ("value", ""));
                BuildAppearanceSettingsPage();
            }, "SettingsAppearance.ResetColors");
        };
        _resetPaletteHost.Content = reset;
    }

    private Border ColorSettingRow(string title, (string Value, string Zh, string En, Color Color)[] options,
        string selected, string customHex, string command, string customCommand)
    {
        var custom = ParseHexColor(customHex);
        var activeOption = options.FirstOrDefault(o => o.Value == selected);
        var current = custom ?? (activeOption.Color.A == 0 ? Colors.Transparent : activeOption.Color);
        var currentName = custom is not null
            ? T("自定义", "Custom")
            : activeOption.Zh is { Length: > 0 } zh ? T(zh, activeOption.En) : T("主题默认", "Theme default");
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        var currentLabel = current.A == 0
            ? currentName
            : currentName + " · " + $"#{current.R:X2}{current.G:X2}{current.B:X2}";
        var currentText = new TextBlock
        {
            Text = currentLabel,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        info.Children.Add(currentText);

        var swatches = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var option in options)
        {
            var active = custom is null && string.Equals(selected, option.Value, StringComparison.OrdinalIgnoreCase);
            swatches.Children.Add(ColorSwatch(option.Color, active,
                $"{T(option.Zh, option.En)} · #{option.Color.R:X2}{option.Color.G:X2}{option.Color.B:X2}",
                async () =>
                {
                    if (_backend is null) return;
                    await _backend.SendAsync(command, ("value", option.Value));
                    await _backend.SendAsync(customCommand, ("value", ""));
                }));
        }
        var customButton = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(15),
            Background = custom is null
                ? (Brush)Application.Current.Resources["WindowBackgroundBrush"]
                : new SolidColorBrush(custom.Value),
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
            Content = new FontIcon
            {
                Glyph = "\uE790",
                FontSize = 12,
                Foreground = custom is null
                    ? (Brush)Application.Current.Resources["MutedBrush"]
                    : (Brush)Application.Current.Resources["TextBrush"],
            },
        };
        ToolTipService.SetToolTip(customButton, T("自定义颜色", "Custom colour"));
        customButton.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                var picked = await PickColorAsync(title, custom ?? Colors.Transparent,
                    custom is null ? "" : customHex);
                if (picked is null || _backend is null) return;
                await _backend.SendAsync(customCommand,
                    ("value", $"#{picked.Value.R:X2}{picked.Value.G:X2}{picked.Value.B:X2}"));
            }, "SettingsAppearance.CustomColor");
        };
        swatches.Children.Add(customButton);
        var row = new Grid { ColumnSpacing = 16, MinHeight = 46 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(info);
        Grid.SetColumn(swatches, 1);
        row.Children.Add(swatches);
        AdaptSettingsControl(row, info, swatches, 420);
        return AppearanceLine(row);
    }

    private Border ColorSwatch(Color color, bool selected, string tooltip, Func<Task> click)
    {
        var swatch = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = new SolidColorBrush(color),
            BorderBrush = selected
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(selected ? 2 : 1),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        ToolTipService.SetToolTip(swatch, tooltip);
        var content = new Grid();
        if (selected)
        {
            content.Children.Add(new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 11,
                Foreground = color.R > 210
                    ? new SolidColorBrush(Color.FromArgb(255, 0x20, 0x30, 0x40))
                    : (Brush)Application.Current.Resources["OnAccentBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        swatch.Child = content;
        swatch.Tapped += async (_, _) => await ThemedDialogs.RunSafeAsync(click, "SettingsAppearance.SwatchTap");
        return swatch;
    }

    private async Task<Color?> PickColorAsync(string title, Color initial, string hex)
    {
        var effectiveInitial = initial.A == 0 ? Color.FromArgb(255, 0x7E, 0xA9, 0xFF) : initial;
        var initialHex = !string.IsNullOrWhiteSpace(hex)
            ? hex
            : $"#{effectiveInitial.R:X2}{effectiveInitial.G:X2}{effectiveInitial.B:X2}";
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            Color = effectiveInitial,
            IsColorChannelTextInputVisible = true,
            IsHexInputVisible = true,
            MinWidth = 340,
        };
        var hexBox = new TextBox
        {
            Text = initialHex,
            Header = "#RRGGBB",
            PlaceholderText = "#RRGGBB",
            Width = 180,
            Style = (Style)Application.Current.Resources["SettingsTextInputStyle"],
        };
        var syncing = false;
        picker.ColorChanged += (_, args) =>
        {
            if (syncing) return;
            syncing = true;
            hexBox.Text = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
            syncing = false;
        };
        hexBox.TextChanged += (_, _) =>
        {
            if (syncing) return;
            var parsed = ParseHexColor(hexBox.Text);
            if (parsed is null) return;
            syncing = true;
            picker.Color = parsed.Value;
            syncing = false;
        };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        panel.Children.Add(hexBox);
        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = T("保存", "Save"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
        });
        if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsAppearance.ColorPicker") != ContentDialogResult.Primary) return null;
        return ParseHexColor(hexBox.Text) ?? picker.Color;
    }

    private int _appearanceBgPreviewSeq;

    private void BuildAppearanceBackgroundRows()
    {
        _appearanceBackgroundRows.Children.Clear();
        var path = !string.IsNullOrWhiteSpace(_state.BackgroundFile) ? _state.BackgroundFile : _state.BackgroundUrl;
        var image = new Image
        {
            Stretch = Stretch.UniformToFill,
            Opacity = Math.Clamp(1 - _state.BackgroundDim, 0.05, 1),
            Visibility = Visibility.Collapsed,
        };
        var placeholder = new FontIcon
        {
            Glyph = "\uE91B",
            FontSize = 26,
            Opacity = 0.55,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var preview = new Border
        {
            Width = 240,
            Height = 135,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["FieldBrush"],
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
            Child = placeholder,
        };
        var previewSeq = ++_appearanceBgPreviewSeq;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _ = ThemedDialogs.RunSafeAsync(
                () => LoadAppearanceBackgroundPreviewAsync(preview, image, path, previewSeq),
                "SettingsAppearance.BackgroundPreview");
        }
        var sourceName = string.IsNullOrWhiteSpace(path)
            ? T("主题背景", "Theme background")
            : !path.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(path)
                : Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri.Host : path;
        var source = new TextBlock
        {
            Text = sourceName,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(source, path);
        var left = new StackPanel { Spacing = 6 };
        left.Children.Add(preview);
        left.Children.Add(source);

        var local = ActionButton(T("选择本地图片", "Choose local image"));
        local.Click += ChooseBackground_Click;
        var clear = ActionButton(T("清除背景", "Clear background"));
        clear.Style = (Style)Application.Current.Resources["SettingsDangerButtonStyle"];
        clear.Click += ClearBackground_Click;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(local);
        actions.Children.Add(clear);

        var url = new TextBox
        {
            Text = _state.BackgroundUrl,
            PlaceholderText = "https://…",
            Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["SettingsTextInputStyle"],
        };
        var apply = ActionButton(T("应用", "Apply"));
        apply.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is not null) await _backend.SendAsync("backgroundUrl", ("value", url.Text.Trim()));
            }, "SettingsAppearance.BackgroundUrl");
        };
        var urlRow = new Grid { ColumnSpacing = 8 };
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        urlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(apply, 1);
        urlRow.Children.Add(url);
        urlRow.Children.Add(apply);

        var opacityValue = new TextBlock
        {
            Text = Math.Round((1 - _state.BackgroundDim) * 100) + "%",
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MinWidth = 44,
            TextAlignment = TextAlignment.Right,
        };
        var opacity = new Slider
        {
            Minimum = 0.05,
            Maximum = 1,
            StepFrequency = 0.05,
            Value = Math.Clamp(1 - _state.BackgroundDim, 0.05, 1),
            Width = 220,
        };
        opacity.ValueChanged += async (_, e) =>
        {
            opacityValue.Text = Math.Round(e.NewValue * 100) + "%";
            image.Opacity = e.NewValue;
            if (_buildingExtraSettings || _backend is null) return;
            await ThemedDialogs.RunSafeAsync(
                () => _backend.SendAsync("backgroundDim", ("value", (float)Math.Round(1 - e.NewValue, 2))),
                "SettingsAppearance.BackgroundDim");
        };
        var opacityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        opacityRow.Children.Add(opacity);
        opacityRow.Children.Add(opacityValue);

        var blurValue = new TextBlock
        {
            Text = Math.Round(_state.BackgroundBlur) + " px",
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MinWidth = 44,
            TextAlignment = TextAlignment.Right,
        };
        var blur = new Slider
        {
            Minimum = 0,
            Maximum = 48,
            StepFrequency = 1,
            Value = Math.Clamp(_state.BackgroundBlur, 0, 48),
            Width = 220,
        };
        blur.ValueChanged += async (_, e) =>
        {
            blurValue.Text = Math.Round(e.NewValue) + " px";
            if (_buildingExtraSettings || _backend is null) return;
            var value = (float)Math.Round(e.NewValue, 1);
            _backdropBlurRadius = value;
            ApplyBackdropBlur();
            await ThemedDialogs.RunSafeAsync(
                () => _backend.SendAsync("backgroundBlur", ("value", value)),
                "SettingsAppearance.BackgroundBlur");
        };
        var blurRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        blurRow.Children.Add(blur);
        blurRow.Children.Add(blurValue);

        var right = new StackPanel { Spacing = 6 };
        right.Children.Add(actions);
        right.Children.Add(urlRow);
        right.Children.Add(AppearanceSettingRow(T("背景图片不透明度", "Background image opacity"), opacityRow));
        right.Children.Add(AppearanceSettingRow(T("背景图片模糊", "Background image blur"), blurRow));

        var layout = new Grid { ColumnSpacing = 24, RowSpacing = 8 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(left);
        Grid.SetColumn(right, 1);
        layout.Children.Add(right);
        var compact = false;
        layout.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 740;
            if (narrow == compact) return;
            compact = narrow;
            if (narrow)
            {
                if (layout.RowDefinitions.Count == 0)
                {
                    layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                }
                Grid.SetColumn(right, 0);
                Grid.SetRow(right, 1);
                Grid.SetColumnSpan(right, 2);
                Grid.SetColumnSpan(left, 2);
            }
            else
            {
                Grid.SetColumn(right, 1);
                Grid.SetRow(right, 0);
                Grid.SetColumnSpan(right, 1);
                Grid.SetColumnSpan(left, 1);
            }
        };
        _appearanceBackgroundRows.Children.Add(layout);
    }

    private async Task LoadAppearanceBackgroundPreviewAsync(Border preview, Image image, string path, int seq)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var isRemote = path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                       path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var bitmap = isRemote
            ? await ArtworkLoader.LoadRemoteAsync(path, decodePixelWidth: 320)
            : await ArtworkLoader.LoadAsync(path, decodePixelWidth: 320);
        if (seq != _appearanceBgPreviewSeq || IsCleaningUp || bitmap is null) return;
        image.Source = bitmap;
        image.Visibility = Visibility.Visible;
        preview.Child = image;
    }

    private void BuildAppearanceLayoutRows()
    {
        _appearanceLayoutRows.Children.Clear();
        if (_state.SidebarIconStyle is not "MONOCHROME") _lastColoredIconStyle = _state.SidebarIconStyle;
        var coloredIcons = _state.SidebarIconStyle != "MONOCHROME";
        var colorToggle = new ToggleSwitch
        {
            IsOn = coloredIcons,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        colorToggle.Toggled += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            var target = colorToggle.IsOn
                ? (_lastColoredIconStyle == "MONOCHROME" ? "COLORED" : _lastColoredIconStyle)
                : "MONOCHROME";
            await ThemedDialogs.RunSafeAsync(
                () => _backend.SetSidebarIconStyleAsync(target),
                "SettingsAppearance.SidebarIconStyle");
        };
        _appearanceLayoutRows.Children.Add(AppearanceSettingRow(
            T("彩色图标", "Coloured icons"), colorToggle));
        var scheme = AppearanceCombo(new[]
        {
            ("COLORED", T("彩色图标", "Coloured")),
            ("THEME", T("主题色图标", "Theme accent")),
        }, _state.SidebarIconStyle == "THEME" ? "THEME" : "COLORED", async value =>
        {
            _lastColoredIconStyle = value;
            if (_backend is not null) await _backend.SetSidebarIconStyleAsync(value);
        });
        scheme.IsEnabled = coloredIcons;
        _appearanceLayoutRows.Children.Add(AppearanceSettingRow(
            T("着色方案", "Colour scheme"), scheme));
        var align = _playbackSettings?.TitleAlign ?? "LEFT";
        _appearanceLayoutRows.Children.Add(AppearanceSettingRow(
            T("播放页标题对齐", "Now playing title alignment"),
            AppearanceCombo(new[]
            {
                ("LEFT", T("靠左", "Left")),
                ("CENTER", T("居中", "Center")),
                ("RIGHT", T("靠右", "Right")),
            }, align, async value =>
            {
                await PatchPlaybackAsync("titleAlign", value);
                BuildAppearanceSettingsPage();
            })));
        _appearanceLayoutRows.Children.Add(AppearanceSettingRow(
            T("正在播放页面背景", "Now playing background"),
            AppearanceCombo(new[]
            {
                ("PLAIN", T("纯色", "Solid")),
                ("BLUR", T("封面模糊", "Cover blur")),
                ("ANIMATED", T("动态模糊", "Animated")),
            }, _state.BackgroundMode, value => _backend?.SendAsync("backgroundMode", ("value", value)))));

        var globalCoverToggle = new ToggleSwitch
        {
            IsOn = _playbackSettings?.GlobalCoverBackground ?? true,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        globalCoverToggle.Toggled += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            await ThemedDialogs.RunSafeAsync(
                () => PatchPlaybackAsync("globalCoverBackground", globalCoverToggle.IsOn),
                "SettingsAppearance.GlobalCover");
        };
        _appearanceLayoutRows.Children.Add(AppearanceSettingRow(
            T("全局背景跟随当前播放封面", "Global background follows playing cover"),
            globalCoverToggle,
            T("开启后所有页面共用当前歌曲的动态封面背景与配色；关闭后仅「正在播放」页跟随封面",
                "When enabled, all pages share the playing track's dynamic cover background and palette; when off, only Now Playing follows the cover")));
    }

    private void BuildAppearanceResetRows()
    {
        _appearanceResetRows.Children.Clear();
        var reset = ActionButton(T("恢复默认", "Restore defaults"));
        reset.Style = (Style)Application.Current.Resources["SettingsDangerButtonStyle"];
        reset.MinHeight = 34;
        reset.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
                {
                    Title = T("恢复默认外观？", "Restore default appearance?"),
                    Content = new TextBlock
                    {
                        Text = T("仅恢复主题、颜色、背景及界面布局；不会影响服务器账号、本地曲库、收藏、歌单、网络电台、播放记录、音频引擎或其他设置。",
                            "Only theme, colours, background and interface layout are reset. Server accounts, local library, favourites, playlists, radio, history, audio engine and other settings are untouched."),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12.5,
                    },
                    PrimaryButtonText = T("恢复", "Restore"),
                    CloseButtonText = T("取消", "Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = Root.XamlRoot,
                    RequestedTheme = Root.RequestedTheme,
                });
                if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsAppearance.Reset") != ContentDialogResult.Primary) return;
                await _backend.SendAsync("appearance", ("value", "LIGHT_BLUE"));
                await _backend.SendAsync("themeFamily", ("value", "CLASSIC"));
                await _backend.SendAsync("style", ("value", "SAKURA"));
                await _backend.SendAsync("accentColorHex", ("value", ""));
                await _backend.SendAsync("hoverColor", ("value", "WHITE"));
                await _backend.SendAsync("selectionColor", ("value", "BLUE"));
                await _backend.SendAsync("hoverColorHex", ("value", ""));
                await _backend.SendAsync("selectionColorHex", ("value", ""));
                await _backend.SendAsync("backgroundMode", ("value", "PLAIN"));
                await _backend.SendAsync("backgroundDim", ("value", 0f));
                await _backend.SendAsync("backgroundBlur", ("value", 0f));
                await _backend.SendAsync("sidebarIconStyle", ("value", "COLORED"));
                await PatchPlaybackAsync("titleAlign", "CENTER");
                await PatchPlaybackAsync("globalCoverBackground", true);
                await _backend.SendAsync("clearBackground");
                BuildAppearanceSettingsPage();
            }, "SettingsAppearance.ResetAll");
        };
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = T("恢复默认外观", "Restore default appearance"),
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
        });
        text.Children.Add(new TextBlock
        {
            Text = T("仅恢复主题、颜色、背景及界面布局，不影响其他设置和音乐数据。",
                "Only theme, colours, background and layout are reset; other settings and music data are kept."),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        var grid = new Grid { ColumnSpacing = 16, MinHeight = 58 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);
        Grid.SetColumn(reset, 1);
        grid.Children.Add(reset);
        _appearanceResetRows.Children.Add(AppearanceLine(grid));
    }
}
