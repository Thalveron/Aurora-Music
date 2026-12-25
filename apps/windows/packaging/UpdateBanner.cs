using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AuroraMusic.UpdateBanner
{
    internal static class NativeMethods
    {
        public static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int WM_DPICHANGED = 0x02E0;
        public const int CS_DROPSHADOW = 0x00020000;

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    }

    internal sealed class CrispIconControl : Control
    {
        private Image _image;

        public CrispIconControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public Image IconImage
        {
            get { return _image; }
            set
            {
                _image = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_image == null) return;

            Graphics g = e.Graphics;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;

            int side = Math.Min(ClientSize.Width, ClientSize.Height);
            if (side <= 0) return;
            int x = (ClientSize.Width - side) / 2;
            int y = (ClientSize.Height - side) / 2;
            g.DrawImage(_image, new Rectangle(x, y, side, side));
        }
    }

    internal sealed class MarqueeProgressControl : Control
    {
        private readonly System.Windows.Forms.Timer _timer;
        private float _phase;
        private Color _trackColor = Color.FromArgb(227, 236, 248);
        private Color _barColor = Color.FromArgb(47, 124, 246);

        public MarqueeProgressControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);
            _phase = 0.28f;
            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 16;
            _timer.Tick += OnTick;
        }

        public Color TrackColor
        {
            get { return _trackColor; }
            set
            {
                _trackColor = value;
                Invalidate();
            }
        }

        public Color BarColor
        {
            get { return _barColor; }
            set
            {
                _barColor = value;
                Invalidate();
            }
        }

        public void StartAnimation()
        {
            if (!_timer.Enabled) _timer.Start();
        }

        public void StopAnimation()
        {
            if (_timer.Enabled) _timer.Stop();
        }

        private void OnTick(object sender, EventArgs e)
        {
            _phase += 0.018f;
            if (_phase > 1.35f) _phase = -0.35f;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (w <= 2 || h <= 1) return;

            float radius = h / 2f;
            RectangleF trackRect = new RectangleF(0f, 0f, w, h);
            using (GraphicsPath trackPath = CreatePillPath(trackRect, radius))
            using (SolidBrush trackBrush = new SolidBrush(_trackColor))
            {
                g.FillPath(trackBrush, trackPath);
                g.SetClip(trackPath);

                float segWidth = Math.Max(h * 3f, w * 0.34f);
                float segX = (_phase * (w + segWidth)) - segWidth;
                RectangleF segRect = new RectangleF(segX, 0f, segWidth, h);
                using (GraphicsPath segPath = CreatePillPath(segRect, radius))
                using (SolidBrush barBrush = new SolidBrush(_barColor))
                {
                    g.FillPath(barBrush, segPath);
                }
                g.ResetClip();
            }
        }

        private static GraphicsPath CreatePillPath(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class UpdateBannerForm : Form
    {
        private readonly TableLayoutPanel _layout;
        private readonly CrispIconControl _iconControl;
        private readonly Label _titleLabel;
        private readonly Label _bodyLabel;
        private readonly MarqueeProgressControl _progressBar;
        private readonly Image _iconBitmap;
        private readonly bool _isDark;
        private readonly int _simulatedDpi;
        private readonly string _capturePath;
        private readonly Color _borderColor;
        private int _currentDpi;
        private Font _titleFont;
        private Font _bodyFont;

        public UpdateBannerForm(
            string title,
            string body,
            string iconPath,
            int simulatedDpi,
            string capturePath)
        {
            _simulatedDpi = simulatedDpi;
            _capturePath = capturePath;
            _isDark = DetectDarkTheme();

            Color bgColor = _isDark ? Color.FromArgb(26, 32, 44) : Color.FromArgb(250, 251, 254);
            Color titleColor = _isDark ? Color.FromArgb(244, 247, 252) : Color.FromArgb(20, 32, 56);
            Color bodyColor = _isDark ? Color.FromArgb(174, 188, 209) : Color.FromArgb(78, 96, 122);
            _borderColor = _isDark ? Color.FromArgb(52, 65, 86) : Color.FromArgb(212, 224, 240);

            Text = title;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = string.IsNullOrEmpty(capturePath);
            TopMost = string.IsNullOrEmpty(capturePath);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = bgColor;
            Padding = new Padding(1);

            _iconBitmap = LoadHighResIcon(iconPath);
            try
            {
                if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath) &&
                    iconPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    Icon = new Icon(iconPath);
                }
                else
                {
                    Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                }
            }
            catch (Exception)
            {
                // Window taskbar icon is optional; keep banner resilient.
            }

            _layout = new TableLayoutPanel();
            _layout.ColumnCount = 1;
            _layout.RowCount = 4;
            _layout.AutoSize = true;
            _layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _layout.Dock = DockStyle.Fill;
            _layout.BackColor = bgColor;
            _layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _iconControl = new CrispIconControl();
            _iconControl.Anchor = AnchorStyles.None;
            _iconControl.IconImage = _iconBitmap;

            _titleLabel = new Label();
            _titleLabel.Text = title;
            _titleLabel.AutoSize = true;
            _titleLabel.Anchor = AnchorStyles.None;
            _titleLabel.TextAlign = ContentAlignment.MiddleCenter;
            _titleLabel.ForeColor = titleColor;
            _titleLabel.BackColor = Color.Transparent;
            _titleLabel.UseMnemonic = false;

            _bodyLabel = new Label();
            _bodyLabel.Text = body;
            _bodyLabel.AutoSize = true;
            _bodyLabel.Anchor = AnchorStyles.None;
            _bodyLabel.TextAlign = ContentAlignment.MiddleCenter;
            _bodyLabel.ForeColor = bodyColor;
            _bodyLabel.BackColor = Color.Transparent;
            _bodyLabel.UseMnemonic = false;

            _progressBar = new MarqueeProgressControl();
            _progressBar.Anchor = AnchorStyles.None;
            _progressBar.TrackColor = _isDark ? Color.FromArgb(44, 54, 72) : Color.FromArgb(225, 236, 250);
            _progressBar.BarColor = _isDark ? Color.FromArgb(92, 160, 255) : Color.FromArgb(47, 124, 246);

            _layout.Controls.Add(_iconControl, 0, 0);
            _layout.Controls.Add(_titleLabel, 0, 1);
            _layout.Controls.Add(_bodyLabel, 0, 2);
            _layout.Controls.Add(_progressBar, 0, 3);
            Controls.Add(_layout);

            Shown += OnBannerShown;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= NativeMethods.CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDwmChrome();
            ApplyDpiLayout(ResolveCurrentDpi());
        }

        private void OnBannerShown(object sender, EventArgs e)
        {
            ApplyDpiLayout(ResolveCurrentDpi());
            if (!string.IsNullOrEmpty(_capturePath))
            {
                System.Windows.Forms.Timer captureTimer = new System.Windows.Forms.Timer();
                captureTimer.Interval = 180;
                captureTimer.Tick += delegate
                {
                    captureTimer.Stop();
                    captureTimer.Dispose();
                    CaptureToPng(_capturePath);
                    Close();
                };
                captureTimer.Start();
            }
            else
            {
                _progressBar.StartAnimation();
            }
        }

        private void CaptureToPng(string path)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            using (Bitmap bmp = new Bitmap(ClientSize.Width, ClientSize.Height, PixelFormat.Format32bppArgb))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private void ApplyDwmChrome()
        {
            try
            {
                int roundPref = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, 4);
                int darkPref = _isDark ? 1 : 0;
                NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkPref, 4);
            }
            catch (DllNotFoundException)
            {
                // Older Windows without DWM attribute support.
            }
            catch (EntryPointNotFoundException)
            {
                // Older Windows without DWM attribute support.
            }
        }

        private int ResolveCurrentDpi()
        {
            if (_simulatedDpi >= 96 && _simulatedDpi <= 384)
            {
                return _simulatedDpi;
            }
            try
            {
                if (IsHandleCreated)
                {
                    uint dpi = NativeMethods.GetDpiForWindow(Handle);
                    if (dpi >= 72 && dpi <= 480) return (int)dpi;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Pre-Win10 1607 fallback below.
            }
            using (Graphics g = CreateGraphics())
            {
                return Math.Max(96, (int)Math.Round(g.DpiX));
            }
        }

        private void ApplyDpiLayout(int dpi)
        {
            if (dpi < 72) dpi = 96;
            if (dpi == _currentDpi && ClientSize.Width > 0 && ClientSize.Height > 0) return;
            _currentDpi = dpi;

            float scale = dpi / 96f;
            int padX = ScalePx(32, scale);
            int padTop = ScalePx(28, scale);
            int padBottom = ScalePx(26, scale);
            int iconSize = ScalePx(56, scale);
            int maxTextWidth = ScalePx(360, scale);
            int barWidth = ScalePx(328, scale);
            int barHeight = Math.Max(5, ScalePx(6, scale));
            int minFormWidth = ScalePx(424, scale);
            int minFormHeight = ScalePx(216, scale);

            Font nextTitleFont = CreateUiFont("Segoe UI", 17f * scale, FontStyle.Bold);
            Font nextBodyFont = CreateUiFont("Segoe UI", 13.5f * scale, FontStyle.Regular);

            _layout.SuspendLayout();
            try
            {
                _layout.Padding = new Padding(padX, padTop, padX, padBottom);

                _iconControl.Size = new Size(iconSize, iconSize);
                _iconControl.MinimumSize = new Size(iconSize, iconSize);
                _iconControl.Margin = new Padding(0, 0, 0, ScalePx(14, scale));

                _titleLabel.Font = nextTitleFont;
                _titleLabel.MaximumSize = new Size(maxTextWidth, 0);
                _titleLabel.Margin = new Padding(0, 0, 0, ScalePx(8, scale));

                _bodyLabel.Font = nextBodyFont;
                _bodyLabel.MaximumSize = new Size(maxTextWidth, 0);
                _bodyLabel.Margin = new Padding(0, 0, 0, ScalePx(20, scale));

                _progressBar.Size = new Size(barWidth, barHeight);
                _progressBar.MinimumSize = new Size(barWidth, barHeight);
                _progressBar.Margin = new Padding(0);
            }
            finally
            {
                _layout.ResumeLayout(true);
            }

            if (_titleFont != null) _titleFont.Dispose();
            if (_bodyFont != null) _bodyFont.Dispose();
            _titleFont = nextTitleFont;
            _bodyFont = nextBodyFont;

            // Measure exact preferred size of the TableLayoutPanel so no text or icon can ever clip.
            Size preferred = _layout.GetPreferredSize(Size.Empty);
            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            int maxAllowedW = Math.Max(minFormWidth, (int)(workArea.Width * 0.85f));
            int maxAllowedH = Math.Max(minFormHeight, (int)(workArea.Height * 0.85f));
            int finalW = Math.Min(maxAllowedW, Math.Max(minFormWidth, preferred.Width + Padding.Horizontal));
            int finalH = Math.Min(maxAllowedH, Math.Max(minFormHeight, preferred.Height + Padding.Vertical));

            ClientSize = new Size(finalW, finalH);
            Location = new Point(
                workArea.Left + (workArea.Width - Width) / 2,
                workArea.Top + (workArea.Height - Height) / 2);
            Invalidate(true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == NativeMethods.WM_DPICHANGED && _simulatedDpi <= 0)
            {
                int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                if (newDpi >= 72)
                {
                    ApplyDpiLayout(newDpi);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen borderPen = new Pen(_borderColor, 1f))
            {
                e.Graphics.DrawRectangle(borderPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }

        private static int ScalePx(int px, float scale)
        {
            return Math.Max(1, (int)Math.Round(px * scale));
        }

        private static Font CreateUiFont(string preferredFamily, float pxSize, FontStyle style)
        {
            try
            {
                Font f = new Font(preferredFamily, pxSize, style, GraphicsUnit.Pixel);
                if (string.Equals(f.Name, preferredFamily, StringComparison.OrdinalIgnoreCase))
                {
                    return f;
                }
                f.Dispose();
            }
            catch (ArgumentException)
            {
                // Fallback to Segoe UI Bold/Regular below.
            }
            FontStyle fallbackStyle = preferredFamily.IndexOf("Semibold", StringComparison.OrdinalIgnoreCase) >= 0
                ? FontStyle.Bold
                : style;
            return new Font("Segoe UI", pxSize, fallbackStyle, GraphicsUnit.Pixel);
        }

        private static bool DetectDarkTheme()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int) return ((int)val) == 0;
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (System.Security.SecurityException)
            {
                return false;
            }
            return false;
        }

        private static Image LoadHighResIcon(string iconPath)
        {
            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                try
                {
                    if (iconPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        Image largest = ExtractLargestIconImage(File.ReadAllBytes(iconPath));
                        if (largest != null) return largest;
                        using (Icon icon = new Icon(iconPath, new Size(256, 256)))
                        {
                            return icon.ToBitmap();
                        }
                    }
                    using (Image img = Image.FromFile(iconPath))
                    {
                        return new Bitmap(img);
                    }
                }
                catch (Exception)
                {
                    // Fallback to associated executable icon below.
                }
            }
            try
            {
                using (Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                {
                    if (exeIcon != null) return exeIcon.ToBitmap();
                }
            }
            catch (Exception)
            {
                // No icon available; control remains blank without crashing.
            }
            return null;
        }

        private static Image ExtractLargestIconImage(byte[] icoBytes)
        {
            if (icoBytes == null || icoBytes.Length < 22) return null;
            int count = BitConverter.ToUInt16(icoBytes, 4);
            int bestSize = -1;
            int bestBytesInRes = 0;
            int bestOffset = 0;
            for (int i = 0; i < count; i++)
            {
                int entryOffset = 6 + i * 16;
                if (entryOffset + 16 > icoBytes.Length) break;
                int w = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
                int h = icoBytes[entryOffset + 1] == 0 ? 256 : icoBytes[entryOffset + 1];
                int bytesInRes = BitConverter.ToInt32(icoBytes, entryOffset + 8);
                int imageOffset = BitConverter.ToInt32(icoBytes, entryOffset + 12);
                int dim = Math.Max(w, h);
                if (dim > bestSize && imageOffset > 0 && bytesInRes > 0 && imageOffset + bytesInRes <= icoBytes.Length)
                {
                    bestSize = dim;
                    bestBytesInRes = bytesInRes;
                    bestOffset = imageOffset;
                }
            }
            if (bestBytesInRes <= 0) return null;

            // Check PNG signature (89 50 4E 47 0D 0A 1A 0A) inside ICO entry for crisp 256x256 PNG.
            if (bestBytesInRes >= 8 &&
                icoBytes[bestOffset] == 0x89 &&
                icoBytes[bestOffset + 1] == 0x50 &&
                icoBytes[bestOffset + 2] == 0x4E &&
                icoBytes[bestOffset + 3] == 0x47)
            {
                using (MemoryStream ms = new MemoryStream(icoBytes, bestOffset, bestBytesInRes, false))
                using (Image png = Image.FromStream(ms))
                {
                    return new Bitmap(png);
                }
            }
            return null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_titleFont != null) _titleFont.Dispose();
                if (_bodyFont != null) _bodyFont.Dispose();
                if (_iconBitmap != null) _iconBitmap.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            EnablePerMonitorV2Dpi();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string title = "正在更新 Aurora Music";
            string body = "完成后将自动重启，请稍候…";
            string iconPath = "";
            string eventName = "";
            string capturePath = "";
            int parentPid = 0;
            int simulatedDpi = 0;

            for (int i = 0; i < args.Length; i++)
            {
                string key = args[i];
                string val = (i + 1 < args.Length) ? args[i + 1] : null;
                if (string.Equals(key, "--title", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    title = val;
                    i++;
                }
                else if (string.Equals(key, "--body", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    body = val;
                    i++;
                }
                else if (string.Equals(key, "--icon", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    iconPath = val;
                    i++;
                }
                else if (string.Equals(key, "--event", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    eventName = val;
                    i++;
                }
                else if (string.Equals(key, "--parent-pid", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    int parsed;
                    if (int.TryParse(val, out parsed)) parentPid = parsed;
                    i++;
                }
                else if (string.Equals(key, "--simulate-dpi", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    int parsed;
                    if (int.TryParse(val, out parsed)) simulatedDpi = parsed;
                    i++;
                }
                else if (string.Equals(key, "--capture", StringComparison.OrdinalIgnoreCase) && val != null)
                {
                    capturePath = val;
                    i++;
                }
            }

            using (UpdateBannerForm form = new UpdateBannerForm(title, body, iconPath, simulatedDpi, capturePath))
            {
                if (string.IsNullOrEmpty(capturePath))
                {
                    StartLifecycleWatcher(form, eventName, parentPid);
                }
                Application.Run(form);
            }
        }

        private static void EnablePerMonitorV2Dpi()
        {
            try
            {
                if (NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
                {
                    return;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Fallback below on older Windows builds.
            }
            try
            {
                NativeMethods.SetProcessDPIAware();
            }
            catch (EntryPointNotFoundException)
            {
                // Best-effort DPI declaration.
            }
        }

        private static void StartLifecycleWatcher(Form form, string eventName, int parentPid)
        {
            Thread watcher = new Thread(delegate()
            {
                EventWaitHandle closeEvent = null;
                Process parentProcess = null;
                try
                {
                    if (!string.IsNullOrEmpty(eventName))
                    {
                        EventWaitHandle.TryOpenExisting(eventName, out closeEvent);
                    }
                    if (parentPid > 0)
                    {
                        try
                        {
                            parentProcess = Process.GetProcessById(parentPid);
                        }
                        catch (ArgumentException)
                        {
                            // Parent already exited before banner started.
                            RequestFormClose(form);
                            return;
                        }
                    }

                    Stopwatch watchdog = Stopwatch.StartNew();
                    while (!form.IsDisposed && watchdog.Elapsed.TotalMinutes < 5.0)
                    {
                        if (closeEvent != null && closeEvent.WaitOne(80))
                        {
                            break;
                        }
                        if (closeEvent == null)
                        {
                            Thread.Sleep(80);
                        }
                        if (parentProcess != null && parentProcess.HasExited)
                        {
                            break;
                        }
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Form or wait handle disposed during normal shutdown.
                }
                finally
                {
                    if (closeEvent != null) closeEvent.Dispose();
                    if (parentProcess != null) parentProcess.Dispose();
                    RequestFormClose(form);
                }
            });
            watcher.IsBackground = true;
            watcher.Name = "aurora-banner-watcher";
            watcher.Start();
        }

        private static void RequestFormClose(Form form)
        {
            try
            {
                if (!form.IsDisposed && form.IsHandleCreated)
                {
                    form.BeginInvoke(new MethodInvoker(delegate { if (!form.IsDisposed) form.Close(); }));
                }
            }
            catch (InvalidOperationException)
            {
                // Handle destroyed or form disposed concurrently during shutdown.
            }
        }
    }
}
