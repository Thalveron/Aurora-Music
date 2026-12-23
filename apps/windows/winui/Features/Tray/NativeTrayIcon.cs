using System;
using System.IO;
using System.Runtime.InteropServices;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Tray;

/// <summary>
/// Direct Win32 notification-area icon backed by Shell_NotifyIconW and a hidden top-level
/// message window (not HWND_MESSAGE, so broadcast TaskbarCreated messages are delivered).
/// Supports GetLastError diagnostics, Win32 SetTimer retries when Explorer Shell initializes
/// late (e.g. virtual machines), automatic rebuild on TaskbarCreated, and CWD-independent
/// icon loading from AppContext.BaseDirectory.
/// </summary>
public sealed class NativeTrayIcon : IDisposable
{
    private const uint WM_APP = 0x8000;
    private const uint WM_TRAYICON = WM_APP + 1;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_DESTROY = 0x0002;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x00000010;
    private const uint LR_DEFAULTSIZE = 0x00000040;
    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private static readonly IntPtr IDI_APPLICATION = new(32512);

    private const uint TrayIconId = 1;
    private const uint RetryTimerId = 1;
    private const uint RetryIntervalMs = 1500;
    private const int MaxAddRetries = 10;

    private readonly string _className;
    private readonly IntPtr _hInstance;
    private readonly WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMsg;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _ownsIcon;
    private string _iconSource = "none";
    private string _tooltip = "Aurora Music";
    private bool _isRegistered;
    private bool _retryTimerActive;
    private int _addAttempts;
    private bool _disposed;

    public bool IsRegistered => _isRegistered && !_disposed;

    public event Action? ShowRequested;
    public event Action<int, int>? ContextMenuRequested;

    public NativeTrayIcon()
    {
        _hInstance = GetModuleHandleW(null);
        _className = "AuroraMusicTrayHost_" + Guid.NewGuid().ToString("N");
        _wndProc = WindowProc;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
        if (_taskbarCreatedMsg == 0)
        {
            var err = Marshal.GetLastWin32Error();
            AppLogger.Warn("NativeTrayIcon", $"RegisterWindowMessageW(TaskbarCreated) failed (win32Error={err})");
        }

        _hIcon = LoadApplicationIcon(out _ownsIcon, out _iconSource);
        _hwnd = CreateHostWindow();
        if (_hwnd != IntPtr.Zero)
        {
            TryAddIcon("startup");
        }
    }

    public bool EnsureRegistered()
    {
        if (_disposed) return false;
        if (_isRegistered) return true;
        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = CreateHostWindow();
        }
        if (_hwnd == IntPtr.Zero) return false;
        return TryAddIcon("ensure");
    }

    public void UpdateTooltip(string? trackTitle)
    {
        if (_disposed) return;
        var text = string.IsNullOrWhiteSpace(trackTitle)
            ? "Aurora Music"
            : $"Aurora Music - {trackTitle.Trim()}";
        if (text.Length > 127) text = text[..124] + "...";
        if (string.Equals(_tooltip, text, StringComparison.Ordinal)) return;
        _tooltip = text;
        if (!_isRegistered || _hwnd == IntPtr.Zero) return;

        var nid = CreateNotifyIconData(NIF_TIP);
        if (!Shell_NotifyIconW(NIM_MODIFY, ref nid))
        {
            var err = Marshal.GetLastWin32Error();
            AppLogger.Diag("NativeTrayIcon", $"Shell_NotifyIconW(NIM_MODIFY tip) failed (win32Error={err})");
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

    private IntPtr CreateHostWindow()
    {
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = _hInstance,
            lpszClassName = _className,
        };
        if (RegisterClassExW(ref wc) == 0)
        {
            var err = Marshal.GetLastWin32Error();
            AppLogger.Error("NativeTrayIcon", $"RegisterClassExW failed (win32Error=0x{err:X8} / {err})");
            return IntPtr.Zero;
        }
        // Must be a hidden top-level window (hwndParent = IntPtr.Zero, NOT HWND_MESSAGE)
        // so Windows Explorer delivers broadcast TaskbarCreated messages.
        var hwnd = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            _className,
            "Aurora Music Tray",
            0,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            _hInstance,
            IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            AppLogger.Error("NativeTrayIcon", $"CreateWindowExW failed (win32Error=0x{err:X8} / {err})");
            UnregisterClassW(_className, _hInstance);
        }
        return hwnd;
    }

    private bool TryAddIcon(string reason)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return false;
        _addAttempts++;
        var nid = CreateNotifyIconData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        if (Shell_NotifyIconW(NIM_ADD, ref nid))
        {
            _isRegistered = true;
            StopRetryTimer();
            AppLogger.Diag("NativeTrayIcon", $"Tray icon registered (reason={reason}, attempt={_addAttempts}, icon={_iconSource})");
            return true;
        }
        var err = Marshal.GetLastWin32Error();
        // If Shell reports the icon already exists (e.g. duplicate rebuild), fall back to NIM_MODIFY.
        if (Shell_NotifyIconW(NIM_MODIFY, ref nid))
        {
            _isRegistered = true;
            StopRetryTimer();
            AppLogger.Diag("NativeTrayIcon", $"Tray icon refreshed via NIM_MODIFY after NIM_ADD error {err} (reason={reason})");
            return true;
        }
        var modErr = Marshal.GetLastWin32Error();
        AppLogger.Warn(
            "NativeTrayIcon",
            $"Shell_NotifyIconW(NIM_ADD) failed (reason={reason}, attempt={_addAttempts}/{MaxAddRetries}, addError=0x{err:X8}/{err}, modifyError=0x{modErr:X8}/{modErr}, icon={_iconSource})");
        _isRegistered = false;
        if (_addAttempts < MaxAddRetries)
        {
            StartRetryTimer();
        }
        else
        {
            StopRetryTimer();
        }
        return false;
    }

    private void StartRetryTimer()
    {
        if (_retryTimerActive || _hwnd == IntPtr.Zero || _disposed) return;
        if (SetTimer(_hwnd, new IntPtr(RetryTimerId), RetryIntervalMs, IntPtr.Zero) != IntPtr.Zero)
        {
            _retryTimerActive = true;
        }
        else
        {
            var err = Marshal.GetLastWin32Error();
            AppLogger.Warn("NativeTrayIcon", $"SetTimer for tray retry failed (win32Error={err})");
        }
    }

    private void StopRetryTimer()
    {
        if (!_retryTimerActive || _hwnd == IntPtr.Zero) return;
        _retryTimerActive = false;
        KillTimer(_hwnd, new IntPtr(RetryTimerId));
    }

    private NOTIFYICONDATAW CreateNotifyIconData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = TrayIconId,
        uFlags = flags,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _hIcon,
        szTip = _tooltip,
    };

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_disposed)
        {
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        if (_taskbarCreatedMsg != 0 && msg == _taskbarCreatedMsg)
        {
            AppLogger.Diag("NativeTrayIcon", "Received TaskbarCreated; rebuilding tray icon");
            _isRegistered = false;
            _addAttempts = 0;
            TryAddIcon("TaskbarCreated");
            return IntPtr.Zero;
        }

        if (msg == WM_TIMER && wParam.ToInt64() == RetryTimerId)
        {
            if (!_isRegistered)
            {
                TryAddIcon("retry");
            }
            else
            {
                StopRetryTimer();
            }
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON)
        {
            var mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is WM_LBUTTONUP or WM_LBUTTONDBLCLK)
            {
                try
                {
                    ShowRequested?.Invoke();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("NativeTrayIcon", "ShowRequested handler failed", ex);
                }
            }
            else if (mouseMsg is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                try
                {
                    GetCursorPos(out var pt);
                    ContextMenuRequested?.Invoke(pt.X, pt.Y);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("NativeTrayIcon", "ContextMenuRequested handler failed", ex);
                }
            }
            return IntPtr.Zero;
        }

        if (msg == WM_DESTROY)
        {
            StopRetryTimer();
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static IntPtr LoadApplicationIcon(out bool ownsIcon, out string source)
    {
        ownsIcon = false;
        source = "system-default";
        var icoPath = ResolveIconPath();
        if (!string.IsNullOrWhiteSpace(icoPath))
        {
            var cx = GetSystemMetrics(SM_CXSMICON);
            var cy = GetSystemMetrics(SM_CYSMICON);
            var hIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, cx, cy, LR_LOADFROMFILE);
            if (hIcon == IntPtr.Zero)
            {
                var err1 = Marshal.GetLastWin32Error();
                AppLogger.Warn("NativeTrayIcon", $"LoadImageW sized icon failed (win32Error={err1}, file={Path.GetFileName(icoPath)}); retrying default size");
                hIcon = LoadImageW(IntPtr.Zero, icoPath, IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE);
                if (hIcon == IntPtr.Zero)
                {
                    var err2 = Marshal.GetLastWin32Error();
                    AppLogger.Warn("NativeTrayIcon", $"LoadImageW default-size icon failed (win32Error={err2}, file={Path.GetFileName(icoPath)})");
                }
            }
            if (hIcon != IntPtr.Zero)
            {
                ownsIcon = true;
                source = Path.GetFileName(icoPath);
                return hIcon;
            }
        }
        else
        {
            AppLogger.Warn("NativeTrayIcon", "aurora.ico not found relative to AppContext.BaseDirectory; falling back to executable icon");
        }

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe))
        {
            var extracted = ExtractIconExW(exe, 0, IntPtr.Zero, out var smallIcon, 1);
            if (extracted > 0 && smallIcon != IntPtr.Zero)
            {
                ownsIcon = true;
                source = "exe-resource";
                return smallIcon;
            }
            var err = Marshal.GetLastWin32Error();
            AppLogger.Warn("NativeTrayIcon", $"ExtractIconExW fallback failed (win32Error={err})");
        }

        return LoadIconW(IntPtr.Zero, IDI_APPLICATION);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ShowRequested = null;
        ContextMenuRequested = null;

        var hwnd = _hwnd;
        _hwnd = IntPtr.Zero;
        if (hwnd != IntPtr.Zero)
        {
            if (_retryTimerActive)
            {
                _retryTimerActive = false;
                KillTimer(hwnd, new IntPtr(RetryTimerId));
            }
            if (_isRegistered)
            {
                _isRegistered = false;
                var nid = new NOTIFYICONDATAW
                {
                    cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                    hWnd = hwnd,
                    uID = TrayIconId,
                };
                if (!Shell_NotifyIconW(NIM_DELETE, ref nid))
                {
                    var err = Marshal.GetLastWin32Error();
                    AppLogger.Diag("NativeTrayIcon", $"Shell_NotifyIconW(NIM_DELETE) returned false (win32Error={err})");
                }
            }
            DestroyWindow(hwnd);
            UnregisterClassW(_className, _hInstance);
        }

        if (_ownsIcon && _hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
        }
        _hIcon = IntPtr.Zero;
        _ownsIcon = false;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string? szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string? szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool KillTimer(IntPtr hWnd, IntPtr uIDEvent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadIconW(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ExtractIconExW(string lpszFile, int nIconIndex, IntPtr phiconLarge, out IntPtr phiconSmall, uint nIcons);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
}
