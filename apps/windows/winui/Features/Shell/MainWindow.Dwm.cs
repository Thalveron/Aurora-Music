using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Aurora.WinUI.Controls;
using Aurora.WinUI.Registry;
using Aurora.WinUI.Services;
using Aurora.WinUI.Views;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Aurora.WinUI;

public sealed partial class MainWindow
{
    private void CenterOnWorkArea(WindowId windowId)
    {
        var area = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var size = AppWindow.Size;
        AppWindow.Move(new PointInt32(
            work.X + Math.Max(0, (work.Width - size.Width) / 2),
            work.Y + Math.Max(0, (work.Height - size.Height) / 2)));
    }

    private void UpdateTitleBarInset()
    {
        if (IsCleaningUp || _hwnd == IntPtr.Zero) return;
        try
        {
            var scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            var inset = Convert.ToDouble(AppWindow.TitleBar.RightInset);
            // AppWindowTitleBar reports effective pixels; clamp defensively for high DPI.
            if (inset > 400) inset /= scale;
            NativeButtonSpacer.Width = Math.Max(0, inset);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Dwm", "UpdateTitleBarInset skipped", ex);
        }
    }

    /// <summary>
    /// Forces the title bar caption buttons (Minimize / Maximize / Close) and custom title bar buttons
    /// back to their Normal visual state so hiding to tray on Close never leaves the red hover/pressed
    /// highlight stuck when the window is restored or loses/regains focus.
    /// </summary>
    private void ResetTitleBarButtonStates(bool onlyIfCursorOutsideCaption = false)
    {
        if (IsCleaningUp || _hwnd == IntPtr.Zero) return;
        try
        {
            if (onlyIfCursorOutsideCaption && GetCursorPos(out var pt) && GetWindowRect(_hwnd, out var rect))
            {
                var scale = GetDpiForWindow(_hwnd) / 96.0;
                var captionHeightPx = (int)Math.Ceiling(40 * scale);
                var rightInset = Math.Max(138.0, NativeButtonSpacer.Width);
                var captionWidthPx = (int)Math.Ceiling(rightInset * scale);
                if (pt.Y >= rect.Top && pt.Y <= rect.Top + captionHeightPx &&
                    pt.X >= rect.Right - captionWidthPx && pt.X <= rect.Right)
                {
                    return;
                }
            }

            if (ThemeToggleButton is not null)
            {
                VisualStateManager.GoToState(ThemeToggleButton, "Normal", false);
            }

            var offscreen = new IntPtr(-1);
            PostMessage(_hwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
            PostMessage(_hwnd, WM_NCMOUSEMOVE, IntPtr.Zero, offscreen);
            PostMessage(_hwnd, WM_NCMOUSELEAVE, IntPtr.Zero, IntPtr.Zero);
            PostMessage(_hwnd, WM_MOUSELEAVE, IntPtr.Zero, IntPtr.Zero);

            EnumChildWindows(_hwnd, static (child, _) =>
            {
                PostMessage(child, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                PostMessage(child, WM_NCMOUSELEAVE, IntPtr.Zero, IntPtr.Zero);
                PostMessage(child, WM_MOUSELEAVE, IntPtr.Zero, IntPtr.Zero);
                return true;
            }, IntPtr.Zero);

            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            RedrawWindow(_hwnd, IntPtr.Zero, IntPtr.Zero, RDW_FRAME | RDW_INVALIDATE);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.Dwm", "ResetTitleBarButtonStates failed", ex);
        }
    }


    private bool ShouldUseDarkDwm() =>
        _fullPlayerOpen
            ? !(_nowPlayingView?.IsLightSurfaceActive == true)
            : _palette.Dark;

    private void ApplyDwm(bool dark, bool forceFrameRefresh = false)
    {
        if (_hwnd == IntPtr.Zero || IsCleaningUp) return;
        var darkValue = dark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));

        // DWMWA_WINDOW_CORNER_PREFERENCE resets a previously applied DWMWA_BORDER_COLOR to the
        // system accent border. Apply corner preference once first, then always suppress border color last.
        if (!_cornerPreferenceApplied)
        {
            var corners = 2;
            DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
            _cornerPreferenceApplied = true;
        }

        // Match DWMWA_CAPTION_COLOR (35) and DWMWA_BORDER_COLOR (34) to the current top surface color so Windows 11
        // never paints a 1px bright white caption highlight seam at y=0 (in Light/Dark shell, embedded NowPlaying bleed, or Full-Window Player).
        var captionColor = CurrentTopSurfaceColor();
        var captionRef = ColorRef(captionColor);
        DwmSetWindowAttributeUInt(_hwnd, DWMWA_CAPTION_COLOR, ref captionRef, sizeof(uint));
        MatchTopBorder(captionRef);

        if (forceFrameRefresh)
        {
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        // Repaint the parent HWND's exposed 1px top row above DesktopChildSiteBridge immediately.
        InvalidateRect(_hwnd, IntPtr.Zero, true);
    }

    private Color CurrentTopSurfaceColor() => _fullPlayerOpen
        ? _fullPlayerTopColor
        : _shellTopColor;

    private static uint ColorRef(Windows.UI.Color color) =>
        (uint)((color.B << 16) | (color.G << 8) | color.R);

    private bool _borderQueued;
    private void MatchTopBorder(uint color)
    {
        if (_hwnd == IntPtr.Zero || _cleanedUp != 0) return;
        var result = DwmSetWindowAttributeUInt(_hwnd, DWMWA_BORDER_COLOR, ref color, sizeof(uint));
        if (result < 0 && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            System.Diagnostics.Debug.WriteLine($"Border color HRESULT {result:X8}");
    }

    private void ScheduleBorderMatch()
    {
        if (_borderQueued || !_cornerPreferenceApplied || IsCleaningUp) return;
        _borderQueued = TryEnqueueIfAlive(() =>
        {
            _borderQueued = false;
            MatchTopBorder(ColorRef(CurrentTopSurfaceColor()));
        });
    }

    private void InstallWindowHooks()
    {
        if (_hwnd == IntPtr.Zero || _oldWndProc != IntPtr.Zero) return;
        _wndProc = WindowProc;
        var pointer = Marshal.GetFunctionPointerForDelegate(_wndProc);
        _oldWndProc = SetWindowLongPtr(_hwnd, GWL_WNDPROC, pointer);
    }

    private void UninstallWindowHooks()
    {
        var hwnd = _hwnd;
        var oldProc = System.Threading.Interlocked.Exchange(ref _oldWndProc, IntPtr.Zero);
        if (hwnd != IntPtr.Zero && oldProc != IntPtr.Zero)
        {
            SetWindowLongPtr(hwnd, GWL_WNDPROC, oldProc);
        }
        _wndProc = null;
    }

    private IntPtr WindowProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_NCDESTROY = 0x0082;
        if (message == WM_NCDESTROY)
        {
            var prev = System.Threading.Interlocked.Exchange(ref _oldWndProc, IntPtr.Zero);
            if (prev != IntPtr.Zero)
            {
                SetWindowLongPtr(hWnd, GWL_WNDPROC, prev);
                _wndProc = null;
                return CallWindowProc(prev, hWnd, message, wParam, lParam);
            }
            _wndProc = null;
            return DefWindowProc(hWnd, message, wParam, lParam);
        }
        var previousProc = _oldWndProc;
        if (previousProc == IntPtr.Zero)
        {
            return DefWindowProc(hWnd, message, wParam, lParam);
        }
        if (IsCleaningUp)
        {
            return CallWindowProc(previousProc, hWnd, message, wParam, lParam);
        }
        if (message == WM_ENDSESSION && wParam != IntPtr.Zero)
        {
            _allowClose = true;
            CleanupOnExit();
            return CallWindowProc(previousProc, hWnd, message, wParam, lParam);
        }
        if (message == WM_CLOSE && !_allowClose && ShouldCloseToTray())
        {
            HideToTrayCore("WM_CLOSE");
            return IntPtr.Zero;
        }
        if (message == WM_ERASEBKGND && wParam != IntPtr.Zero)
        {
            // WinAppSDK positions DesktopChildSiteBridge at y=1 under ExtendsContentIntoTitleBar=true,
            // exposing the parent Win32 HWND's y=0 row. Paint it with the exact top surface color(s)
            // instead of Windows' default white COLOR_WINDOW brush.
            if (GetClientRect(hWnd, out var rc))
            {
                var brush = CreateSolidBrush(ColorRef(CurrentTopSurfaceColor()));
                if (brush != IntPtr.Zero)
                {
                    try { FillRect(wParam, ref rc, brush); }
                    finally { DeleteObject(brush); }
                    return (IntPtr)1;
                }
            }
        }
        if (message == WM_DPICHANGED)
        {
            TryEnqueueIfAlive(() => ApplyDwm(ShouldUseDarkDwm(), forceFrameRefresh: true),
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
        }
        if (message is WM_XBUTTONDOWN or WM_XBUTTONUP)
        {
            var button = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (message == WM_XBUTTONDOWN)
            {
                if (button == 1 && TryReserveBackInput())
                {
                    TryEnqueueIfAlive(GoBack);
                }
                else if (button == 2 && TryReserveForwardInput())
                {
                    TryEnqueueIfAlive(GoForward);
                }
            }
            // Win32 contract: returning TRUE (1) marks WM_XBUTTON handled and prevents Windows
            // from synthesizing a duplicate WM_APPCOMMAND (APPCOMMAND_BROWSER_BACKWARD).
            return (IntPtr)1;
        }
        if (message == WM_APPCOMMAND)
        {
            var cmd = (int)((lParam.ToInt64() >> 16) & 0xFFF);
            if (cmd == APPCOMMAND_BROWSER_BACKWARD)
            {
                if (TryReserveBackInput()) TryEnqueueIfAlive(GoBack);
                return (IntPtr)1;
            }
            if (cmd == APPCOMMAND_BROWSER_FORWARD)
            {
                if (TryReserveForwardInput()) TryEnqueueIfAlive(GoForward);
                return (IntPtr)1;
            }
        }
        if (message == WM_HOTKEY)
        {
            var hotkeyId = wParam.ToInt32();
            TryEnqueueIfAlive(() => HandleGlobalHotkey(hotkeyId));
            return IntPtr.Zero;
        }
        if (message == WM_GETMINMAXINFO)
        {
            var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var scale = GetDpiForWindow(hWnd) / 96.0;
            info.MinTrackSize = new NativePoint
            {
                X = (int)Math.Round(900 * scale),
                Y = (int)Math.Round(620 * scale),
            };
            Marshal.StructureToPtr(info, lParam, false);
            return IntPtr.Zero;
        }
        return CallWindowProc(previousProc, hWnd, message, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    private delegate IntPtr WndProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref NativeRect lprc, IntPtr hbr);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint crColor);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttributeUInt(IntPtr hWnd, int attribute, ref uint value, int size);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr child);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    private const int SW_HIDE = 0;
    private const int SW_SHOWNORMAL = 1;
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);

    private const uint WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr dc, int x, int y);

    private const uint WM_CLOSE = 0x0010;
    private const uint WM_ENDSESSION = 0x0016;
    private const uint WM_CANCELMODE = 0x001F;
    private const uint WM_NCMOUSEMOVE = 0x00A0;
    private const uint WM_NCMOUSELEAVE = 0x02A2;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint RDW_INVALIDATE = 0x0001;
    private const uint RDW_FRAME = 0x0400;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);


}
