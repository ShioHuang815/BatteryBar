using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BatteryBar
{
    /// <summary>
    /// Owns the tray icon, battery service and the optional expanded panel.
    /// Everyday mode is only the tiny layered taskbar strip; the panel is drawn
    /// natively with GDI+ so it opens instantly and adds no browser process or
    /// external runtime dependency.
    /// </summary>
    public sealed class MainForm : Form
    {
        private const int PanelW = 336;
        private const int PanelH = 632;
        private const float PanelRadius = 24f;
        private const float EdgeMargin = 12f;

        private const int WM_DPICHANGED = 0x02E0;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDBLCLK = 0x00A3;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int HTCAPTION = 2;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        private enum HotZone
        {
            None,
            Collapse,
            AutoStart,
            Interval15,
            Interval30,
            Interval60,
            Refresh,
            Quit
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static readonly Color Ink = Color.FromArgb(244, 238, 227);
        private static readonly Color InkSoft = Color.FromArgb(199, 188, 169);
        private static readonly Color InkMute = Color.FromArgb(145, 134, 116);
        private static readonly Color Gold = Color.FromArgb(200, 166, 106);
        private static readonly Color Line = Color.FromArgb(22, 255, 247, 232);
        private static readonly Color LineStrong = Color.FromArgb(38, 255, 247, 232);

        private readonly AppConfig _config;
        private readonly BatteryService _service;
        private readonly Control _dispatcher = new Control();

        private MiniStripForm _miniStrip;
        private Icon _appIcon;
        private Image _brandImage;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _togglePanelItem;
        private ToolStripMenuItem _autoStartItem;
        private readonly Dictionary<int, ToolStripMenuItem> _intervalItems = new Dictionary<int, ToolStripMenuItem>();
        private System.Windows.Forms.Timer _refreshSafetyTimer;
        private System.Windows.Forms.Timer _toastTimer;

        private bool _isExpanded;
        private bool _exiting;
        private bool _manualRefreshPending;
        private float _scale = 1f;
        private HotZone _hot = HotZone.None;
        private string _toastText = "";

        private Font _fontTitle;
        private Font _fontRole;
        private Font _fontBrand;
        private Font _fontSlash;
        private Font _fontEyebrow;
        private Font _fontTagline;
        private Font _fontSection;
        private Font _fontSync;
        private Font _fontName;
        private Font _fontNumber;
        private Font _fontSign;
        private Font _fontChip;
        private Font _fontSmall;
        private Font _fontLegendHead;
        private Font _fontLegendLabel;
        private Font _fontLegendRange;
        private Font _fontToggle;
        private Font _fontSeg;
        private Font _fontSegActive;
        private Font _fontRefresh;
        private Font _fontFooter;
        private Font _fontToast;
        private Font _fontLive;

        public MainForm(AppConfig config)
        {
            _config = config;
            _config.Expanded = false;

            Text = "电量侧栏";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            BackColor = Color.FromArgb(21, 17, 12);
            DoubleBuffered = true;
            KeyPreview = true;
            try
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico");
                _appIcon = new Icon(icoPath);
                Icon = _appIcon;
            }
            catch
            {
                try
                {
                    _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                    if (_appIcon != null)
                    {
                        Icon = _appIcon;
                    }
                }
                catch
                {
                }
            }
            try
            {
                string brandPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app-icon.png");
                if (File.Exists(brandPath))
                {
                    using (Image source = Image.FromFile(brandPath))
                    {
                        _brandImage = new Bitmap(source);
                    }
                }
            }
            catch
            {
                _brandImage = null;
            }
            CreateFonts();

            if (_config.AutoStart)
            {
                if (!StartupManager.SetEnabled(true, Application.ExecutablePath))
                {
                    _config.AutoStart = false;
                }
            }
            else
            {
                StartupManager.SetEnabled(false, Application.ExecutablePath);
            }
            _config.Save();

            _dispatcher.CreateControl();
            IntPtr dispatcherHandle = _dispatcher.Handle;
            if (dispatcherHandle == IntPtr.Zero)
            {
                dispatcherHandle = _dispatcher.Handle;
            }

            _service = new BatteryService(_config);
            _service.Updated += OnServiceUpdated;
            _service.LowBattery += OnServiceLowBattery;

            BuildTrayIcon();

            _miniStrip = new MiniStripForm();
            _miniStrip.TogglePanelRequested += delegate { TogglePanel(); };
            _miniStrip.ContextMenuRequested += ShowTrayMenuAt;
            _miniStrip.UpdateSnapshot(_service.GetSnapshot());
            _miniStrip.StartStrip();

            UpdateTrayMenu();
            UpdateTraySummary();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _service.Start();
            Log.Info("Started in compact taskbar mode; native panel is lazy-loaded");
        }

        private static Font MakeFont(string family, string fallback, float pixels, FontStyle style)
        {
            try
            {
                Font font = new Font(family, pixels, style, GraphicsUnit.Pixel);
                string firstWord = family.Split(' ')[0];
                if (font.FontFamily.Name.IndexOf(firstWord, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return font;
                }
                font.Dispose();
            }
            catch
            {
            }
            try
            {
                return new Font(fallback, pixels, style, GraphicsUnit.Pixel);
            }
            catch
            {
                return new Font(FontFamily.GenericSansSerif, pixels, style, GraphicsUnit.Pixel);
            }
        }

        private void CreateFonts()
        {
            string ya = "Microsoft YaHei UI";
            string yaFallback = "Microsoft YaHei";
            string segoe = "Segoe UI";
            string bahn = "Bahnschrift";
            _fontTitle = MakeFont(ya, yaFallback, 20.5f, FontStyle.Bold);
            _fontRole = MakeFont(ya, yaFallback, 11f, FontStyle.Bold);
            _fontBrand = MakeFont(segoe, yaFallback, 8.5f, FontStyle.Bold);
            _fontSlash = MakeFont(segoe, yaFallback, 9f, FontStyle.Regular);
            _fontEyebrow = MakeFont(segoe, yaFallback, 8.5f, FontStyle.Bold);
            _fontTagline = MakeFont(ya, yaFallback, 11.2f, FontStyle.Regular);
            _fontSection = MakeFont(ya, yaFallback, 10.5f, FontStyle.Bold);
            _fontSync = MakeFont(ya, yaFallback, 9.5f, FontStyle.Regular);
            _fontName = MakeFont(ya, yaFallback, 12f, FontStyle.Regular);
            _fontNumber = MakeFont(bahn, segoe, 38f, FontStyle.Bold);
            _fontSign = MakeFont(bahn, segoe, 12f, FontStyle.Regular);
            _fontChip = MakeFont(ya, yaFallback, 10.5f, FontStyle.Regular);
            _fontSmall = MakeFont(ya, yaFallback, 9.5f, FontStyle.Regular);
            _fontLegendHead = MakeFont(ya, yaFallback, 9.5f, FontStyle.Bold);
            _fontLegendLabel = MakeFont(ya, yaFallback, 10f, FontStyle.Regular);
            _fontLegendRange = MakeFont(bahn, segoe, 8.5f, FontStyle.Regular);
            _fontToggle = MakeFont(ya, yaFallback, 11f, FontStyle.Regular);
            _fontSeg = MakeFont(bahn, segoe, 10f, FontStyle.Regular);
            _fontSegActive = MakeFont(bahn, segoe, 10f, FontStyle.Bold);
            _fontRefresh = MakeFont(ya, yaFallback, 10.5f, FontStyle.Regular);
            _fontFooter = MakeFont(ya, yaFallback, 9.5f, FontStyle.Regular);
            _fontToast = MakeFont(ya, yaFallback, 11f, FontStyle.Bold);
            _fontLive = MakeFont(ya, yaFallback, 9.5f, FontStyle.Regular);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // tool window
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RefreshScale();
            ApplyLayoutBounds(PanelSize(), PanelRadius);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && _isExpanded && IsHandleCreated)
            {
                int lp = unchecked((int)(long)m.LParam);
                int screenX = unchecked((short)(lp & 0xFFFF));
                int screenY = unchecked((short)((lp >> 16) & 0xFFFF));
                PointF logical = ToLogical(PointToClient(new Point(screenX, screenY)));
                if (IsDragRegion(logical))
                {
                    m.Result = (IntPtr)HTCAPTION;
                    return;
                }
            }
            if (m.Msg == WM_NCLBUTTONDBLCLK && _isExpanded)
            {
                // Do not maximise the borderless panel when the header is double-clicked.
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == WM_EXITSIZEMOVE && _isExpanded && !_exiting)
            {
                PostUi(new Action(PersistPanelPosition));
            }
            if (m.Msg == WM_DPICHANGED && IsHandleCreated && !IsDisposed)
            {
                PostUi(new Action(ApplyLayoutWithoutAnimation));
            }
        }

        private bool IsDragRegion(PointF p)
        {
            if (p.Y < 4 || p.Y > 68 || p.X < 4 || p.X > PanelW - 4)
            {
                return false;
            }
            // Keep the live badge and collapse button clickable; every other
            // part of the header (brand, title, whitespace, grip dots) drags.
            if (p.X >= 218 && p.Y >= 16 && p.Y <= 54)
            {
                return false;
            }
            return true;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                ClosePanel();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape && _isExpanded)
            {
                e.Handled = true;
                ClosePanel();
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Font[] fonts = new Font[]
                {
                    _fontTitle, _fontRole, _fontBrand, _fontSlash, _fontEyebrow, _fontTagline,
                    _fontSection, _fontSync, _fontName, _fontNumber, _fontSign, _fontChip,
                    _fontSmall, _fontLegendHead, _fontLegendLabel, _fontLegendRange, _fontToggle,
                    _fontSeg, _fontSegActive, _fontRefresh, _fontFooter, _fontToast, _fontLive
                };
                foreach (Font font in fonts)
                {
                    if (font != null)
                    {
                        font.Dispose();
                    }
                }
                if (_brandImage != null)
                {
                    _brandImage.Dispose();
                    _brandImage = null;
                }
                if (_appIcon != null)
                {
                    _appIcon.Dispose();
                    _appIcon = null;
                }
            }
            base.Dispose(disposing);
        }

        private void PostUi(Action action)
        {
            if (IsDisposed || _exiting || _dispatcher == null || _dispatcher.IsDisposed)
            {
                return;
            }
            try
            {
                if (_dispatcher.InvokeRequired)
                {
                    _dispatcher.BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch
            {
            }
        }

        // ------------------------------------------------------------------
        // Panel lifecycle
        // ------------------------------------------------------------------

        private void TogglePanel()
        {
            if (_isExpanded)
            {
                ClosePanel();
            }
            else
            {
                OpenPanel();
            }
        }

        private void OpenPanel()
        {
            if (_exiting)
            {
                return;
            }
            if (_isExpanded)
            {
                if (Visible)
                {
                    try
                    {
                        Activate();
                        SetForegroundWindow(Handle);
                    }
                    catch
                    {
                    }
                }
                return;
            }

            _isExpanded = true;
            _config.Expanded = false;
            _config.Save();
            UpdateTrayMenu();
            _hot = HotZone.None;
            _toastText = "";
            if (_toastTimer != null)
            {
                _toastTimer.Stop();
            }

            if (!IsHandleCreated)
            {
                IntPtr unused = Handle;
            }
            else
            {
                RefreshScale();
                ApplyLayoutBounds(PanelSize(), PanelRadius);
            }
            Invalidate();
            Show();
            try
            {
                Activate();
                SetForegroundWindow(Handle);
            }
            catch
            {
            }
            Log.Info("Expanded panel opened (native, instant)");
        }

        private void ClosePanel()
        {
            bool wasOpen = _isExpanded;
            _isExpanded = false;
            _manualRefreshPending = false;
            _hot = HotZone.None;
            _toastText = "";
            Cursor = Cursors.Default;
            if (_toastTimer != null)
            {
                _toastTimer.Stop();
            }
            if (_refreshSafetyTimer != null)
            {
                _refreshSafetyTimer.Stop();
            }
            Hide();
            _config.Expanded = false;
            _config.Save();
            UpdateTrayMenu();
            if (wasOpen)
            {
                Log.Info("Expanded panel closed");
            }
        }

        // ------------------------------------------------------------------
        // Battery service updates and settings
        // ------------------------------------------------------------------

        private void OnServiceUpdated()
        {
            PostUi(new Action(OnServiceUpdatedOnUi));
        }

        private void OnServiceUpdatedOnUi()
        {
            if (IsDisposed || _exiting)
            {
                return;
            }
            if (_refreshSafetyTimer != null)
            {
                _refreshSafetyTimer.Stop();
            }
            bool manual = _manualRefreshPending;
            _manualRefreshPending = false;
            BatterySnapshot snapshot = _service.GetSnapshot();
            if (_miniStrip != null)
            {
                _miniStrip.UpdateSnapshot(snapshot);
            }
            if (_isExpanded)
            {
                Invalidate();
                if (manual)
                {
                    ShowPanelToast("电量已更新");
                }
            }
            UpdateTraySummary();
        }

        private void BeginManualRefresh()
        {
            BatterySnapshot snapshot = _service.GetSnapshot();
            _manualRefreshPending = true;
            Invalidate();
            if (!snapshot.Scanning)
            {
                _service.RequestRefresh();
            }
            if (_refreshSafetyTimer == null)
            {
                _refreshSafetyTimer = new System.Windows.Forms.Timer();
                _refreshSafetyTimer.Interval = 6000;
                _refreshSafetyTimer.Tick += delegate
                {
                    _refreshSafetyTimer.Stop();
                    if (_manualRefreshPending)
                    {
                        _manualRefreshPending = false;
                        if (_isExpanded) Invalidate();
                    }
                };
            }
            _refreshSafetyTimer.Stop();
            _refreshSafetyTimer.Start();
        }

        private void HandleSetting(string key, object value)
        {
            if (key == "autoStart")
            {
                bool enabled = value is bool && (bool)value;
                if (!StartupManager.SetEnabled(enabled, Application.ExecutablePath))
                {
                    ShowPanelToast("无法修改开机自启，请检查当前用户注册表权限");
                    Invalidate();
                    return;
                }
                _config.AutoStart = enabled;
                _config.Save();
                UpdateTrayMenu();
                ShowPanelToast(enabled ? "已开启开机自启" : "已关闭开机自启");
                Invalidate();
                return;
            }

            if (key == "pollInterval")
            {
                int seconds = 30;
                try
                {
                    seconds = AppConfig.NormalizeInterval(Convert.ToInt32(value, CultureInfo.InvariantCulture));
                }
                catch
                {
                    seconds = 30;
                }
                _config.PollInterval = seconds;
                _config.Save();
                UpdateTrayMenu();
                _service.RequestRefresh();
                ShowPanelToast("自动刷新间隔设为 " + seconds + " 秒");
                Invalidate();
            }
        }

        private void ShowPanelToast(string text)
        {
            _toastText = text ?? "";
            if (_toastTimer == null)
            {
                _toastTimer = new System.Windows.Forms.Timer();
                _toastTimer.Interval = 2400;
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    _toastText = "";
                    if (_isExpanded) Invalidate();
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
            if (_isExpanded)
            {
                Invalidate();
            }
        }

        // ------------------------------------------------------------------
        // Native panel painting
        // ------------------------------------------------------------------

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!_isExpanded)
            {
                return;
            }
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.FromArgb(21, 17, 12));
            g.ScaleTransform(_scale, _scale);

            BatterySnapshot snapshot = _service.GetSnapshot();
            bool scanning = _manualRefreshPending || snapshot.Scanning;
            DrawBackground(g);
            DrawHeader(g, scanning, snapshot);
            DrawTagline(g);
            DrawSectionHeader(g, scanning, snapshot);
            DrawDeviceCard(g, 0, "keyboard", 20f, 126.5f, 296f, 132f, FindDevice(snapshot, "keyboard"), scanning, snapshot);
            DrawDeviceCard(g, 1, "mouse", 20f, 268.5f, 296f, 132f, FindDevice(snapshot, "mouse"), scanning, snapshot);
            DrawLegend(g);
            DrawPreferences(g, scanning);
            DrawFooter(g);
            DrawToast(g);
            DrawEdge(g);
        }

        private static DeviceReading FindDevice(BatterySnapshot snapshot, string role)
        {
            if (snapshot != null && snapshot.Devices != null)
            {
                foreach (DeviceReading device in snapshot.Devices)
                {
                    if (device != null && string.Equals(device.Role, role, StringComparison.OrdinalIgnoreCase))
                    {
                        return device;
                    }
                }
            }
            return BatteryLevels.Absent(role);
        }

        private static void DrawGlow(Graphics g, RectangleF rect, Color center)
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddEllipse(rect);
                using (PathGradientBrush brush = new PathGradientBrush(path))
                {
                    brush.CenterColor = center;
                    brush.SurroundColors = new Color[] { Color.FromArgb(0, center.R, center.G, center.B) };
                    g.FillPath(brush, path);
                }
            }
        }

        private void DrawBackground(Graphics g)
        {
            using (LinearGradientBrush baseBrush = new LinearGradientBrush(
                new PointF(0, 0), new PointF(0, PanelH),
                Color.FromArgb(29, 24, 17), Color.FromArgb(19, 15, 11)))
            {
                g.FillRectangle(baseBrush, 0, 0, PanelW, PanelH);
            }
            DrawGlow(g, new RectangleF(190, -145, 300, 300), Color.FromArgb(72, 76, 56, 32));
            DrawGlow(g, new RectangleF(-125, 470, 260, 260), Color.FromArgb(30, 62, 46, 28));
            using (LinearGradientBrush sheen = new LinearGradientBrush(
                new PointF(0, 0), new PointF(PanelW, PanelH * 0.55f),
                Color.FromArgb(13, 255, 237, 204), Color.FromArgb(0, 255, 237, 204)))
            {
                g.FillRectangle(sheen, 0, 0, PanelW, PanelH * 0.55f);
            }
            GraphicsState saved = g.Save();
            g.SetClip(new RectangleF(0, 0, PanelW, 330));
            using (Pen hatch = new Pen(Color.FromArgb(4, 255, 246, 229), 1f))
            {
                for (float x = -PanelH; x < PanelW + 100; x += 5f)
                {
                    g.DrawLine(hatch, x, 0, x + 330f * 0.53f, 330);
                }
            }
            g.Restore(saved);
        }

        private void DrawEdge(Graphics g)
        {
            using (GraphicsPath path = MiniStripForm.RoundedRect(new RectangleF(0.5f, 0.5f, PanelW - 1f, PanelH - 1f), PanelRadius - 0.5f))
            using (Pen border = new Pen(Color.FromArgb(26, 255, 244, 224), 1f))
            {
                g.DrawPath(border, path);
            }
            using (Pen top = new Pen(Color.FromArgb(30, 255, 255, 255), 1f))
            {
                g.DrawLine(top, 26, 2, PanelW - 26, 2);
            }
        }

        private static SizeF Measure(Graphics g, string text, Font font)
        {
            return g.MeasureString(text, font, new SizeF(2000, 400), StringFormat.GenericTypographic);
        }

        private static float TextWidth(Graphics g, string text, Font font)
        {
            return Measure(g, text, font).Width;
        }

        private static void DrawText(Graphics g, string text, Font font, Color color, float x, float y)
        {
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.DrawString(text, font, brush, x, y, StringFormat.GenericTypographic);
            }
        }

        private static void DrawTextRight(Graphics g, string text, Font font, Color color, float right, float y)
        {
            DrawText(g, text, font, color, right - TextWidth(g, text, font), y);
        }

        private static float TrackedWidth(Graphics g, string text, Font font, float tracking)
        {
            float width = 0;
            for (int i = 0; i < text.Length; i++)
            {
                width += TextWidth(g, text[i].ToString(), font) + (i < text.Length - 1 ? tracking : 0);
            }
            return width;
        }

        private static void DrawTracked(Graphics g, string text, Font font, Color color, float x, float y, float tracking, float maxWidth)
        {
            using (SolidBrush brush = new SolidBrush(color))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    string part = text[i].ToString();
                    float w = TextWidth(g, part, font);
                    if (x + w > maxWidth)
                    {
                        break;
                    }
                    g.DrawString(part, font, brush, x, y, StringFormat.GenericTypographic);
                    x += w + tracking;
                }
            }
        }

        private static StringFormat EllipsisFormat(StringAlignment alignment)
        {
            StringFormat format = new StringFormat(StringFormat.GenericTypographic);
            format.Alignment = alignment;
            format.Trimming = StringTrimming.EllipsisCharacter;
            format.FormatFlags |= StringFormatFlags.NoWrap;
            return format;
        }

        private static void DrawEllipsis(Graphics g, string text, Font font, Color color, RectangleF rect, StringAlignment alignment)
        {
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = EllipsisFormat(alignment))
            {
                g.DrawString(text, font, brush, rect, format);
            }
        }

        private void DrawHeader(Graphics g, bool scanning, BatterySnapshot snapshot)
        {
            if (_brandImage != null)
            {
                g.DrawImage(_brandImage, new RectangleF(20, 20, 38, 38));
            }
            else
            {
                using (GraphicsPath path = MiniStripForm.RoundedRect(new RectangleF(20, 20, 38, 38), 12f))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(52, 40, 26)))
                using (Pen border = new Pen(LineStrong, 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }
            }
            DrawTracked(g, "BATTERY SIDEBAR", _fontEyebrow, InkMute, 69, 20.5f, 1.75f, 200);
            DrawText(g, "电量侧栏", _fontTitle, Ink, 68, 30.5f);
            // Small two-column grip: the header can be dragged to move the panel.
            float gripX = 68 + TextWidth(g, "电量侧栏", _fontTitle) + 12;
            using (SolidBrush grip = new SolidBrush(Color.FromArgb(76, 255, 247, 232)))
            {
                for (int row = 0; row < 3; row++)
                {
                    for (int col = 0; col < 2; col++)
                    {
                        g.FillEllipse(grip, gripX + col * 4.6f, 40.2f + row * 4.6f, 2.4f, 2.4f);
                    }
                }
            }

            string liveText = scanning ? "读取中" : "实时";
            float liveTextW = TextWidth(g, liveText, _fontLive);
            float liveW = 8 + 6 + 6 + liveTextW + 9;
            RectangleF collapse = new RectangleF(288, 20, 28, 28);
            RectangleF live = new RectangleF(collapse.X - 8 - liveW, 21, liveW, 26);
            using (GraphicsPath livePath = MiniStripForm.RoundedRect(live, 13f))
            using (SolidBrush liveFill = new SolidBrush(Color.FromArgb(8, 255, 247, 232)))
            using (Pen liveBorder = new Pen(Line, 1f))
            {
                g.FillPath(liveFill, livePath);
                g.DrawPath(liveBorder, livePath);
            }
            float dotX = live.X + 11.5f;
            float dotY = live.Y + 13f;
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(32, Gold)))
            {
                g.FillEllipse(halo, dotX - 5.5f, dotY - 5.5f, 11, 11);
            }
            using (SolidBrush dot = new SolidBrush(Gold))
            {
                g.FillEllipse(dot, dotX - 2.5f, dotY - 2.5f, 5, 5);
            }
            DrawText(g, liveText, _fontLive, scanning ? InkSoft : InkSoft, live.X + 20, live.Y + 5.5f);

            bool hover = _hot == HotZone.Collapse;
            using (GraphicsPath path = MiniStripForm.RoundedRect(collapse, 9f))
            using (SolidBrush fill = new SolidBrush(hover ? Color.FromArgb(22, 255, 247, 232) : Color.FromArgb(8, 255, 247, 232)))
            using (Pen border = new Pen(hover ? LineStrong : Line, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            using (Pen chevron = new Pen(hover ? Ink : InkSoft, 1.8f))
            {
                chevron.StartCap = LineCap.Round;
                chevron.EndCap = LineCap.Round;
                chevron.LineJoin = LineJoin.Round;
                g.DrawLines(chevron, new PointF[]
                {
                    new PointF(298.5f, 28f), new PointF(303.5f, 34f), new PointF(298.5f, 40f)
                });
            }
        }

        private void DrawTagline(Graphics g)
        {
            DrawText(g, "键盘与鼠标的电量，安静地待在屏幕边上。", _fontTagline, InkMute, 20, 69.5f);
        }

        private static string SyncText(BatterySnapshot snapshot, bool scanning)
        {
            if (scanning)
            {
                return "正在刷新读数…";
            }
            if (snapshot == null || !snapshot.UpdatedAt.HasValue)
            {
                return "等待首次读取";
            }
            double age = (DateTime.Now - snapshot.UpdatedAt.Value).TotalSeconds;
            if (age >= 0 && age < 60)
            {
                return "刚刚更新";
            }
            return snapshot.UpdatedAt.Value.ToString("HH:mm", CultureInfo.InvariantCulture) + " 更新";
        }

        private void DrawSectionHeader(Graphics g, bool scanning, BatterySnapshot snapshot)
        {
            DrawText(g, "输入设备", _fontSection, InkSoft, 20, 99.5f);
            string text = SyncText(snapshot, scanning);
            float width = TextWidth(g, text, _fontSync);
            float right = 316;
            DrawText(g, text, _fontSync, InkMute, right - width, 100f);
            using (SolidBrush dot = new SolidBrush(Color.FromArgb(200, InkMute)))
            {
                g.FillEllipse(dot, right - width - 9.5f, 106f, 4, 4);
            }
        }

        private void DrawPanelShape(Graphics g, string shape, RectangleF rect, Color ink, Color soft)
        {
            if (shape == "high")
            {
                using (Pen pen = new Pen(ink, 1.35f * rect.Width / 16f))
                using (SolidBrush dot = new SolidBrush(ink))
                {
                    g.DrawEllipse(pen, rect.X + 2.3f * rect.Width / 16f, rect.Y + 2.3f * rect.Width / 16f, 11.4f * rect.Width / 16f, 11.4f * rect.Width / 16f);
                    g.FillEllipse(dot, rect.X + 5.9f * rect.Width / 16f, rect.Y + 5.9f * rect.Width / 16f, 4.2f * rect.Width / 16f, 4.2f * rect.Width / 16f);
                }
                return;
            }
            if (shape == "medium")
            {
                using (Pen pen = new Pen(ink, 1.35f * rect.Width / 16f))
                using (SolidBrush dot = new SolidBrush(ink))
                {
                    g.DrawPath(pen, MiniStripForm.RoundedRect(new RectangleF(rect.X + 2.6f * rect.Width / 16f, rect.Y + 2.6f * rect.Width / 16f, 10.8f * rect.Width / 16f, 10.8f * rect.Width / 16f), 3.1f * rect.Width / 16f));
                    g.FillPath(dot, MiniStripForm.RoundedRect(new RectangleF(rect.X + 6f * rect.Width / 16f, rect.Y + 6f * rect.Width / 16f, 4f * rect.Width / 16f, 4f * rect.Width / 16f), 1.1f * rect.Width / 16f));
                }
                return;
            }
            MiniStripForm.DrawStateMark(g, shape, rect, ink, soft);
        }

        private void DrawDeviceCard(Graphics g, int index, string role, float x, float y, float w, float h, DeviceReading device, bool scanning, BatterySnapshot snapshot)
        {
            bool boot = scanning && snapshot != null && !snapshot.UpdatedAt.HasValue && !device.Present;
            bool hasReading = device.Present && device.Percent.HasValue;
            string state = hasReading && !string.IsNullOrEmpty(device.State) ? device.State : BatteryLevels.Unknown;
            string label = (scanning && !hasReading) ? "正在读取" : BatteryLevels.Label(state);
            if (hasReading && device.Stale)
            {
                label += " · 稍旧";
            }

            // Card surface.
            using (GraphicsPath path = MiniStripForm.RoundedRect(new RectangleF(x, y, w, h), 20f))
            using (LinearGradientBrush fill = new LinearGradientBrush(
                new PointF(x, y), new PointF(x + w, y + h),
                Color.FromArgb(19, 255, 250, 241), Color.FromArgb(7, 255, 250, 241)))
            using (Pen border = new Pen(Color.FromArgb(22, 255, 247, 232), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            using (Pen highlight = new Pen(Color.FromArgb(40, 255, 248, 236), 1f))
            {
                g.DrawLine(highlight, x + 24, y + 1, x + w - 24, y + 1);
            }

            // Device icon tile.
            RectangleF tile = new RectangleF(x + 15, y + 14, 50, 50);
            bool dimIcon = !hasReading;
            Color iconColor = dimIcon ? Color.FromArgb(145, 134, 116) : Ink;
            using (GraphicsPath tilePath = index == 0
                ? MiniStripForm.RoundedRect(tile, 16f)
                : EllipsePath(tile))
            using (LinearGradientBrush tileFill = new LinearGradientBrush(
                new PointF(tile.Left, tile.Top), new PointF(tile.Right, tile.Bottom),
                dimIcon ? Color.FromArgb(8, 255, 248, 236) : Color.FromArgb(28, 255, 248, 236),
                dimIcon ? Color.FromArgb(4, 255, 248, 236) : Color.FromArgb(7, 255, 248, 236)))
            {
                g.FillPath(tileFill, tilePath);
                if (dimIcon)
                {
                    using (Pen dashed = new Pen(Color.FromArgb(28, 255, 247, 232), 1f))
                    {
                        dashed.DashStyle = DashStyle.Dash;
                        dashed.DashPattern = new float[] { 2.2f, 2.2f };
                        g.DrawPath(dashed, tilePath);
                    }
                }
                else
                {
                    using (Pen tileBorder = new Pen(Color.FromArgb(22, 255, 247, 232), 1f))
                    {
                        g.DrawPath(tileBorder, tilePath);
                    }
                }
            }
            RectangleF glyph = new RectangleF(tile.X + 11, tile.Y + 11, 28, 28);
            if (index == 0) MiniStripForm.DrawKeyboardIcon(g, glyph, iconColor);
            else MiniStripForm.DrawMouseIcon(g, glyph, iconColor);

            // Text meta.
            float metaX = x + 75;
            float kickerY = y + 17.5f;
            Color roleColor = dimIcon ? InkMute : Ink;
            DrawText(g, role == "keyboard" ? "键盘" : "鼠标", _fontRole, roleColor, metaX, kickerY);
            float cursorX = metaX + TextWidth(g, role == "keyboard" ? "键盘" : "鼠标", _fontRole) + 4.5f;
            DrawText(g, "/", _fontSlash, InkMute, cursorX, kickerY + 1f);
            cursorX += TextWidth(g, "/", _fontSlash) + 5f;
            string brand = device.Present ? (device.Brand ?? "") : "";
            brand = string.IsNullOrEmpty(brand) ? (role == "keyboard" ? "KEYBOARD" : "MOUSE") : brand.ToUpperInvariant();
            float readingRight = x + w - 15;
            float metaRight = readingRight - 80;
            DrawTracked(g, brand, _fontBrand, InkMute, cursorX, kickerY + 1.7f, 1.25f, metaRight);

            string name;
            if (!device.Present)
            {
                name = boot ? "正在识别…" : (role == "keyboard" ? "未检测到键盘" : "未检测到鼠标");
            }
            else
            {
                name = string.IsNullOrEmpty(device.Name) ? "正在识别设备…" : device.Name;
            }
            DrawEllipsis(g, name, _fontName, device.Present ? InkSoft : (boot ? InkSoft : InkMute),
                new RectangleF(metaX, y + 33f, metaRight - metaX, 18f), StringAlignment.Near);

            // Big percentage at the right.
            string number = hasReading ? device.Percent.Value.ToString(CultureInfo.InvariantCulture) : "--";
            SizeF numberSize = Measure(g, number, _fontNumber);
            float signW = hasReading ? TextWidth(g, "%", _fontSign) : 0f;
            float numberAdvance = Math.Max(1f, numberSize.Width - 3.2f);
            float totalReadW = numberAdvance + (hasReading ? signW + 1.2f : 0f);
            float numX = readingRight - totalReadW;
            DrawText(g, number, _fontNumber, hasReading ? Ink : InkMute, numX, y + 5.8f);
            if (hasReading)
            {
                DrawText(g, "%", _fontSign, InkSoft, numX + numberAdvance + 1.2f, y + 29f);
                if (state == BatteryLevels.Charging)
                {
                    float cx = readingRight - 3f;
                    float cy = y + 14.5f;
                    using (SolidBrush flagFill = new SolidBrush(Color.FromArgb(245, 246, 238, 225)))
                    using (Pen flagBorder = new Pen(Color.FromArgb(56, 255, 255, 255), 1f))
                    {
                        g.FillEllipse(flagFill, cx - 9.5f, cy - 9.5f, 19, 19);
                        g.DrawEllipse(flagBorder, cx - 9.5f, cy - 9.5f, 19, 19);
                    }
                    DrawPanelShape(g, "bolt", new RectangleF(cx - 5.2f, cy - 5.4f, 11f, 11f), Color.FromArgb(27, 21, 15), Color.FromArgb(27, 21, 15));
                }
            }

            // Ten-cell segmented meter.
            float meterX = x + 15;
            float meterY = y + 77;
            float meterW = w - 30;
            float gap = 4;
            float cellW = (meterW - gap * 9) / 10f;
            float radius = role == "mouse" ? 4f : 2.5f;
            for (int i = 0; i < 10; i++)
            {
                RectangleF cell = new RectangleF(meterX + i * (cellW + gap), meterY, cellW, 8);
                using (GraphicsPath cellPath = MiniStripForm.RoundedRect(cell, radius, radius))
                {
                    if (!hasReading)
                    {
                        using (Pen outline = new Pen(Color.FromArgb(28, 255, 247, 232), 1f))
                        {
                            g.DrawPath(outline, cellPath);
                        }
                        continue;
                    }
                    using (SolidBrush track = new SolidBrush(Color.FromArgb(20, 255, 247, 232)))
                    {
                        g.FillPath(track, cellPath);
                    }
                    float fraction = Math.Max(0f, Math.Min(1f, (device.Percent.Value - i * 10) / 10f));
                    if (fraction <= 0f)
                    {
                        continue;
                    }
                    RectangleF fillRect = new RectangleF(cell.X, cell.Y, Math.Max(1.5f, cell.Width * fraction), cell.Height);
                    using (GraphicsPath fillPath = MiniStripForm.RoundedRect(fillRect, radius, radius))
                    using (LinearGradientBrush fill = new LinearGradientBrush(
                        new PointF(0, cell.Y), new PointF(0, cell.Bottom),
                        Color.FromArgb(255, 250, 242), Color.FromArgb(217, 204, 182)))
                    {
                        g.FillPath(fill, fillPath);
                        if (state == BatteryLevels.Low || state == BatteryLevels.Critical)
                        {
                            GraphicsState meterState = g.Save();
                            g.SetClip(fillPath);
                            using (Pen hatch = new Pen(Color.FromArgb(82, 26, 19, 12), 1.6f))
                            {
                                for (float hx = fillRect.Left - 10; hx < fillRect.Right + 8; hx += 4.5f)
                                {
                                    g.DrawLine(hatch, hx, cell.Bottom + 1, hx + 7, cell.Top - 1);
                                }
                            }
                            g.Restore(meterState);
                        }
                    }
                }
            }

            // State chip and source note.
            RectangleF chip = new RectangleF(x + 15, y + 95, 10, 22);
            float labelW = TextWidth(g, label, _fontChip);
            chip.Width = 6 + 14 + 5 + labelW + 8;
            Color chipText = state == BatteryLevels.Unknown ? InkMute : (state == BatteryLevels.Critical ? Ink : InkSoft);
            int chipFillAlpha = state == BatteryLevels.Critical ? 30 : (state == BatteryLevels.Low ? 16 : (state == BatteryLevels.Unknown ? 0 : 10));
            int chipBorderAlpha = state == BatteryLevels.Critical ? 62 : (state == BatteryLevels.Low ? 34 : (state == BatteryLevels.Unknown ? 28 : 18));
            using (GraphicsPath chipPath = MiniStripForm.RoundedRect(chip, 7f))
            {
                if (chipFillAlpha > 0)
                {
                    using (SolidBrush chipFill = new SolidBrush(Color.FromArgb(chipFillAlpha, 255, 247, 232)))
                    {
                        g.FillPath(chipFill, chipPath);
                    }
                }
                using (Pen chipBorder = new Pen(Color.FromArgb(chipBorderAlpha, 255, 247, 232), 1f))
                {
                    if (state == BatteryLevels.Unknown)
                    {
                        chipBorder.DashStyle = DashStyle.Dash;
                        chipBorder.DashPattern = new float[] { 2.2f, 2.2f };
                    }
                    g.DrawPath(chipBorder, chipPath);
                }
            }
            RectangleF shapeRect = new RectangleF(chip.X + 6, chip.Y + 4, 14, 14);
            string shape;
            if (!hasReading) shape = "unknown";
            else if (device.Stale && (state == BatteryLevels.High || state == BatteryLevels.Medium)) shape = "clock";
            else if (state == BatteryLevels.Charging) shape = "bolt";
            else shape = state;
            Color shapeColor = state == BatteryLevels.Unknown ? InkMute : Ink;
            DrawPanelShape(g, shape, shapeRect, shapeColor, shapeColor);
            DrawText(g, label, _fontChip, chipText, chip.X + 25, chip.Y + 3.4f);

            string note;
            if (device.Stale)
            {
                note = string.IsNullOrEmpty(device.Note) ? "读数可能已过期" : device.Note;
            }
            else if (!device.Present)
            {
                note = boot ? "正在读取接收器" : (role == "keyboard" ? "连接兼容的无线键盘后自动读取" : "连接兼容的无线鼠标后自动读取");
            }
            else if (!device.Percent.HasValue)
            {
                note = string.IsNullOrEmpty(device.Note) ? "已找到设备 · 等待电量" : device.Note;
            }
            else
            {
                note = string.IsNullOrEmpty(device.Source) ? "设备上报" : device.Source;
            }
            RectangleF noteRect = new RectangleF(chip.Right + 8, y + 99f, Math.Max(10, readingRight - chip.Right - 8), 16);
            DrawEllipsis(g, note, _fontSmall, device.Stale ? InkSoft : InkMute, noteRect, StringAlignment.Far);
        }

        private static GraphicsPath EllipsePath(RectangleF rect)
        {
            GraphicsPath path = new GraphicsPath();
            path.AddEllipse(rect);
            return path;
        }

        private void DrawLegend(Graphics g)
        {
            RectangleF box = new RectangleF(20, 412, 296, 64);
            using (GraphicsPath path = MiniStripForm.RoundedRect(box, 16f))
            using (LinearGradientBrush fill = new LinearGradientBrush(
                new PointF(0, box.Top), new PointF(0, box.Bottom),
                Color.FromArgb(9, 255, 249, 238), Color.FromArgb(4, 255, 249, 238)))
            using (Pen border = new Pen(Line, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            DrawText(g, "形状刻度", _fontLegendHead, InkSoft, 32, 419.5f);
            string sub = "SHAPE = LEVEL";
            DrawTracked(g, sub, _fontBrand, InkMute, 304 - TrackedWidth(g, sub, _fontBrand, 1.5f), 421.5f, 1.5f, 304);

            string[] shapes = new string[] { "high", "medium", "low", "critical" };
            string[] labels = new string[] { "充足", "尚可", "偏低", "耗尽" };
            string[] ranges = new string[] { "61–100", "26–60", "11–25", "0–10" };
            for (int i = 0; i < 4; i++)
            {
                float itemX = 32 + i * 66;
                DrawPanelShape(g, shapes[i], new RectangleF(itemX, 443f, 15, 15), Color.FromArgb(238, Ink), Ink);
                DrawText(g, labels[i], _fontLegendLabel, InkSoft, itemX + 20, 440.4f);
                DrawText(g, ranges[i], _fontLegendRange, InkMute, itemX + 20, 453f);
            }
        }

        private void DrawPreferences(Graphics g, bool scanning)
        {
            using (Pen separator = new Pen(Line, 1f))
            {
                g.DrawLine(separator, 20, 511.5f, 316, 511.5f);
            }

            bool autoOn = _config.AutoStart;
            RectangleF track = new RectangleF(20, 527, 26, 15);
            using (GraphicsPath path = MiniStripForm.RoundedRect(track, 7.5f))
            using (SolidBrush fill = new SolidBrush(autoOn ? Color.FromArgb(235, 243, 235, 220) : Color.FromArgb(23, 255, 247, 232)))
            using (Pen border = new Pen(autoOn ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(28, 255, 247, 232), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            using (SolidBrush thumb = new SolidBrush(autoOn ? Color.FromArgb(32, 25, 15) : InkMute))
            {
                g.FillEllipse(thumb, autoOn ? 34.5f : 23.5f, 530f, 9, 9);
            }
            DrawText(g, "开机自启", _fontToggle, autoOn ? Ink : InkSoft, 53, 522.8f);
            DrawTextRight(g, "按 Esc 或点击小条收起", _fontSmall, InkMute, 316, 525.4f);

            DrawText(g, "自动刷新", _fontToggle, InkMute, 20, 558f);
            RectangleF seg = new RectangleF(147, 552, 101, 28);
            using (GraphicsPath path = MiniStripForm.RoundedRect(seg, 9f))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(48, 0, 0, 0)))
            using (Pen border = new Pen(Color.FromArgb(14, 255, 247, 232), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            int[] intervals = new int[] { 15, 30, 60 };
            HotZone[] zones = new HotZone[] { HotZone.Interval15, HotZone.Interval30, HotZone.Interval60 };
            for (int i = 0; i < 3; i++)
            {
                RectangleF button = new RectangleF(149 + i * 33, 554, 31, 24);
                bool active = _config.PollInterval == intervals[i];
                if (active)
                {
                    using (GraphicsPath path = MiniStripForm.RoundedRect(button, 7f))
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(236, 243, 235, 220)))
                    {
                        g.FillPath(fill, path);
                    }
                }
                else if (_hot == zones[i])
                {
                    using (GraphicsPath path = MiniStripForm.RoundedRect(button, 7f))
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(16, 255, 247, 232)))
                    {
                        g.FillPath(fill, path);
                    }
                }
                using (SolidBrush brush = new SolidBrush(active ? Color.FromArgb(32, 25, 15) : (_hot == zones[i] ? Ink : InkMute)))
                using (StringFormat format = new StringFormat())
                {
                    format.Alignment = StringAlignment.Center;
                    format.LineAlignment = StringAlignment.Center;
                    g.DrawString(intervals[i] + "s", active ? _fontSegActive : _fontSeg, brush, new RectangleF(button.X, button.Y - 0.6f, button.Width, button.Height), format);
                }
            }

            RectangleF refresh = new RectangleF(256, 552, 60, 28);
            bool refreshHover = _hot == HotZone.Refresh;
            using (GraphicsPath path = MiniStripForm.RoundedRect(refresh, 9f))
            using (SolidBrush fill = new SolidBrush(refreshHover ? Color.FromArgb(20, 255, 247, 232) : Color.FromArgb(8, 255, 247, 232)))
            using (Pen border = new Pen(refreshHover ? LineStrong : LineStrong, 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            string refreshText = scanning ? "读取中" : "刷新";
            float refreshTextW = TextWidth(g, refreshText, _fontRefresh);
            float groupW = 14 + 4 + refreshTextW;
            float startX = refresh.X + (refresh.Width - groupW) / 2f;
            Color refreshColor = scanning ? InkMute : (refreshHover ? Ink : InkSoft);
            DrawRefreshIcon(g, new RectangleF(startX, refresh.Y + 7f, 14, 14), refreshColor);
            DrawText(g, refreshText, _fontRefresh, refreshColor, startX + 18, refresh.Y + 6.3f);
        }

        private static void DrawRefreshIcon(Graphics g, RectangleF rect, Color color)
        {
            using (Pen pen = new Pen(color, 1.55f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                RectangleF arc = new RectangleF(rect.X + 2.2f, rect.Y + 2.2f, rect.Width - 4.4f, rect.Height - 4.4f);
                g.DrawArc(pen, arc, -50f, 285f);
                double endAngle = (225f) * Math.PI / 180.0;
                float cx = arc.X + arc.Width / 2f;
                float cy = arc.Y + arc.Height / 2f;
                float tx = cx + (float)Math.Cos(endAngle) * arc.Width / 2f;
                float ty = cy + (float)Math.Sin(endAngle) * arc.Height / 2f;
                g.DrawLine(pen, tx, ty, tx - 4.2f, ty - 0.3f);
                g.DrawLine(pen, tx, ty, tx + 0.4f, ty - 4.2f);
            }
        }

        private void DrawFooter(Graphics g)
        {
            using (Pen separator = new Pen(Line, 1f))
            {
                g.DrawLine(separator, 20, 596, 316, 596);
            }
            DrawText(g, "只读电量 · 不记录输入", _fontFooter, InkMute, 20, 600.5f);
            bool hover = _hot == HotZone.Quit;
            Color color = hover ? Ink : InkMute;
            float textW = TextWidth(g, "退出", _fontFooter);
            float groupW = 12 + 4 + textW;
            float startX = 316 - groupW;
            DrawPowerIcon(g, new RectangleF(startX, 603.3f, 12, 12), color);
            DrawText(g, "退出", _fontFooter, color, startX + 16, 600.5f);
        }

        private static void DrawPowerIcon(Graphics g, RectangleF rect, Color color)
        {
            using (Pen pen = new Pen(color, 1.35f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                RectangleF arc = new RectangleF(rect.X + 2f, rect.Y + 2.4f, rect.Width - 4f, rect.Height - 4f);
                g.DrawArc(pen, arc, -60f, 300f);
                g.DrawLine(pen, rect.X + rect.Width / 2f, rect.Y + 0.7f, rect.X + rect.Width / 2f, rect.Y + 6.2f);
            }
        }

        private void DrawToast(Graphics g)
        {
            if (string.IsNullOrEmpty(_toastText))
            {
                return;
            }
            SizeF size = Measure(g, _toastText, _fontToast);
            float w = Math.Min(296, size.Width + 24);
            float h = 29;
            float x = (PanelW - w) / 2f;
            float y = 521;
            using (GraphicsPath shadow = MiniStripForm.RoundedRect(new RectangleF(x + 1, y + 2.5f, w, h), 10f))
            using (SolidBrush shadowFill = new SolidBrush(Color.FromArgb(72, 0, 0, 0)))
            {
                g.FillPath(shadowFill, shadow);
            }
            using (GraphicsPath path = MiniStripForm.RoundedRect(new RectangleF(x, y, w, h), 10f))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(245, 246, 239, 228)))
            using (Pen border = new Pen(Color.FromArgb(50, 255, 255, 255), 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(33, 26, 17)))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(_toastText, _fontToast, brush, new RectangleF(x, y - 0.5f, w, h), format);
            }
        }

        // ------------------------------------------------------------------
        // Panel input
        // ------------------------------------------------------------------

        private PointF ToLogical(Point client)
        {
            return new PointF(client.X / _scale, client.Y / _scale);
        }

        private HotZone HotAt(PointF p)
        {
            if (p.X >= 283 && p.X <= 319 && p.Y >= 17 && p.Y <= 51) return HotZone.Collapse;
            if (p.X >= 16 && p.X <= 140 && p.Y >= 519 && p.Y <= 550) return HotZone.AutoStart;
            for (int i = 0; i < 3; i++)
            {
                if (p.X >= 147 + i * 33 && p.X <= 180 + i * 33 && p.Y >= 551 && p.Y <= 581)
                {
                    return i == 0 ? HotZone.Interval15 : (i == 1 ? HotZone.Interval30 : HotZone.Interval60);
                }
            }
            if (p.X >= 253 && p.X <= 319 && p.Y >= 550 && p.Y <= 582) return HotZone.Refresh;
            if (p.X >= 268 && p.X <= 319 && p.Y >= 596 && p.Y <= 626) return HotZone.Quit;
            return HotZone.None;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_isExpanded)
            {
                return;
            }
            HotZone next = HotAt(ToLogical(e.Location));
            if (next != _hot)
            {
                _hot = next;
                Cursor = next == HotZone.None ? Cursors.Default : Cursors.Hand;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hot != HotZone.None)
            {
                _hot = HotZone.None;
                Cursor = Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!_isExpanded || e.Button != MouseButtons.Left)
            {
                return;
            }
            HotZone zone = HotAt(ToLogical(e.Location));
            if (zone == HotZone.None)
            {
                return;
            }
            switch (zone)
            {
                case HotZone.Collapse:
                    ClosePanel();
                    break;
                case HotZone.AutoStart:
                    HandleSetting("autoStart", !_config.AutoStart);
                    break;
                case HotZone.Interval15:
                    HandleSetting("pollInterval", 15);
                    break;
                case HotZone.Interval30:
                    HandleSetting("pollInterval", 30);
                    break;
                case HotZone.Interval60:
                    HandleSetting("pollInterval", 60);
                    break;
                case HotZone.Refresh:
                    BeginManualRefresh();
                    break;
                case HotZone.Quit:
                    ExitApplication();
                    break;
            }
        }

        // ------------------------------------------------------------------
        // Geometry and DPI
        // ------------------------------------------------------------------

        private void RefreshScale()
        {
            try
            {
                uint dpi = IsHandleCreated ? GetDpiForWindow(Handle) : 0;
                _scale = dpi > 0 ? dpi / 96f : 1f;
            }
            catch
            {
                _scale = 1f;
            }
            if (_scale < 0.5f || _scale > 4f)
            {
                _scale = 1f;
            }
        }

        private Size PanelSize()
        {
            return new Size((int)Math.Round(PanelW * _scale), (int)Math.Round(PanelH * _scale));
        }

        private Rectangle ClampPanelToWorkArea(Rectangle rect, int margin)
        {
            Rectangle work;
            try
            {
                work = Screen.FromRectangle(rect).WorkingArea;
            }
            catch
            {
                work = Screen.PrimaryScreen.WorkingArea;
            }
            int maxW = Math.Max((int)Math.Round(220 * _scale), work.Width - margin * 2);
            int maxH = Math.Max((int)Math.Round(220 * _scale), work.Height - margin * 2);
            if (rect.Width > maxW) rect.Width = maxW;
            if (rect.Height > maxH) rect.Height = maxH;
            int left = work.Left + margin;
            int top = work.Top + margin;
            int maxX = Math.Max(left, work.Right - margin - rect.Width);
            int maxY = Math.Max(top, work.Bottom - margin - rect.Height);
            rect.X = Math.Max(left, Math.Min(maxX, rect.X));
            rect.Y = Math.Max(top, Math.Min(maxY, rect.Y));
            return rect;
        }

        private Rectangle GetPanelBounds(Size size)
        {
            int margin = (int)Math.Round(EdgeMargin * _scale);
            if (_config.HasPanelPosition)
            {
                return ClampPanelToWorkArea(new Rectangle(_config.PanelX, _config.PanelY, size.Width, size.Height), margin);
            }

            // Default: directly above the strip/weather area at the left end of
            // the taskbar, rather than at the right edge of the screen.
            StripPlacement strip = TaskbarLocator.Locate(MiniStripForm.LogicalWidth, MiniStripForm.LogicalHeight);
            if (strip != null)
            {
                int gap = (int)Math.Round(6 * _scale);
                int x = strip.Bounds.Left;
                int y = strip.Bounds.Top - size.Height - gap;
                if (strip.Floating)
                {
                    y = strip.Bounds.Top - size.Height - (int)Math.Round(8 * _scale);
                }
                return ClampPanelToWorkArea(new Rectangle(x, y, size.Width, size.Height), margin);
            }

            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            return ClampPanelToWorkArea(new Rectangle(work.Left + margin, work.Bottom - margin - size.Height, size.Width, size.Height), margin);
        }

        private void ApplyLayoutBounds(Size size, float radiusLogical)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            Rectangle target = GetPanelBounds(size);
            SetWindowPos(Handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            ApplyRegion(target.Width, target.Height, radiusLogical);
        }

        private void PersistPanelPosition()
        {
            if (!_isExpanded || !IsHandleCreated || _exiting)
            {
                return;
            }
            int margin = (int)Math.Round(EdgeMargin * _scale);
            Rectangle current = Bounds;
            Rectangle clamped = ClampPanelToWorkArea(current, margin);
            if (clamped != current)
            {
                SetWindowPos(Handle, IntPtr.Zero, clamped.X, clamped.Y, clamped.Width, clamped.Height,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            }
            _config.PanelX = clamped.X;
            _config.PanelY = clamped.Y;
            _config.HasPanelPosition = true;
            _config.Save();
            Log.Info("Panel moved to " + clamped.X + "," + clamped.Y + " (saved)");
        }

        private void ResetPanelPosition()
        {
            _config.HasPanelPosition = false;
            _config.PanelX = 0;
            _config.PanelY = 0;
            _config.Save();
            if (_isExpanded && IsHandleCreated)
            {
                RefreshScale();
                ApplyLayoutBounds(PanelSize(), PanelRadius);
                ShowPanelToast("面板已恢复默认位置");
                Invalidate();
            }
            Log.Info("Panel position reset to default (above the strip)");
        }

        private void ApplyLayoutWithoutAnimation()
        {
            RefreshScale();
            ApplyLayoutBounds(PanelSize(), PanelRadius);
            if (_isExpanded)
            {
                Invalidate();
            }
        }

        private void ApplyRegion(int width, int height, float radiusLogical)
        {
            try
            {
                int radius = (int)Math.Round(radiusLogical * _scale);
                IntPtr rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
                if (rgn == IntPtr.Zero)
                {
                    return;
                }
                if (SetWindowRgn(Handle, rgn, true) == 0)
                {
                    DeleteObject(rgn);
                }
            }
            catch
            {
            }
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated)
            {
                return;
            }
            PostUi(new Action(ApplyLayoutWithoutAnimation));
        }

        // ------------------------------------------------------------------
        // Tray icon and native actions
        // ------------------------------------------------------------------

        private void BuildTrayIcon()
        {
            _trayMenu = new ContextMenuStrip();
            _togglePanelItem = new ToolStripMenuItem();
            _togglePanelItem.Font = new Font(_trayMenu.Font, FontStyle.Bold);
            _togglePanelItem.Click += delegate { TogglePanel(); };
            _trayMenu.Items.Add(_togglePanelItem);

            ToolStripMenuItem refreshItem = new ToolStripMenuItem("立即刷新");
            refreshItem.Click += delegate { BeginManualRefresh(); };
            _trayMenu.Items.Add(refreshItem);
            _trayMenu.Items.Add(new ToolStripSeparator());

            _autoStartItem = new ToolStripMenuItem("开机自启");
            _autoStartItem.Click += delegate
            {
                HandleSetting("autoStart", !_config.AutoStart);
                Invalidate();
            };
            _trayMenu.Items.Add(_autoStartItem);

            ToolStripMenuItem intervalMenu = new ToolStripMenuItem("自动刷新间隔");
            int[] intervals = new int[] { 15, 30, 60 };
            foreach (int seconds in intervals)
            {
                int chosen = seconds;
                ToolStripMenuItem item = new ToolStripMenuItem(chosen + " 秒");
                item.Click += delegate { SetIntervalFromTray(chosen); };
                intervalMenu.DropDownItems.Add(item);
                _intervalItems[chosen] = item;
            }
            _trayMenu.Items.Add(intervalMenu);

            ToolStripMenuItem resetPositionItem = new ToolStripMenuItem("恢复面板默认位置");
            resetPositionItem.Click += delegate { ResetPanelPosition(); };
            _trayMenu.Items.Add(resetPositionItem);
            _trayMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出电量侧栏");
            exitItem.Click += delegate { ExitApplication(); };
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _appIcon ?? SystemIcons.Application;
            _trayIcon.Text = "电量侧栏";
            _trayIcon.ContextMenuStrip = _trayMenu;
            _trayIcon.Visible = true;
            _trayIcon.MouseClick += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.Clicks == 1)
                {
                    TogglePanel();
                }
            };
        }

        private void ShowTrayMenuAt(Point screenPoint)
        {
            if (_trayMenu == null || _exiting)
            {
                return;
            }
            try
            {
                _trayMenu.Show(screenPoint);
            }
            catch (Exception ex)
            {
                Log.Info("Tray menu show failed: " + ex.Message);
            }
        }

        private void UpdateTrayMenu()
        {
            if (_togglePanelItem != null)
            {
                _togglePanelItem.Text = _isExpanded ? "收起电量面板" : "打开电量面板";
            }
            if (_autoStartItem != null)
            {
                _autoStartItem.Checked = _config.AutoStart;
            }
            foreach (KeyValuePair<int, ToolStripMenuItem> pair in _intervalItems)
            {
                pair.Value.Checked = pair.Key == _config.PollInterval;
            }
        }

        private void UpdateTraySummary()
        {
            if (_trayIcon == null)
            {
                return;
            }
            try
            {
                BatterySnapshot snapshot = _service.GetSnapshot();
                string keyboard = "键盘 --";
                string mouse = "鼠标 --";
                foreach (DeviceReading d in snapshot.Devices)
                {
                    string text = (d.Role == "keyboard" ? "键盘 " : "鼠标 ") +
                                  (d.Present && d.Percent.HasValue ? d.Percent.Value + "%" : "未读取");
                    if (d.Role == "keyboard") keyboard = text;
                    if (d.Role == "mouse") mouse = text;
                }
                string tip = "电量侧栏 · " + keyboard + " · " + mouse;
                if (tip.Length > 63)
                {
                    tip = tip.Substring(0, 63);
                }
                _trayIcon.Text = tip;
            }
            catch
            {
            }
        }

        public void ShowFromSecondInstance()
        {
            PostUi(new Action(OpenPanel));
        }

        public void RequestExitFromSignal()
        {
            PostUi(new Action(ExitApplication));
        }

        private void SetIntervalFromTray(int seconds)
        {
            _config.PollInterval = AppConfig.NormalizeInterval(seconds);
            _config.Save();
            UpdateTrayMenu();
            _service.RequestRefresh();
            if (_isExpanded)
            {
                ShowPanelToast("自动刷新间隔设为 " + _config.PollInterval + " 秒");
                Invalidate();
            }
        }

        private void OnServiceLowBattery(string role, int percent)
        {
            if (IsDisposed)
            {
                return;
            }
            PostUi(new Action(delegate { ShowLowBatteryBalloon(role, percent); }));
        }

        private void ShowLowBatteryBalloon(string role, int percent)
        {
            if (IsDisposed || _trayIcon == null || !_trayIcon.Visible)
            {
                return;
            }
            BatterySnapshot snapshot = _service.GetSnapshot();
            DeviceReading device = snapshot.Devices.FirstOrDefault(d => d.Role == role);
            string label = role == "keyboard" ? "键盘" : "鼠标";
            string name = device != null && !string.IsNullOrEmpty(device.Name)
                ? ((device.Brand ?? "") + " " + device.Name).Trim()
                : label;
            string title = label + "电量偏低";
            string text = name + " 剩余 " + percent + "%。建议及时充电。";
            try
            {
                _trayIcon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
            }
            catch
            {
            }
        }

        private void ExitApplication()
        {
            if (_exiting)
            {
                return;
            }
            _exiting = true;
            Log.Info("Exit requested");
            try
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            }
            catch
            {
            }
            _isExpanded = false;
            if (_refreshSafetyTimer != null)
            {
                _refreshSafetyTimer.Stop();
                _refreshSafetyTimer.Dispose();
                _refreshSafetyTimer = null;
            }
            if (_toastTimer != null)
            {
                _toastTimer.Stop();
                _toastTimer.Dispose();
                _toastTimer = null;
            }
            try
            {
                _service.Dispose();
            }
            catch
            {
            }
            try
            {
                if (_miniStrip != null)
                {
                    _miniStrip.Hide();
                    _miniStrip.Dispose();
                    _miniStrip = null;
                }
            }
            catch
            {
            }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            }
            catch
            {
            }
            try
            {
                if (_trayMenu != null)
                {
                    _trayMenu.Dispose();
                    _trayMenu = null;
                }
            }
            catch
            {
            }
            try
            {
                _dispatcher.Dispose();
            }
            catch
            {
            }
            Application.ExitThread();
        }
    }
}
