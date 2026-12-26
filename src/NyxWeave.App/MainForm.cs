using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using NyxWeave.App.Runtime;
using NyxWeave.App.Services;
using NyxWeave.Core;

namespace NyxWeave.App;

public sealed class MainForm : Form
{
    // ---- Win32 ----
    private const int WM_NCHITTEST = 0x0084, WM_DPICHANGED = 0x02E0, WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17, HTCAPTION = 2;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly NotifyIcon _tray;
    private readonly AppController _ctrl;
    private readonly bool _startMinimized;
    private readonly string? _autotestOut;
    private bool _forceExit;
    private int _uiScalePct = 100;

    private int ResizeBorderPx => Scale(8);

    public MainForm(bool startMinimized, string? autotestOut = null)
    {
        _startMinimized = startMinimized;
        _autotestOut = autotestOut;
        Text = "NyxWeave 夜织";
        Name = "NyxWeaveMainWindow";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(248, 250, 252);
        MinimumSize = new Size(460, 420);
        ShowInTaskbar = true;
        KeyPreview = true;

        Controls.Add(_web);
        _ctrl = new AppController();

        // 系统托盘
        _tray = new NotifyIcon
        {
            Text = "NyxWeave 夜织",
            Icon = BuildTrayIcon(),
            Visible = true,
        };
        _tray.ContextMenuStrip = BuildTrayMenu();
        _tray.DoubleClick += (_, _) => ShowFromTray();

        // 控制器事件（可能后台线程触发）→ marshal 到 UI
        _ctrl.UiRefreshRequested += () => BeginInvoke(async () => await PushSnapshotAsync());
        _ctrl.ToastRequested += (kind, msg) => BeginInvoke(() => PushEvent("toast", new { message = msg, kind }));
        _ctrl.SystemNotifyRequested += (title, body) => BeginInvoke(() =>
        {
            try { _tray.ShowBalloonTip(4000, title, body, ToolTipIcon.Info); } catch { }
            PushEvent("toast", new { message = body, kind = "info" });
        });

        Load += OnLoadAsync;
        FormClosing += OnFormClosing;
    }

    public void Run() => Application.Run(this);

    private async void OnLoadAsync(object? sender, EventArgs e)
    {
        _uiScalePct = _ctrl.Settings.UiScalePercent;
        if (!_startMinimized)
        {
            // 依据工作区开一个合适尺寸的窗口（跨 DPI/分辨率都不越界）
            var wa = Screen.FromControl(this).WorkingArea;
            Width = Math.Min(1000, (int)(wa.Width * 0.85));
            Height = Math.Min(680, (int)(wa.Height * 0.85));
            if (Width < 560) Width = wa.Width - 20;
            if (Height < 460) Height = wa.Height - 20;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
        }
        else
        {
            Opacity = 0; Visible = false; ShowInTaskbar = true;
        }

        try
        {
            await InitWebViewAsync();
            await _ctrl.InitializeAsync();
            _ctrl.Clipboard.Attach(Handle);          // 剪贴板监听挂到本窗句柄
            _ctrl.Clipboard.SetEnabled(_ctrl.Settings.ClipboardMonitorEnabled);
            Autostart.Set(_ctrl.Settings.AutoStart, Environment.ProcessPath ?? "");
            ApplyRoundCorners();
            await PushSnapshotAsync();

            if (!string.IsNullOrEmpty(_autotestOut))
            {
                await Task.Delay(1200); // 等首帧稳定
                int code;
                try { code = await UiAuto.RunAsync(_web.CoreWebView2, Handle, _autotestOut, CancellationToken.None); }
                catch (Exception ex) { AppLog.Error("UI 自动化异常", ex); code = 1; }
                AppLog.Info("UI 自动化完成，exit=" + code);
                _forceExit = true;
                Environment.ExitCode = code;
                Close();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("初始化失败", ex);
            MessageBox.Show(this, "NyxWeave 初始化失败：\n" + ex.Message, "NyxWeave",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task InitWebViewAsync()
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Root, "wv2"), null);
        await _web.EnsureCoreWebView2Async(env);

        var core = _web.CoreWebView2;
        var webDir = WebAssets.Extract();
        core.SetVirtualHostNameToFolderMapping("app.local", webDir, CoreWebView2HostResourceAccessKind.Allow);

        var s = core.Settings;
        s.AreDevToolsEnabled = true;          // 便于诊断（Ctrl+Shift+I），但不进右键菜单
        s.IsStatusBarEnabled = false;
        s.AreDefaultContextMenusEnabled = false;   // 关闭浏览器默认右键菜单（含“另存为 …html”等，桌面应用不该出现）
        s.IsZoomControlEnabled = false;       // 缩放由本宿主统一管理
        s.IsSwipeNavigationEnabled = false;
        _web.DefaultBackgroundColor = BackColor;

        try { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); } catch { }

        core.WebMessageReceived += OnWebMessageReceived;
        core.Navigate("https://app.local/index.html");
    }

    // ---------- 桥：接收前端消息 ----------
    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string replyJson = "{}";
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var tp) ? tp.GetString() : null;

            // 无 id 的内置消息（拖动条）
            if (type == "window.drag") { ReleaseCapture(); SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0); return; }

            int id = root.TryGetProperty("id", out var ip) && ip.ValueKind == JsonValueKind.Number ? ip.GetInt32() : -1;
            var data = root.TryGetProperty("data", out var dp) ? dp.Clone() : default;

            switch (type)
            {
                case "window.min": WindowState = FormWindowState.Minimized; replyJson = Ok(id, new { ok = true }); return;
                case "window.max": ToggleMaximize(); replyJson = Ok(id, new { ok = true }); return;
                case "window.close": HideToTray(); replyJson = Ok(id, new { ok = true }); return;
                case "window.scale":
                    _uiScalePct = data.TryGetProperty("percent", out var pc) && pc.ValueKind == JsonValueKind.Number ? pc.GetInt32() : 100;
                    ApplyZoom();
                    replyJson = Ok(id, new { ok = true });
                    return;
            }

            var result = await _ctrl.HandleRpcAsync(type ?? "", data, CancellationToken.None);
            replyJson = Ok(id, result);
        }
        catch (Exception ex)
        {
            AppLog.Error("桥处理异常", ex);
            replyJson = Err(-1, ex.Message);
        }

        try { _web.CoreWebView2?.PostWebMessageAsJson(replyJson); } catch { }
    }

    private static string Ok(int id, object? data) =>
        JsonSerializer.Serialize(new { id, ok = true, data, error = (string?)null }, NyxJson.Options);
    private static string Err(int id, string err) =>
        JsonSerializer.Serialize(new { id, ok = false, data = (object?)null, error = err }, NyxJson.Options);

    private async Task PushSnapshotAsync()
    {
        var core = _web.CoreWebView2;
        if (core is null) return;
        try
        {
            var snap = await _ctrl.BuildSnapshotAsync();
            var json = JsonSerializer.Serialize(new { type = "state", data = snap }, NyxJson.Options);
            core.PostWebMessageAsJson(json);
        }
        catch (Exception ex) { AppLog.Warn("推送快照失败：" + ex.Message); }
    }

    private void PushEvent(string name, object data)
    {
        try { _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "event", name, data }, NyxJson.Options)); }
        catch { }
    }

    // ---------- 窗口行为 ----------
    private void ToggleMaximize() =>
        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;

    private void HideToTray() { Hide(); _tray.Visible = true; }
    private void ShowFromTray() { Show(); WindowState = FormWindowState.Normal; Opacity = 1; Activate(); }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Visible) ApplyRoundCorners();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Invoke(() => { ApplyZoom(); });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            var hit = HitTestResize(m.LParam);
            if (hit != 0) { m.Result = (IntPtr)hit; return; }
        }
        if (m.Msg == WM_DPICHANGED)
        {
            base.WndProc(ref m);
            BeginInvoke(() => { ApplyZoom(); ApplyRoundCorners(); });
            return;
        }
        base.WndProc(ref m);
    }

    private int HitTestResize(IntPtr lparam)
    {
        int x = unchecked((short)((long)lparam & 0xFFFF));
        int y = unchecked((short)(((long)lparam >> 16) & 0xFFFF));
        var pos = PointToClient(new Point(x, y));
        int b = ResizeBorderPx;
        var r = ClientRectangle;

        bool left = pos.X < b, right = pos.X > r.Width - b, top = pos.Y < b, bottom = pos.Y > r.Height - b;
        if (top && left) return HTTOPLEFT;
        if (top && right) return HTTOPRIGHT;
        if (bottom && left) return HTBOTTOMLEFT;
        if (bottom && right) return HTBOTTOMRIGHT;
        if (left) return HTLEFT;
        if (right) return HTRIGHT;
        if (top) return HTTOP;
        if (bottom) return HTBOTTOM;
        return 0;
    }

    private void ApplyRoundCorners()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(11)) return;
        try
        {
            int pref = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch { /* 老系统忽略 */ }
    }

    private void ApplyZoom()
    {
        if (_web.CoreWebView2 is null) return;
        try
        {
            // 用 WebView2 原生缩放因子（WinForms 控件的 ZoomFactor），而非 CSS zoom ——
            // 后者在 WebView2 里会让鼠标命中测试坐标错位，导致“看得到但点不到、也没悬停”。
            double z = _uiScalePct <= 0 ? 1.0 : Math.Clamp(_uiScalePct, 60, 200) / 100.0;
            _web.ZoomFactor = Math.Clamp(z, 0.5, 2.0);
        }
        catch (Exception ex) { AppLog.Warn("缩放失败：" + ex.Message); }
    }

    private int Scale(int v) => (int)Math.Round(v * (CurrentAutoScaleDimensions.Width / 96f));

    // ---------- 托盘 ----------
    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => ShowFromTray());
        menu.Items.Add("新建待办", null, (_, _) =>
        {
            ShowFromTray();
            PushEvent("quickAdd", new { });
        });
        menu.Items.Add(new ToolStripSeparator());
        var modeItem = new ToolStripMenuItem("存储模式");
        modeItem.DropDownItems.Add("仅本地", null, async (_, _) => await SetMode(StorageMode.LocalOnly));
        modeItem.DropDownItems.Add("仅云端", null, async (_, _) => await SetMode(StorageMode.CloudOnly));
        modeItem.DropDownItems.Add("本地+云双写", null, async (_, _) => await SetMode(StorageMode.LocalFirstDualWrite));
        menu.Items.Add(modeItem);

        var autostart = new ToolStripMenuItem("开机自启") { Checked = _ctrl.Settings.AutoStart, CheckOnClick = true };
        autostart.Click += async (_, _) => { _ctrl.Settings.AutoStart = autostart.Checked; await SaveSettingsFromTray(); };
        menu.Items.Add(autostart);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitApp());
        return menu;
    }

    private async Task SetMode(StorageMode mode)
    {
        _ctrl.Settings.StorageMode = mode;
        await SaveSettingsFromTray();
        _tray.ShowBalloonTip(2500, "存储模式已切换", mode.ToString(), ToolTipIcon.Info);
    }

    private async Task SaveSettingsFromTray()
    {
        try
        {
            await _ctrl.HandleRpcAsync("settings.save",
                JsonSerializer.SerializeToElement(_ctrl.Settings, NyxJson.Options), CancellationToken.None);
            await PushSnapshotAsync();
        }
        catch (Exception ex) { AppLog.Error("托盘保存设置失败", ex); }
    }

    private static System.Drawing.Icon BuildTrayIcon()
    {
        // 运行时绘制一个简洁图标，免去外部 .ico 依赖
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var bg = new SolidBrush(Color.FromArgb(79, 70, 229));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var fg = new SolidBrush(Color.White);
            g.FillPie(fg, 8, 6, 20, 20, 300, 180); // 月牙
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    // ---------- 关闭 ----------
    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_forceExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            _tray.ShowBalloonTip(2500, "已最小化到托盘", "NyxWeave 仍在后台运行，托盘右键「退出」。", ToolTipIcon.Info);
            return;
        }
        _ctrl.StopLoop();
        _ctrl.Clipboard.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _web.Dispose();
    }

    private void ExitApp() { _forceExit = true; Close(); }
}
