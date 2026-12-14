using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Forms;

namespace BatteryBar
{
    /// <summary>Where the compact strip should sit, in physical screen pixels.</summary>
    public sealed class StripPlacement
    {
        public Rectangle Bounds;
        public float Scale;
        public bool Floating;
        public bool TaskbarHorizontal;
    }

    /// <summary>
    /// Places the strip right next to the Windows 11 weather widget at the left
    /// end of the taskbar. Weather and button positions come from UI Automation;
    /// if the left side is occupied (e.g. left-aligned Windows 10 taskbar) it
    /// falls back to the free space just left of the system tray. If the taskbar
    /// is vertical, auto-hidden, crowded, or covered by a full-screen app, the
    /// strip hides or uses a small floating fallback above the taskbar.
    /// </summary>
    public static class TaskbarLocator
    {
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

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        private static IntPtr _uiaTaskbar;
        private static Rectangle _uiaTaskbarRect;
        private static DateTime _uiaFetchedUtc = DateTime.MinValue;
        private static Rectangle _uiaWeatherRect = Rectangle.Empty;
        private static List<Rectangle> _uiaButtons = new List<Rectangle>();
        private static bool _uiaSuccess;

        private static void RefreshAutomationRects(IntPtr taskbar, Rectangle taskbarRect)
        {
            if (taskbar == _uiaTaskbar && taskbarRect == _uiaTaskbarRect &&
                (DateTime.UtcNow - _uiaFetchedUtc).TotalSeconds < 8)
            {
                return;
            }
            bool sameGeometry = taskbar == _uiaTaskbar && taskbarRect == _uiaTaskbarRect;
            List<Rectangle> buttons = new List<Rectangle>();
            Rectangle weather = Rectangle.Empty;
            bool success = false;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(taskbar);
                if (root != null)
                {
                    AutomationElementCollection found = root.FindAll(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                    for (int i = 0; i < found.Count; i++)
                    {
                        AutomationElement element = found[i];
                        System.Windows.Rect bounds = element.Current.BoundingRectangle;
                        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                        {
                            continue;
                        }
                        Rectangle rect = Rectangle.FromLTRB(
                            (int)Math.Round(bounds.Left), (int)Math.Round(bounds.Top),
                            (int)Math.Round(bounds.Right), (int)Math.Round(bounds.Bottom));
                        if (!rect.IntersectsWith(taskbarRect) || rect.Width > taskbarRect.Width / 2)
                        {
                            continue;
                        }
                        string automationId = element.Current.AutomationId ?? "";
                        string name = element.Current.Name ?? "";
                        bool isWidgets = automationId.IndexOf("Widgets", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         (name.IndexOf("Widgets", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                          name.IndexOf("°", StringComparison.Ordinal) >= 0);
                        if (isWidgets)
                        {
                            weather = rect;
                        }
                        else
                        {
                            buttons.Add(rect);
                        }
                    }
                    success = true;
                }
            }
            catch
            {
                success = false;
            }
            if (success)
            {
                _uiaTaskbar = taskbar;
                _uiaTaskbarRect = taskbarRect;
                _uiaFetchedUtc = DateTime.UtcNow;
                _uiaButtons = buttons;
                _uiaSuccess = true;
                if (!weather.IsEmpty)
                {
                    _uiaWeatherRect = weather;
                }
                else if (!sameGeometry)
                {
                    // A changed taskbar whose tree has no weather button yet:
                    // forget the old rectangle and retry on the next refresh.
                    _uiaWeatherRect = Rectangle.Empty;
                }
            }
            else
            {
                // UI Automation can be briefly unavailable while Start, Search
                // or Widgets is opening. Keep the last known weather position
                // and button list so the strip never jumps under the weather
                // tile; retry again in about two seconds.
                _uiaFetchedUtc = DateTime.UtcNow.AddSeconds(-6);
                if (!sameGeometry)
                {
                    _uiaWeatherRect = Rectangle.Empty;
                    _uiaButtons = new List<Rectangle>();
                    _uiaSuccess = false;
                }
            }
        }

        private static bool RectToScreen(IntPtr hWnd, out Rectangle rectangle)
        {
            RECT rect;
            if (!GetWindowRect(hWnd, out rect))
            {
                rectangle = Rectangle.Empty;
                return false;
            }
            rectangle = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return rectangle.Width > 0 && rectangle.Height > 0;
        }

        public static StripPlacement Locate(int logicalWidth, int logicalHeight)
        {
            try
            {
                IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
                if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar))
                {
                    return null;
                }

                Rectangle taskbarRect;
                if (!RectToScreen(taskbar, out taskbarRect))
                {
                    return null;
                }

                IntPtr monitor = MonitorFromWindow(taskbar, 2);
                MONITORINFO info = new MONITORINFO();
                info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
                {
                    return null;
                }
                Rectangle monitorRect = Rectangle.FromLTRB(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom);
                Rectangle workRect = Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);

                uint dpi = GetDpiForWindow(taskbar);
                float scale = dpi > 0 ? dpi / 96f : 1f;
                if (scale < 0.5f || scale > 4f)
                {
                    scale = 1f;
                }

                // An auto-hidden taskbar leaves only a one-pixel sliver at the edge.
                if (taskbarRect.Width < (int)Math.Round(20 * scale) ||
                    taskbarRect.Height < (int)Math.Round(16 * scale) ||
                    !taskbarRect.IntersectsWith(monitorRect))
                {
                    return null;
                }

                if (IsFullScreenAppInFront(monitorRect))
                {
                    return null;
                }
                if (IsTaskbarOccludedByApp(taskbar, taskbarRect, monitorRect))
                {
                    return null;
                }
                if (IsNotificationStateFullScreen())
                {
                    return null;
                }

                int width = (int)Math.Round(logicalWidth * scale);
                int height = (int)Math.Round(logicalHeight * scale);
                bool horizontal = taskbarRect.Width >= taskbarRect.Height;
                StripPlacement placement = new StripPlacement();
                placement.Scale = scale;
                placement.TaskbarHorizontal = horizontal;

                if (horizontal)
                {
                    int gap = (int)Math.Round(10 * scale);
                    int y = taskbarRect.Top + (taskbarRect.Height - height) / 2;
                    RefreshAutomationRects(taskbar, taskbarRect);

                    // Preferred: immediately to the right of the weather widget.
                    // Never fall back to the far-left margin here: the far-left
                    // corner is occupied by the weather tile, and putting the
                    // strip there during a transient UIA miss made its icons
                    // appear to vanish after a taskbar click.
                    if (_uiaSuccess && !_uiaWeatherRect.IsEmpty)
                    {
                        int candidateX = _uiaWeatherRect.Right + gap;
                        Rectangle candidate = new Rectangle(candidateX, y, width, height);
                        bool overlaps = false;
                        Rectangle padded = Rectangle.Inflate(candidate, (int)Math.Round(4 * scale), 0);
                        foreach (Rectangle button in _uiaButtons)
                        {
                            if (button.IntersectsWith(padded))
                            {
                                overlaps = true;
                                break;
                            }
                        }
                        if (!overlaps && candidate.Right <= taskbarRect.Right - gap)
                        {
                            placement.Bounds = candidate;
                            placement.Floating = false;
                            return placement;
                        }
                    }

                    // Fallback: the old free gap immediately left of the tray.
                    IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
                    Rectangle trayRect = Rectangle.Empty;
                    bool hasTray = false;
                    if (tray != IntPtr.Zero)
                    {
                        hasTray = RectToScreen(tray, out trayRect);
                    }
                    int trayLeft = hasTray ? trayRect.Left : taskbarRect.Right - (int)Math.Round(320 * scale);
                    int x = trayLeft - width - gap;

                    if (x >= workRect.Left + gap)
                    {
                        placement.Bounds = new Rectangle(x, y, width, height);
                        placement.Floating = false;
                        return placement;
                    }
                }

                placement.Floating = true;
                int margin = (int)Math.Round(12 * scale);
                int floatingX = workRect.Right - margin - width;
                int floatingY = workRect.Bottom - margin - height;
                if (floatingY < workRect.Top + margin)
                {
                    floatingY = workRect.Top + margin;
                }
                placement.Bounds = new Rectangle(floatingX, floatingY, width, height);
                return placement;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsFullScreenAppInFront(Rectangle monitorRect)
        {
            try
            {
                IntPtr foreground = GetForegroundWindow();
                if (foreground == IntPtr.Zero)
                {
                    return false;
                }
                // Start, Search, Task View, Widgets and the taskbar's own flyouts
                // are shell surfaces, not full-screen applications. They must
                // never be a reason to hide the icons.
                if (IsShellWindow(foreground)) return false;

                if (!IsWindowVisible(foreground))
                {
                    return false;
                }
                RECT rect;
                if (!GetWindowRect(foreground, out rect))
                {
                    return false;
                }
                int tolerance = 2;
                return rect.Left <= monitorRect.Left + tolerance &&
                       rect.Top <= monitorRect.Top + tolerance &&
                       rect.Right >= monitorRect.Right - tolerance &&
                       rect.Bottom >= monitorRect.Bottom - tolerance;
            }
            catch
            {
                return false;
            }
        }

        private static bool CoversMonitor(Rectangle rect, Rectangle monitorRect)
        {
            const int tolerance = 2;
            return rect.Left <= monitorRect.Left + tolerance &&
                   rect.Top <= monitorRect.Top + tolerance &&
                   rect.Right >= monitorRect.Right - tolerance &&
                   rect.Bottom >= monitorRect.Bottom - tolerance;
        }

        /// <summary>
        /// True for Explorer and Windows shell surfaces (including UWP apps and
        /// Start/Search/Widgets hosts). Those can be large or even full-monitor
        /// while the user clicks the taskbar, but they are not full-screen apps.
        /// </summary>
        private static bool IsShellWindow(IntPtr hWnd)
        {
            try
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0 || pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id)
                {
                    return true;
                }
                string imagePath = "";
                try
                {
                    using (System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById((int)pid))
                    {
                        imagePath = process.MainModule.FileName ?? "";
                    }
                }
                catch
                {
                }
                if (imagePath.Length == 0)
                {
                    return false;
                }
                string lower = imagePath.ToLowerInvariant();
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
                if (lower.StartsWith(windows + "\\systemapps\\") ||
                    lower.StartsWith(windows + "\\immersivecontrolpanel\\"))
                {
                    return true;
                }
                string file = System.IO.Path.GetFileName(lower);
                return file == "explorer.exe" ||
                       file == "applicationframehost.exe" ||
                       file == "shellexperiencehost.exe" ||
                       file == "startmenuexperiencehost.exe" ||
                       file == "searchhost.exe" ||
                       file == "searchapp.exe" ||
                       file == "textinputhost.exe" ||
                       file == "widgets.exe";
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// A true full-screen game may be borderless or may keep a launcher or
        /// helper as the foreground window. Probe the taskbar centre: if an app
        /// window (not the taskbar or shell) covering the whole monitor is on
        /// top there, the taskbar is hidden behind a full-screen app.
        /// </summary>
        private static bool IsTaskbarOccludedByApp(IntPtr taskbar, Rectangle taskbarRect, Rectangle monitorRect)
        {
            try
            {
                POINT probe = new POINT();
                probe.X = taskbarRect.Left + taskbarRect.Width / 2;
                probe.Y = taskbarRect.Top + taskbarRect.Height / 2;
                IntPtr hit = WindowFromPoint(probe);
                if (hit == IntPtr.Zero)
                {
                    return false;
                }
                IntPtr root = GetAncestor(hit, 2 /* GA_ROOT */);
                if (root == IntPtr.Zero)
                {
                    root = hit;
                }
                if (root == taskbar || IsShellWindow(root) || !IsWindowVisible(root))
                {
                    return false;
                }
                RECT rect;
                if (!GetWindowRect(root, out rect))
                {
                    return false;
                }
                Rectangle window = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
                return CoversMonitor(window, monitorRect);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsNotificationStateFullScreen()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                {
                    // QUNS_BUSY (full-screen app/presentation), QUNS_RUNNING_D3D_FULL_SCREEN,
                    // QUNS_PRESENTATION_MODE. Normal desktop/Search/Widgets report 5.
                    return state == 2 || state == 3 || state == 4;
                }
            }
            catch
            {
            }
            return false;
        }
    }

    /// <summary>
    /// The everyday UI: a tiny per-pixel-alpha window that draws just two device
    /// indicators (keyboard %, mouse %) and no background of its own. It sits in
    /// the taskbar immediately to the left of the system tray, so the real acrylic
    /// taskbar shows through. The optional expanded panel is drawn natively and
    /// never adds a browser process.
    /// </summary>
    public sealed class MiniStripForm : Form
    {
        public const int LogicalWidth = 164;
        public const int LogicalHeight = 48;

        private const int WM_NCHITTEST = 0x0084;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int WM_MOUSELEAVE = 0x02A3;
        private const int HTTRANSPARENT = -1;
        private const int HTCLIENT = 1;
        private const int MA_NOACTIVATE = 3;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int ULW_ALPHA = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TRACKMOUSEEVENT
        {
            public int cbSize;
            public uint dwFlags;
            public IntPtr hwndTrack;
            public uint dwHoverTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr newValue);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        private static extern int GetWindowBand(IntPtr hWnd, out int band);

        private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventDelegate callback, uint processId, uint threadId, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT track);

        private readonly System.Windows.Forms.Timer _placementTimer;
        private readonly Font _numberFont;
        private readonly Font _signFont;
        private DeviceReading _keyboard;
        private DeviceReading _mouse;
        private float _scale = 1f;
        private StripPlacement _placement;
        private bool _floating;
        private bool _started;
        private bool _loggedTaskbarAnchor;
        private IntPtr _foregroundHook;
        private WinEventDelegate _foregroundHookDelegate;
        private DateTime _fastPlacementStart;
        private DateTime _fastPlacementUntil;
        private bool _mouseTracking;
        private int _hover = -1;

        public event Action<Point> ContextMenuRequested;

        public MiniStripForm()
        {
            Text = "BatteryBar mini strip";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;
            ClientSize = new Size(LogicalWidth, LogicalHeight);
            Location = new Point(-32000, -32000);
            BackColor = Color.FromArgb(21, 17, 12);

            _keyboard = BatteryLevels.Absent("keyboard");
            _mouse = BatteryLevels.Absent("mouse");
            _numberFont = CreateUiFont(13.5f, FontStyle.Bold);
            _signFont = CreateUiFont(9.5f, FontStyle.Regular);

            _placementTimer = new System.Windows.Forms.Timer();
            _placementTimer.Interval = 1200;
            _placementTimer.Tick += delegate
            {
                DateTime now = DateTime.UtcNow;
                if (_placementTimer.Interval != 1200 && now >= _fastPlacementUntil)
                {
                    _placementTimer.Interval = 1200;
                }
                else if (_placementTimer.Interval == 16 && now >= _fastPlacementStart.AddSeconds(1.2))
                {
                    _placementTimer.Interval = 80;
                }
                EnsurePlacement();
            };
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_LAYERED | WS_EX_NOACTIVATE;
                // Per-pixel-alpha window: no CS_DROPSHADOW, no standard painting.
                cp.ClassStyle &= ~0x00020000;
                return cp;
            }
        }

        private static Font CreateUiFont(float pixels, FontStyle style)
        {
            string[] families = new string[] { "Bahnschrift SemiBold", "Bahnschrift", "Segoe UI Semibold", "Segoe UI", "Microsoft YaHei UI" };
            foreach (string name in families)
            {
                try
                {
                    Font font = new Font(name, pixels, style, GraphicsUnit.Pixel);
                    if (string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase) || font.FontFamily.Name.IndexOf(name.Split(' ')[0], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return font;
                    }
                    font.Dispose();
                }
                catch
                {
                }
            }
            return new Font(FontFamily.GenericSansSerif, pixels, style, GraphicsUnit.Pixel);
        }

        public void StartStrip()
        {
            if (_started || IsDisposed)
            {
                return;
            }
            _started = true;
            Show();
            EnsurePlacement();
            _placementTimer.Start();
            try
            {
                _foregroundHookDelegate = new WinEventDelegate(OnForegroundChanged);
                // Shell surfaces raise the taskbar into a higher z-band and may
                // re-raise it a few frames later. Poll quickly for a short time
                // after a foreground change so the strip is restored above it
                // without waiting for the normal 1.2 s tick.
                _foregroundHook = SetWinEventHook(0x0003 /* EVENT_SYSTEM_FOREGROUND */, 0x0003,
                    IntPtr.Zero, _foregroundHookDelegate, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
            }
            catch
            {
            }
            Log.Info("Mini strip shown");
        }

        private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime)
        {
            if (!_started || IsDisposed)
            {
                return;
            }
            _fastPlacementStart = DateTime.UtcNow;
            _fastPlacementUntil = _fastPlacementStart.AddSeconds(2.5);
            if (_placementTimer.Interval != 16)
            {
                _placementTimer.Interval = 16;
            }
        }

        public void UpdateSnapshot(BatterySnapshot snapshot)
        {
            if (snapshot == null)
            {
                return;
            }
            foreach (DeviceReading device in snapshot.Devices)
            {
                if (device != null && string.Equals(device.Role, "keyboard", StringComparison.OrdinalIgnoreCase))
                {
                    _keyboard = device.Clone();
                }
                else if (device != null && string.Equals(device.Role, "mouse", StringComparison.OrdinalIgnoreCase))
                {
                    _mouse = device.Clone();
                }
            }
            if (_started)
            {
                RenderAndUpdate();
            }
        }

        private void EnsurePlacement()
        {
            if (!_started || IsDisposed)
            {
                return;
            }

            StripPlacement placement = TaskbarLocator.Locate(LogicalWidth, LogicalHeight);
            if (placement == null)
            {
                if (Visible)
                {
                    Hide();
                    Log.Info("Mini strip hidden (full-screen app or taskbar unavailable)");
                }
                return;
            }

            bool changed = _placement == null ||
                           _placement.Bounds != placement.Bounds ||
                           Math.Abs(_placement.Scale - placement.Scale) > 0.001f ||
                           _floating != placement.Floating;
            _placement = placement;
            _scale = placement.Scale;
            _floating = placement.Floating;

            bool justShown = false;
            bool renderNeeded = false;
            if (!Visible)
            {
                Show();
                justShown = true;
                renderNeeded = true;
                Log.Info("Mini strip restored");
            }

            if (changed)
            {
                _hover = -1;
                renderNeeded = true;
                Bounds = placement.Bounds;
                SetWindowPos(Handle, new IntPtr(-1), placement.Bounds.X, placement.Bounds.Y, placement.Bounds.Width, placement.Bounds.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                Log.Info("Mini strip placed at " + placement.Bounds.X + "," + placement.Bounds.Y + " " +
                         placement.Bounds.Width + "x" + placement.Bounds.Height + " scale=" +
                         placement.Scale.ToString("0.###", CultureInfo.InvariantCulture) +
                         (placement.Floating ? " (floating fallback)" : " (taskbar)"));
            }
            else if (justShown || WindowFromPoint(StripProbePoint()) != Handle)
            {
                // Only re-assert z-order when the strip is not already the top
                // hit at its own centre. Doing it on every fast tick caused the
                // window to be reordered needlessly while Start/Search opened.
                SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            EnsureTaskbarBandAnchor();
            if (renderNeeded)
            {
                // UpdateSnapshot and hover changes already repaint on demand;
                // the placement/z-order ticks must not redraw the layered
                // window 60 times a second.
                RenderAndUpdate();
            }
        }

        private POINT StripProbePoint()
        {
            POINT probe = new POINT();
            probe.X = Bounds.Left + (int)Math.Round(41 * _scale);
            probe.Y = Bounds.Top + Bounds.Height / 2;
            return probe;
        }

        /// <summary>
        /// Windows 11 raises the taskbar into a higher window band while Start,
        /// Search, Quick Settings or the weather panel is active. A normal
        /// topmost window (band 1) cannot stay above that taskbar. Once the
        /// strip is safely on top in the normal band, make the taskbar its
        /// native owner: owned windows follow the owner's band, so the icons
        /// stay visible above the taskbar during those interactions. This is
        /// only attempted while the strip is actually the top hit at its own
        /// centre; if the taskbar is already raised we simply retry later.
        /// </summary>
        private void EnsureTaskbarBandAnchor()
        {
            try
            {
                IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
                if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar))
                {
                    return;
                }
                if (GetWindow(Handle, 4 /* GW_OWNER */) == taskbar)
                {
                    return;
                }
                int taskbarBand;
                if (GetWindowBand(taskbar, out taskbarBand) > 0 && taskbarBand != 1)
                {
                    // Do not touch ownership/z-order while the taskbar is in
                    // its raised shell band; that is exactly when a reorder
                    // would be visible as a flicker.
                    return;
                }
                if (WindowFromPoint(StripProbePoint()) != Handle)
                {
                    return;
                }
                SetWindowLongPtr(Handle, -8 /* GWLP_HWNDPARENT */, taskbar);
                if (GetWindow(Handle, 4) == taskbar && !_loggedTaskbarAnchor)
                {
                    _loggedTaskbarAnchor = true;
                    Log.Info("Mini strip z-order anchored to the taskbar band");
                }
            }
            catch
            {
            }
        }

        private RectangleF ChipRect(int index)
        {
            return new RectangleF(2f + index * 81f, 2f, 79f, 44f);
        }

        private int ChipAt(Point clientPoint)
        {
            if (_scale <= 0)
            {
                return -1;
            }
            float lx = clientPoint.X / _scale;
            float ly = clientPoint.Y / _scale;
            for (int i = 0; i < 2; i++)
            {
                RectangleF rect = ChipRect(i);
                if (lx >= rect.Left && lx <= rect.Right && ly >= rect.Top && ly <= rect.Bottom)
                {
                    return i;
                }
            }
            return -1;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST)
            {
                int lp = unchecked((int)(long)m.LParam);
                int sx = unchecked((short)(lp & 0xFFFF));
                int sy = unchecked((short)((lp >> 16) & 0xFFFF));
                Point client = PointToClient(new Point(sx, sy));
                m.Result = (IntPtr)(ChipAt(client) >= 0 ? HTCLIENT : HTTRANSPARENT);
                return;
            }
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_mouseTracking)
            {
                TRACKMOUSEEVENT track = new TRACKMOUSEEVENT();
                track.cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT));
                track.dwFlags = 0x00000002; // TME_LEAVE
                track.hwndTrack = Handle;
                track.dwHoverTime = 0;
                TrackMouseEvent(ref track);
                _mouseTracking = true;
            }
            int chip = ChipAt(e.Location);
            if (chip != _hover)
            {
                _hover = chip;
                RenderAndUpdate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _mouseTracking = false;
            if (_hover != -1)
            {
                _hover = -1;
                RenderAndUpdate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int chip = ChipAt(e.Location);
            if (chip < 0)
            {
                return;
            }
            if (e.Button == MouseButtons.Left)
            {
                // Deliberately no action: the strip only reacts to the context
                // menu's explicit "打开电量面板" item.
            }
            else if (e.Button == MouseButtons.Right)
            {
                Action<Point> handler = ContextMenuRequested;
                if (handler != null)
                {
                    handler(Cursor.Position);
                }
            }
        }

        // ------------------------------------------------------------------
        // Layered drawing
        // ------------------------------------------------------------------

        private void RenderAndUpdate()
        {
            if (!IsHandleCreated || _placement == null || IsDisposed)
            {
                return;
            }
            int widthPx = _placement.Bounds.Width;
            int heightPx = _placement.Bounds.Height;
            if (widthPx <= 0 || heightPx <= 0)
            {
                return;
            }

            using (Bitmap bitmap = new Bitmap(widthPx, heightPx, PixelFormat.Format32bppPArgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.ScaleTransform(_scale, _scale);

                    if (_floating)
                    {
                        using (GraphicsPath path = RoundedRect(new RectangleF(0.5f, 0.5f, LogicalWidth - 1f, LogicalHeight - 1f), 13f))
                        using (SolidBrush fill = new SolidBrush(Color.FromArgb(238, 25, 20, 14)))
                        using (Pen border = new Pen(Color.FromArgb(58, 255, 244, 224), 1f))
                        {
                            g.FillPath(fill, path);
                            g.DrawPath(border, path);
                        }
                    }

                    DrawChip(g, 0, _keyboard, _hover == 0);
                    DrawChip(g, 1, _mouse, _hover == 1);
                }

                IntPtr screenDc = GetDC(IntPtr.Zero);
                IntPtr memDc = CreateCompatibleDC(screenDc);
                IntPtr hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                IntPtr oldBitmap = SelectObject(memDc, hBitmap);
                try
                {
                    POINT dst = new POINT();
                    dst.X = _placement.Bounds.X;
                    dst.Y = _placement.Bounds.Y;
                    SIZE size = new SIZE();
                    size.cx = widthPx;
                    size.cy = heightPx;
                    POINT src = new POINT();
                    BLENDFUNCTION blend = new BLENDFUNCTION();
                    blend.BlendOp = 0;
                    blend.BlendFlags = 0;
                    blend.SourceConstantAlpha = 255;
                    blend.AlphaFormat = 1; // AC_SRC_ALPHA
                    UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
                }
                finally
                {
                    SelectObject(memDc, oldBitmap);
                    DeleteObject(hBitmap);
                    DeleteDC(memDc);
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        private void DrawChip(Graphics g, int index, DeviceReading device, bool hovered)
        {
            RectangleF slot = ChipRect(index);
            // Per-pixel-alpha layered windows only receive mouse input on pixels
            // that are not fully transparent. A 2/255 base fill keeps the full
            // rounded chip hit-testable while remaining visually invisible; it
            // then brightens to the taskbar-style hover tile.
            using (GraphicsPath hitPath = RoundedRect(slot, 9f))
            using (SolidBrush hitFill = new SolidBrush(Color.FromArgb(hovered ? 24 : 2, 255, 248, 236)))
            {
                g.FillPath(hitFill, hitPath);
                if (hovered)
                using (Pen border = new Pen(Color.FromArgb(20, 255, 248, 236), 1f))
                {
                    g.DrawPath(border, hitPath);
                }
            }

            bool hasReading = device.Present && device.Percent.HasValue;
            string state = string.IsNullOrEmpty(device.State) ? BatteryLevels.Unknown : device.State;
            if (!hasReading)
            {
                state = BatteryLevels.Unknown;
            }
            float alpha = hasReading ? (device.Stale ? 0.84f : 1f) : 0.58f;
            Color ink = Color.FromArgb((int)Math.Round(250 * alpha), 243, 238, 230);
            Color soft = Color.FromArgb((int)Math.Round(215 * alpha), 208, 198, 184);

            string number = hasReading ? device.Percent.Value.ToString(CultureInfo.InvariantCulture) : "--";
            string mark = StateMark(state, device.Stale && hasReading);

            float iconSize = 23f;
            float gap = 4.5f;
            float markSize = 11.5f;
            float markGap = mark != null ? 3.5f : 0f;
            SizeF numberSize = g.MeasureString(number, _numberFont, 1000, StringFormat.GenericTypographic);
            SizeF signSize = hasReading ? g.MeasureString("%", _signFont, 1000, StringFormat.GenericTypographic) : SizeF.Empty;
            float groupWidth = iconSize + gap + numberSize.Width + (hasReading ? signSize.Width + 0.5f : 0f) + markGap + (mark != null ? markSize : 0f);
            float x = slot.X + (slot.Width - groupWidth) / 2f;
            float centerY = slot.Y + slot.Height / 2f;

            if (index == 0)
            {
                DrawKeyboardIcon(g, new RectangleF(x, centerY - iconSize / 2f - 0.2f, iconSize, iconSize), ink);
            }
            else
            {
                DrawMouseIcon(g, new RectangleF(x, centerY - iconSize / 2f - 0.2f, iconSize, iconSize), ink);
            }
            x += iconSize + gap;

            using (SolidBrush inkBrush = new SolidBrush(ink))
            using (SolidBrush softBrush = new SolidBrush(soft))
            {
                float numberY = centerY - numberSize.Height / 2f - 0.5f;
                g.DrawString(number, _numberFont, inkBrush, x, numberY, StringFormat.GenericTypographic);
                x += numberSize.Width;
                if (hasReading)
                {
                    float signY = centerY + 1.3f;
                    g.DrawString("%", _signFont, softBrush, x, signY, StringFormat.GenericTypographic);
                    x += signSize.Width + 0.5f;
                }
                if (mark != null)
                {
                    x += markGap;
                    DrawStateMark(g, mark, new RectangleF(x, centerY - markSize / 2f - 0.2f, markSize, markSize), ink, soft);
                }
            }
        }

        internal static string StateMark(string state, bool stale)
        {
            if (state == BatteryLevels.Charging) return "bolt";
            if (state == BatteryLevels.Full) return "full";
            if (state == BatteryLevels.Critical) return "critical";
            if (state == BatteryLevels.Low) return "low";
            if (state == BatteryLevels.Unknown) return "unknown";
            if (stale) return "clock";
            return null;
        }

        internal static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            float d = radius * 2f;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        internal static GraphicsPath RoundedRect(RectangleF rect, float rx, float ry)
        {
            float dx = rx * 2f;
            float dy = ry * 2f;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(rect.Left, rect.Top, dx, dy, 180f, 90f);
            path.AddArc(rect.Right - dx, rect.Top, dx, dy, 270f, 90f);
            path.AddArc(rect.Right - dx, rect.Bottom - dy, dx, dy, 0f, 90f);
            path.AddArc(rect.Left, rect.Bottom - dy, dx, dy, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        internal static PointF P(float x, float y, RectangleF r, float unit)
        {
            return new PointF(r.X + x * r.Width / unit, r.Y + y * r.Width / unit);
        }

        internal static void DrawKeyboardIcon(Graphics g, RectangleF r, Color color)
        {
            using (Pen pen = new Pen(color, 1.55f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                RectangleF body = new RectangleF(r.X + 3.2f * r.Width / 32f, r.Y + 7.2f * r.Width / 32f,
                    25.6f * r.Width / 32f, 17.6f * r.Width / 32f);
                using (GraphicsPath path = RoundedRect(body, 4.4f * r.Width / 32f))
                {
                    g.DrawPath(pen, path);
                }
                // Two rows of key dashes.
                for (int row = 0; row < 2; row++)
                {
                    float y = 12.1f + row * 3.9f;
                    for (int col = 0; col < 4; col++)
                    {
                        float x1 = 8.8f + col * 4.7f;
                        g.DrawLine(pen, P(x1, y, r, 32f), P(x1 + 1.8f, y, r, 32f));
                    }
                }
                // Space bar.
                g.DrawLine(pen, P(11.6f, 20.2f, r, 32f), P(20.4f, 20.2f, r, 32f));
            }
        }

        internal static void DrawMouseIcon(Graphics g, RectangleF r, Color color)
        {
            using (Pen pen = new Pen(color, 1.55f))
            using (GraphicsPath body = new GraphicsPath())
            using (SolidBrush wheel = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                // Same silhouette as the HTML/SVG mouse symbol.
                body.AddBezier(P(16f, 4.3f, r, 32f), P(11.2f, 4.3f, r, 32f), P(7.9f, 8.0f, r, 32f), P(7.9f, 13.1f, r, 32f));
                body.AddLine(P(7.9f, 13.1f, r, 32f), P(7.9f, 19.1f, r, 32f));
                body.AddBezier(P(7.9f, 19.1f, r, 32f), P(7.9f, 24.2f, r, 32f), P(11.2f, 27.7f, r, 32f), P(16f, 27.7f, r, 32f));
                body.AddBezier(P(16f, 27.7f, r, 32f), P(20.8f, 27.7f, r, 32f), P(24.1f, 24.2f, r, 32f), P(24.1f, 19.1f, r, 32f));
                body.AddLine(P(24.1f, 19.1f, r, 32f), P(24.1f, 13.1f, r, 32f));
                body.AddBezier(P(24.1f, 13.1f, r, 32f), P(24.1f, 8.0f, r, 32f), P(20.8f, 4.3f, r, 32f), P(16f, 4.3f, r, 32f));
                body.CloseFigure();
                g.DrawPath(pen, body);
                g.DrawLine(pen, P(16f, 4.8f, r, 32f), P(16f, 12.5f, r, 32f));
                g.DrawLine(pen, P(8.1f, 12.9f, r, 32f), P(23.9f, 12.9f, r, 32f));
                RectangleF wheelRect = new RectangleF(r.X + 14.55f * r.Width / 32f, r.Y + 8.2f * r.Width / 32f,
                    2.9f * r.Width / 32f, 5.6f * r.Width / 32f);
                using (GraphicsPath wheelPath = RoundedRect(wheelRect, wheelRect.Width / 2f))
                {
                    g.FillPath(wheel, wheelPath);
                }
            }
        }

        internal static void DrawStateMark(Graphics g, string mark, RectangleF r, Color ink, Color soft)
        {
            float u = r.Width / 16f;
            using (Pen pen = new Pen(ink, Math.Max(1.05f, 1.3f * u)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                using (SolidBrush fill = new SolidBrush(ink))
                {
                    if (mark == "bolt")
                    {
                        PointF[] points = new PointF[]
                        {
                            P(8.9f, 1.7f, r, 16f), P(3.6f, 8.8f, r, 16f), P(6.9f, 8.8f, r, 16f),
                            P(6.0f, 14.3f, r, 16f), P(11.4f, 7.0f, r, 16f), P(8.0f, 7.0f, r, 16f)
                        };
                        g.FillPolygon(fill, points);
                        return;
                    }
                    if (mark == "full")
                    {
                        g.DrawEllipse(pen, P(2.2f, 2.2f, r, 16f).X, P(2.2f, 2.2f, r, 16f).Y, 11.6f * u, 11.6f * u);
                        g.DrawLines(pen, new PointF[] { P(5.3f, 8.2f, r, 16f), P(7.1f, 10f, r, 16f), P(10.7f, 6.1f, r, 16f) });
                        return;
                    }
                    if (mark == "low")
                    {
                        g.DrawPolygon(pen, new PointF[] { P(8f, 2.3f, r, 16f), P(14.1f, 13.1f, r, 16f), P(1.9f, 13.1f, r, 16f) });
                        g.DrawLine(pen, P(8f, 6.4f, r, 16f), P(8f, 9.4f, r, 16f));
                        g.FillEllipse(fill, P(7.28f, 10.5f, r, 16f).X, P(7.28f, 10.5f, r, 16f).Y, 1.44f * u, 1.44f * u);
                        return;
                    }
                    if (mark == "critical")
                    {
                        g.DrawPolygon(pen, new PointF[] { P(8f, 1.7f, r, 16f), P(14.3f, 8f, r, 16f), P(8f, 14.3f, r, 16f), P(1.7f, 8f, r, 16f) });
                        g.DrawLine(pen, P(8f, 5f, r, 16f), P(8f, 8.5f, r, 16f));
                        g.FillEllipse(fill, P(7.26f, 10.2f, r, 16f).X, P(7.26f, 10.2f, r, 16f).Y, 1.48f * u, 1.48f * u);
                        return;
                    }
                    if (mark == "unknown")
                    {
                        using (Pen dash = new Pen(ink, Math.Max(1.05f, 1.25f * u)))
                        {
                            dash.DashStyle = DashStyle.Dash;
                            dash.DashPattern = new float[] { 1.8f, 1.8f };
                            g.DrawEllipse(dash, P(2.3f, 2.3f, r, 16f).X, P(2.3f, 2.3f, r, 16f).Y, 11.4f * u, 11.4f * u);
                        }
                        using (Font f = new Font("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (SolidBrush tb = new SolidBrush(soft))
                        using (StringFormat sf = new StringFormat())
                        {
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            g.DrawString("?", f, tb, new RectangleF(r.X - 0.2f, r.Y - 0.6f, r.Width + 0.4f, r.Height + 0.4f), sf);
                        }
                        return;
                    }
                    if (mark == "clock")
                    {
                        g.DrawEllipse(pen, P(2.3f, 2.3f, r, 16f).X, P(2.3f, 2.3f, r, 16f).Y, 11.4f * u, 11.4f * u);
                        g.DrawLines(pen, new PointF[] { P(8f, 4.7f, r, 16f), P(8f, 8.4f, r, 16f), P(10.4f, 10f, r, 16f) });
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_foregroundHook != IntPtr.Zero)
                {
                    try { UnhookWinEvent(_foregroundHook); } catch { }
                    _foregroundHook = IntPtr.Zero;
                }
                _placementTimer.Stop();
                _placementTimer.Dispose();
                _numberFont.Dispose();
                _signFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
