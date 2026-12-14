using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace BatteryBar
{
    /// <summary>
    /// Owns the tray icon, battery service and the optional expanded panel. The
    /// normal UI is the tiny layered <see cref="MiniStripForm"/> in the taskbar;
    /// this form's WebView2 panel is created only on demand and released again
    /// when collapsed, so idle mode stays small and fast.
    /// </summary>
    public sealed class MainForm : Form
    {
        private const int ExpandedLogicalWidth = 336;
        private const int ExpandedLogicalHeight = 632;
        private const int ExpandedRadiusLogical = 24;
        private const int EdgeMarginLogical = 12;
        private const string AppHost = "batterybar.local";

        private const int WM_DPICHANGED = 0x02E0;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint MONITOR_DEFAULTTONEAREST = 2;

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

        private readonly AppConfig _config;
        private readonly BatteryService _service;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly string _webRoot;
        private readonly Control _dispatcher = new Control();

        private MiniStripForm _miniStrip;
        private WebView2 _webView;
        private Icon _appIcon;
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _togglePanelItem;
        private ToolStripMenuItem _autoStartItem;
        private ToolStripMenuItem _topMostItem;
        private readonly Dictionary<int, ToolStripMenuItem> _intervalItems = new Dictionary<int, ToolStripMenuItem>();
        private System.Windows.Forms.Timer _refreshSafetyTimer;

        private bool _isExpanded;
        private bool _webReady;
        private bool _exiting;
        private bool _manualRefreshPending;
        private bool _scanningOverride;
        private float _scale = 1f;
        private int _panelSession;

        public MainForm(AppConfig config)
        {
            _config = config;
            _config.Expanded = false; // regular mode is always the compact taskbar strip
            _webRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot");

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
            TopMost = _config.TopMost;
            try
            {
                _appIcon = new Icon(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app.ico"));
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

            // Autostart should match the preference. If the registry cannot be
            // written, reflect that honestly in the UI.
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

            // A tiny persistent control gives worker threads a UI dispatcher even
            // while the expanded panel window does not exist yet.
            _dispatcher.CreateControl();
            IntPtr dispatcherHandle = _dispatcher.Handle;
            if (dispatcherHandle == IntPtr.Zero)
            {
                // Touch Handle explicitly if CreateControl was called too early.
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
            Log.Info("Started in compact taskbar mode; WebView2 not loaded");
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // Tool window: no Alt+Tab entry; drop shadow for the optional panel.
                cp.ExStyle |= 0x00000080;
                cp.ClassStyle |= 0x00020000;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            TopMost = _config.TopMost;
            RefreshScale();
            ApplyLayoutBounds(PanelSize(), ExpandedRadiusLogical);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_DPICHANGED && IsHandleCreated && !IsDisposed)
            {
                PostUi(new Action(ApplyLayoutWithoutAnimation));
            }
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
        // Optional expanded panel: created on demand, disposed on collapse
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
            _panelSession++;
            int session = _panelSession;
            _webReady = false;
            _config.Expanded = false;
            _config.Save();
            UpdateTrayMenu();

            if (!IsHandleCreated)
            {
                IntPtr unused = Handle;
            }
            else
            {
                RefreshScale();
                ApplyLayoutBounds(PanelSize(), ExpandedRadiusLogical);
            }

            if (_webView == null)
            {
                CreateWebViewControl();
            }
            Log.Info("Expanded panel requested; initializing WebView2");
            StartWebViewInitialization(session);
        }

        private void ClosePanel()
        {
            bool wasOpen = _isExpanded;
            _isExpanded = false;
            _panelSession++;
            _webReady = false;
            _manualRefreshPending = false;
            _scanningOverride = false;
            if (_refreshSafetyTimer != null)
            {
                _refreshSafetyTimer.Stop();
            }
            DisposeWebView();
            try
            {
                Hide();
            }
            catch
            {
            }
            _config.Expanded = false;
            _config.Save();
            UpdateTrayMenu();
            if (wasOpen)
            {
                Log.Info("Expanded panel closed; WebView2 released");
            }
        }

        private void CreateWebViewControl()
        {
            if (_webView != null)
            {
                return;
            }
            WebView2 webView = new WebView2();
            webView.Dock = DockStyle.Fill;
            webView.DefaultBackgroundColor = Color.FromArgb(255, 21, 17, 12);
            Controls.Add(webView);
            _webView = webView;
        }

        private void DisposeWebView()
        {
            WebView2 webView = _webView;
            _webView = null;
            _webReady = false;
            if (webView == null)
            {
                return;
            }
            try
            {
                CoreWebView2 core = webView.CoreWebView2;
                if (core != null)
                {
                    core.WebMessageReceived -= OnWebMessageReceived;
                    core.NavigationCompleted -= OnNavigationCompleted;
                    core.NewWindowRequested -= OnNewWindowRequested;
                    core.NavigationStarting -= OnNavigationStarting;
                }
            }
            catch
            {
            }
            try
            {
                Controls.Remove(webView);
                webView.Dispose();
            }
            catch (Exception ex)
            {
                Log.Info("WebView2 dispose warning: " + ex.Message);
            }
        }

        private async void StartWebViewInitialization(int session)
        {
            WebView2 webView = _webView;
            if (webView == null)
            {
                return;
            }
            try
            {
                Directory.CreateDirectory(AppConfig.WebViewDataDirectory);
                CoreWebView2EnvironmentOptions options = new CoreWebView2EnvironmentOptions();
                string debugPort = Environment.GetEnvironmentVariable("BATTERYBAR_DEBUG_PORT");
                bool devTools = string.Equals(Environment.GetEnvironmentVariable("BATTERYBAR_DEVTOOLS"), "1", StringComparison.Ordinal);
                if (!string.IsNullOrEmpty(debugPort))
                {
                    options.AdditionalBrowserArguments = "--remote-debugging-port=" + debugPort;
                    Log.Info("WebView2 remote debugging enabled on port " + debugPort);
                }

                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, AppConfig.WebViewDataDirectory, options);
                if (!IsCurrentSession(session, webView))
                {
                    return;
                }
                await webView.EnsureCoreWebView2Async(environment);
                if (!IsCurrentSession(session, webView))
                {
                    return;
                }

                webView.DefaultBackgroundColor = Color.FromArgb(255, 21, 17, 12);
                CoreWebView2 core = webView.CoreWebView2;
                core.Settings.AreDevToolsEnabled = devTools;
                core.Settings.AreDefaultContextMenusEnabled = devTools;
                core.Settings.AreBrowserAcceleratorKeysEnabled = devTools;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.IsPinchZoomEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsBuiltInErrorPageEnabled = true;
                core.Settings.IsWebMessageEnabled = true;

                core.SetVirtualHostNameToFolderMapping(AppHost, _webRoot, CoreWebView2HostResourceAccessKind.DenyCors);
                core.WebMessageReceived += OnWebMessageReceived;
                core.NavigationCompleted += OnNavigationCompleted;
                core.NewWindowRequested += OnNewWindowRequested;
                core.NavigationStarting += OnNavigationStarting;

                core.Navigate("https://" + AppHost + "/index.html");
                Log.Info("WebView2 initialized for the expanded panel");
            }
            catch (Exception ex)
            {
                if (!IsCurrentSession(session, webView))
                {
                    Log.Info("WebView2 initialization cancelled after panel close: " + ex.Message);
                    return;
                }
                Log.Info("WebView2 initialization failed: " + ex);
                ClosePanel();
                try
                {
                    MessageBox.Show(
                        "无法打开电量面板（WebView2）。\r\n\r\n" +
                        "任务栏电量条仍可正常使用。若需要展开面板，请安装 Microsoft Edge WebView2 Runtime。\r\n\r\n" +
                        "详细信息已写入日志：" + AppConfig.LogPath,
                        "电量侧栏",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch
                {
                }
            }
        }

        private bool IsCurrentSession(int session, WebView2 webView)
        {
            return !IsDisposed && _isExpanded && session == _panelSession && webView != null && ReferenceEquals(webView, _webView);
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            Uri uri;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out uri))
            {
                if (!string.Equals(uri.Host, AppHost, StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            }
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
        }

        private async void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (IsDisposed || !_isExpanded || _webView == null || _webView.CoreWebView2 == null || !ReferenceEquals(sender, _webView.CoreWebView2))
            {
                return;
            }
            Log.Info("WebView2 navigation completed; success=" + e.IsSuccess + ", webError=" + e.WebErrorStatus);
            if (e.IsSuccess)
            {
                // Normalize page zoom so the CSS canvas is always the logical size
                // the native window was built for, even when WinForms font scale
                // and the monitor DPI scale stack up inside WebView2.
                await ApplyZoomCorrectionAsync();
            }
            if (IsDisposed || !_isExpanded || _webView == null || _webView.CoreWebView2 == null || !ReferenceEquals(sender, _webView.CoreWebView2))
            {
                return;
            }
            RefreshScale();
            ApplyLayoutBounds(PanelSize(), ExpandedRadiusLogical);
            Show();
            try
            {
                Activate();
                SetForegroundWindow(Handle);
            }
            catch
            {
            }
            if (!e.IsSuccess)
            {
                PostToast("面板加载失败，请查看日志");
            }
        }

        // ------------------------------------------------------------------
        // WebView2 <-> native bridge
        // ------------------------------------------------------------------

        private void OnWebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                Dictionary<string, object> message = _json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                if (message == null)
                {
                    return;
                }
                string type = GetString(message, "type");
                if (type == "ready")
                {
                    _webReady = true;
                    SendState();
                    UpdateTraySummary();
                    return;
                }
                if (type == "collapse")
                {
                    PostUi(new Action(ClosePanel));
                    return;
                }
                if (type == "setLayout")
                {
                    if (GetString(message, "layout") == "expanded")
                    {
                        PostUi(new Action(OpenPanel));
                    }
                    else
                    {
                        PostUi(new Action(ClosePanel));
                    }
                    return;
                }
                if (type == "refresh")
                {
                    BeginManualRefresh();
                    return;
                }
                if (type == "setSetting")
                {
                    HandleSetting(GetString(message, "key"), message.ContainsKey("value") ? message["value"] : null);
                    return;
                }
                if (type == "quit")
                {
                    PostUi(new Action(ExitApplication));
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Info("WebMessage error: " + ex.Message);
            }
        }

        private static string GetString(Dictionary<string, object> message, string key)
        {
            object value;
            if (message.TryGetValue(key, out value) && value != null)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            return "";
        }

        private void HandleSetting(string key, object value)
        {
            if (key == "autoStart")
            {
                bool enabled = value is bool && (bool)value;
                if (!StartupManager.SetEnabled(enabled, Application.ExecutablePath))
                {
                    PostToast("无法修改开机自启，请检查当前用户注册表权限");
                    SendState();
                    return;
                }
                _config.AutoStart = enabled;
                _config.Save();
                UpdateTrayMenu();
                SendState();
                PostToast(enabled ? "已开启开机自启" : "已关闭开机自启");
                return;
            }

            if (key == "topMost")
            {
                bool enabled = value is bool && (bool)value;
                _config.TopMost = enabled;
                _config.Save();
                if (IsHandleCreated)
                {
                    TopMost = enabled;
                    SetWindowPos(Handle, enabled ? new IntPtr(-1) : new IntPtr(-2), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
                UpdateTrayMenu();
                SendState();
                PostToast(enabled ? "面板将保持置顶" : "已取消面板置顶");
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
                SendState();
                _service.RequestRefresh();
                PostToast("自动刷新间隔设为 " + seconds + " 秒");
            }
        }

        private void BeginManualRefresh()
        {
            BatterySnapshot snapshot = _service.GetSnapshot();
            _manualRefreshPending = true;
            _scanningOverride = true;
            SendState(true);

            if (snapshot.Scanning)
            {
                return;
            }

            _service.RequestRefresh();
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
                        _scanningOverride = false;
                        SendState(false);
                    }
                };
            }
            _refreshSafetyTimer.Stop();
            _refreshSafetyTimer.Start();
        }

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
            _scanningOverride = false;
            BatterySnapshot snapshot = _service.GetSnapshot();
            if (_miniStrip != null)
            {
                _miniStrip.UpdateSnapshot(snapshot);
            }
            SendState(false);
            UpdateTraySummary();
            UpdateTrayMenu();
            if (manual)
            {
                PostToast("电量已更新");
            }
        }

        private void SendState()
        {
            SendState(_scanningOverride || _service.GetSnapshot().Scanning);
        }

        private void SendState(bool scanning)
        {
            if (!_webReady || _webView == null || _webView.CoreWebView2 == null || IsDisposed)
            {
                return;
            }
            try
            {
                BatterySnapshot snapshot = _service.GetSnapshot();
                Dictionary<string, object> state = new Dictionary<string, object>();
                state["type"] = "state";
                state["scanning"] = scanning;
                state["updatedAt"] = snapshot.UpdatedAt.HasValue
                    ? snapshot.UpdatedAt.Value.ToString("o", CultureInfo.InvariantCulture)
                    : null;

                List<object> devices = new List<object>();
                foreach (DeviceReading d in snapshot.Devices)
                {
                    Dictionary<string, object> item = new Dictionary<string, object>();
                    item["role"] = d.Role;
                    item["present"] = d.Present;
                    item["brand"] = d.Brand ?? "";
                    item["name"] = d.Name ?? "";
                    item["percent"] = d.Percent.HasValue ? (object)d.Percent.Value : null;
                    item["state"] = string.IsNullOrEmpty(d.State) ? BatteryLevels.Unknown : d.State;
                    item["source"] = d.Source ?? "";
                    item["note"] = d.Note ?? "";
                    item["stale"] = d.Stale;
                    item["charging"] = d.Charging;
                    devices.Add(item);
                }
                state["devices"] = devices;

                Dictionary<string, object> settings = new Dictionary<string, object>();
                settings["autoStart"] = _config.AutoStart;
                settings["topMost"] = _config.TopMost;
                settings["pollInterval"] = _config.PollInterval;
                state["settings"] = settings;
                PostToWeb(state);
            }
            catch (Exception ex)
            {
                Log.Info("SendState failed: " + ex.Message);
            }
        }

        private void PostToast(string text)
        {
            Dictionary<string, object> message = new Dictionary<string, object>();
            message["type"] = "toast";
            message["text"] = text;
            PostToWeb(message);
        }

        private void PostToWeb(object message)
        {
            if (!_webReady || IsDisposed || _webView == null || _webView.CoreWebView2 == null)
            {
                return;
            }
            try
            {
                _webView.CoreWebView2.PostWebMessageAsJson(_json.Serialize(message));
            }
            catch (Exception ex)
            {
                Log.Info("PostToWeb failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // Geometry, DPI and zoom normalization for the optional panel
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
            return new Size(
                (int)Math.Round(ExpandedLogicalWidth * _scale),
                (int)Math.Round(ExpandedLogicalHeight * _scale));
        }

        private Rectangle AnchorBounds(int width, int height)
        {
            Rectangle work;
            try
            {
                IntPtr monitor = MonitorFromWindow(Handle, MONITOR_DEFAULTTONEAREST);
                MONITORINFO info = new MONITORINFO();
                info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    work = Rectangle.FromLTRB(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom);
                }
                else
                {
                    work = Screen.PrimaryScreen.WorkingArea;
                }
            }
            catch
            {
                work = Screen.PrimaryScreen.WorkingArea;
            }

            int margin = (int)Math.Round(EdgeMarginLogical * _scale);
            int maxHeight = Math.Max((int)Math.Round(220 * _scale), work.Height - margin * 2);
            if (height > maxHeight)
            {
                height = maxHeight;
            }
            return new Rectangle(work.Right - margin - width, work.Bottom - margin - height, width, height);
        }

        private void ApplyLayoutBounds(Size size, int radiusLogical)
        {
            if (!IsHandleCreated)
            {
                return;
            }
            Rectangle target = AnchorBounds(size.Width, size.Height);
            SetWindowPos(Handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            ApplyRegion(target.Width, target.Height, radiusLogical);
        }

        private void ApplyLayoutWithoutAnimation()
        {
            RefreshScale();
            ApplyLayoutBounds(PanelSize(), ExpandedRadiusLogical);
            if (IsHandleCreated && Visible && _webView != null && _webView.CoreWebView2 != null)
            {
                PostUi(new Action(async delegate { await ApplyZoomCorrectionAsync(); }));
            }
        }

        private async Task<double> GetDevicePixelRatioAsync()
        {
            if (_webView == null || _webView.CoreWebView2 == null)
            {
                return 0;
            }
            string raw = await _webView.CoreWebView2.ExecuteScriptAsync("window.devicePixelRatio");
            string text = (raw ?? "").Trim().Trim('"');
            double dpr;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out dpr) && dpr > 0.25 && dpr < 8)
            {
                return dpr;
            }
            return 0;
        }

        private async Task ApplyZoomCorrectionAsync()
        {
            try
            {
                if (IsDisposed || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                _webView.ZoomFactor = 1.0;
                await Task.Delay(70);
                if (IsDisposed || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                double intrinsicDpr = await GetDevicePixelRatioAsync();
                if (intrinsicDpr <= 0 || IsDisposed || _webView == null || _webView.CoreWebView2 == null)
                {
                    return;
                }
                double zoom = _scale / intrinsicDpr;
                if (zoom < 0.5) zoom = 0.5;
                if (zoom > 2.0) zoom = 2.0;
                _webView.ZoomFactor = zoom;
                Log.Info("Zoom correction: windowScale=" + _scale.ToString("0.###", CultureInfo.InvariantCulture) +
                         ", intrinsicDpr=" + intrinsicDpr.ToString("0.###", CultureInfo.InvariantCulture) +
                         ", zoom=" + zoom.ToString("0.####", CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                Log.Info("Zoom correction failed: " + ex.Message);
            }
        }

        private void ApplyRegion(int width, int height, int radiusLogical)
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
            _autoStartItem.Click += delegate { ToggleSettingFromTray("autoStart"); };
            _trayMenu.Items.Add(_autoStartItem);

            _topMostItem = new ToolStripMenuItem("面板保持置顶");
            _topMostItem.Click += delegate { ToggleSettingFromTray("topMost"); };
            _trayMenu.Items.Add(_topMostItem);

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
                // Ignore the second click of a double-click so a fast double-click
                // does not open and close the panel in one gesture.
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
            if (_topMostItem != null)
            {
                _topMostItem.Checked = _config.TopMost;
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

        private void ToggleSettingFromTray(string key)
        {
            if (key == "autoStart")
            {
                HandleSetting("autoStart", !_config.AutoStart);
            }
            else if (key == "topMost")
            {
                HandleSetting("topMost", !_config.TopMost);
            }
        }

        private void SetIntervalFromTray(int seconds)
        {
            _config.PollInterval = AppConfig.NormalizeInterval(seconds);
            _config.Save();
            UpdateTrayMenu();
            SendState();
            _service.RequestRefresh();
            PostToast("自动刷新间隔设为 " + _config.PollInterval + " 秒");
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
            _panelSession++;
            _isExpanded = false;
            if (_refreshSafetyTimer != null)
            {
                _refreshSafetyTimer.Stop();
                _refreshSafetyTimer.Dispose();
                _refreshSafetyTimer = null;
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
            DisposeWebView();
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
