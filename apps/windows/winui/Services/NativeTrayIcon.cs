using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Aurora.WinUI.Services;

/// <summary>
/// Single notification-area icon backed by WinForms NotifyIcon.
/// Loads the real multi-resolution aurora.ico, opens/restores the main window on left click,
/// emits ContextMenuRequested(screenX, screenY) on right click for the modern WinUI 3 TrayMenuWindow,
/// and removes itself deterministically on Dispose.
/// </summary>
public sealed class NativeTrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private Icon? _ownedIcon;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action<int, int>? ContextMenuRequested;

    public NativeTrayIcon()
    {
        var icon = LoadApplicationIcon(out _ownedIcon);
        _icon = new NotifyIcon
        {
            Icon = icon,
            Text = "Aurora Music",
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (_disposed) return;
            if (e.Button == MouseButtons.Left)
            {
                ShowRequested?.Invoke();
            }
        };
        _icon.MouseUp += (_, e) =>
        {
            if (_disposed) return;
            if (e.Button == MouseButtons.Right)
            {
                var pt = Cursor.Position;
                ContextMenuRequested?.Invoke(pt.X, pt.Y);
            }
        };
        _icon.DoubleClick += (_, _) =>
        {
            if (!_disposed) ShowRequested?.Invoke();
        };
    }

    public void UpdateTooltip(string? trackTitle)
    {
        if (_disposed) return;
        try
        {
            var text = string.IsNullOrWhiteSpace(trackTitle)
                ? "Aurora Music"
                : $"Aurora Music - {trackTitle.Trim()}";
            // WinForms NotifyIcon.Text enforces a 63-character limit on older shells; truncate safely.
            if (text.Length > 63) text = text[..60] + "...";
            if (!string.Equals(_icon.Text, text, StringComparison.Ordinal))
            {
                _icon.Text = text;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Diag("NativeTrayIcon.UpdateTooltip", $"Skipped tooltip update: {ex.Message}");
        }
    }

    public static string? ResolveIconPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "Assets", "aurora.ico"),
            Path.Combine(baseDir, "aurora.ico"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "aurora.ico")),
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static Icon LoadApplicationIcon(out Icon? ownedIcon)
    {
        ownedIcon = null;
        var icoPath = ResolveIconPath();
        if (!string.IsNullOrWhiteSpace(icoPath))
        {
            try
            {
                ownedIcon = new Icon(icoPath, SystemInformation.SmallIconSize);
                return ownedIcon;
            }
            catch (Exception ex)
            {
                AppLogger.Diag("NativeTrayIcon.LoadApplicationIcon", $"SmallIcon load fallback: {ex.Message}");
                try
                {
                    ownedIcon = new Icon(icoPath);
                    return ownedIcon;
                }
                catch (Exception ex2)
                {
                    AppLogger.Diag("NativeTrayIcon.LoadApplicationIcon", $"Full icon load fallback: {ex2.Message}");
                    ownedIcon = null;
                }
            }
        }

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe))
        {
            try
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted is not null)
                {
                    ownedIcon = extracted;
                    return extracted;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Diag("NativeTrayIcon.LoadApplicationIcon", $"Associated icon extract fallback: {ex.Message}");
            }
        }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ShowRequested = null;
        ContextMenuRequested = null;
        try
        {
            _icon.Visible = false;
            _icon.Icon = null;
            _icon.Dispose();
        }
        catch (Exception ex)
        {
            AppLogger.Diag("NativeTrayIcon.Dispose", $"NotifyIcon dispose warning: {ex.Message}");
        }
        try { _ownedIcon?.Dispose(); }
        catch (Exception ex)
        {
            AppLogger.Diag("NativeTrayIcon.Dispose", $"OwnedIcon dispose warning: {ex.Message}");
        }
        _ownedIcon = null;
    }
}
