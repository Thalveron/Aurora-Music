using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

public sealed partial class MainWindow
{
    private bool _settingsPlaybackLoading;

    private void RefreshCurrentSettingsPage()
    {
        SettingsTitle.Text = T("设置", "Settings");
        try
        {
            switch (_settingsTab)
            {
                case "general": BuildGeneralSettings(); break;
                case "servers": BuildServerSettingsPage(); break;
                case "audio": BuildAudioSettingsPage(); break;
                case "appearance": BuildAppearanceSettingsPage(); break;
                case "lyrics": BuildLyricsSettingsPage(); break;
                case "shortcuts": BuildShortcutSettingsPage(); break;
                case "about": BuildAboutSettingsPage(); break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsLoad.RefreshCurrentSettingsPage", $"Settings {_settingsTab} failed", ex);
            SettingsTitle.Text = T("设置加载失败", "Settings failed to load") + " · " + ex.Message;
        }
    }

    private async Task EnsureSettingsPlaybackAsync()
    {
        if (_settingsPlaybackLoading) { RefreshCurrentSettingsPage(); return; }
        if (_backend is null) { RefreshCurrentSettingsPage(); return; }
        if (_playbackSettings is not null)
        {
            if (SettingsPanel.Visibility != Visibility.Visible) return;
            RefreshCurrentSettingsPage();
            return;
        }
        _settingsPlaybackLoading = true;
        try
        {
            await _settingsStore.LoadAsync(force: true, SettingsChangeKind.All);
            try
            {
                _audioDevices ??= await _backend.RequestAudioDevicesAsync();
            }
            catch (Exception devEx)
            {
                AppLogger.Warn("SettingsLoad.EnsureSettingsPlaybackAsync", $"Optional audio device enumeration failed: {devEx.Message}");
            }
            if (SettingsPanel.Visibility != Visibility.Visible) return;
            RefreshCurrentSettingsPage();
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsLoad.EnsureSettingsPlaybackAsync", "Settings load failed", ex);
            SettingsTitle.Text = T("设置加载失败，请重新打开设置", "Unable to load settings. Reopen to retry.");
        }
        finally
        {
            _settingsPlaybackLoading = false;
        }
    }
}
