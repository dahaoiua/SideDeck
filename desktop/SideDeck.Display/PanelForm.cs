using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SideDeck.Display;

/// <summary>
/// The panel window: a borderless window that covers one display and hosts the agent's /panel/ page.
/// The page itself is the phone's panel, unchanged — so the layout, widgets and the arrow-key page switching are the
/// same ones the Android app shows. What is different here: no browser chrome, no address bar, the pointer hides on its
/// own, and the window belongs to a chosen monitor instead of following the mouse.
/// </summary>
public sealed class PanelForm : Form
{
    readonly Options _opts;
    readonly WebView2 _web;
    readonly System.Windows.Forms.Timer _retry = new() { Interval = 2000 };
    readonly System.Windows.Forms.Timer _idle = new() { Interval = 500 };
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };

    PanelDisplay _display;
    bool _coreReady;
    bool _showingWait;
    bool _agentStarted;
    bool _cursorHidden;
    bool _shuttingDown;
    Point _lastPointer;
    DateTime _lastMove = DateTime.UtcNow;

    /// <summary>The agent's base address, used both to probe for it and to open the layout editor from the tray.</summary>
    public string AgentRoot
    {
        get
        {
            var uri = new Uri(_opts.Url);
            return $"{uri.Scheme}://{uri.Authority}/";
        }
    }

    public PanelDisplay Display => _display;

    public PanelForm(Options opts)
    {
        _opts = opts;
        _display = opts.PendingDisplay ?? Displays.Resolve(opts.Display);

        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = opts.Topmost;
        Text = "SideDeck Panel";
        KeyPreview = true;

        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
        Controls.Add(_web);
        Shown += (_, _) => Log.Write($"panel shown at {Bounds}");

        ApplyGeometry(opts.Fullscreen);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Log.Write($"panel window loading on {_display.Label}");
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, UserDataFolder,
                new CoreWebView2EnvironmentOptions(
                    // no first-click-to-play dance in a panel nobody "clicks" first, and no background throttling:
                    // the panel polls the agent every couple of seconds and must keep doing so while unfocused
                    "--autoplay-policy=no-user-gesture-required --disable-background-timer-throttling " +
                    "--disable-renderer-backgrounding --disable-backgrounding-occluded-windows"));

            await _web.EnsureCoreWebView2Async(env);

            var core = _web.CoreWebView2;
            var settings = core.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;   // Ctrl+P / Ctrl+F must never open anything over the panel
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsSwipeNavigationEnabled = false;
            settings.AreDevToolsEnabled = _opts.DevTools;

            core.NavigationStarting += (_, a) => Log.Write("navigating to " + a.Uri);
            core.NavigationCompleted += OnNavigationCompleted;
            core.ProcessFailed += OnProcessFailed;

            _coreReady = true;
            Log.Write("WebView2 ready");
            Navigate();
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 start failed", ex);
            // WebView2 runtime missing or blocked: say so in the window instead of showing an empty black screen
            ShowFatal("WebView2 无法启动", ex.Message +
                "\n\n需要 Microsoft Edge WebView2 运行时（Windows 10/11 一般已自带）。" +
                "\n可从 https://developer.microsoft.com/microsoft-edge/webview2/ 安装后重试。");
        }
    }

    static string UserDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDeck", "Display", "WebView2");

    // ---------------------------------------------------------------- navigation
    /// <summary>
    /// Probes the agent before pointing WebView2 at it. Navigating into a dead port can sit there for a long time without
    /// ever reporting a failure (no NavigationCompleted, so no wait page), while an HTTP probe answers at once — the wait
    /// page must appear the moment the agent is missing, not whenever Chromium gives up.
    /// </summary>
    async void Navigate()
    {
        if (!_coreReady) return;
        Log.Write("navigate -> " + _opts.Url);
        if (!await ReachableAsync())
        {
            Waiting("电脑上的 SideDeck agent 还没有启动");
            TryStartAgent();
            _retry.Start();
            return;
        }
        _showingWait = false;
        try { _web.Source = new Uri(_opts.Url); }
        catch (Exception ex) { ShowFatal("面板地址无效", _opts.Url + "\n" + ex.Message); }
    }

    async Task<bool> ReachableAsync()
    {
        try
        {
            using var probe = await _http.GetAsync(AgentRoot + "panel/");
            return probe.IsSuccessStatusCode;
        }
        catch (Exception) { return false; }
    }

    void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_showingWait) { _showingWait = false; return; }
        if (e.IsSuccess)
        {
            Log.Write("panel loaded");
            _retry.Stop();
            // a check run asks for one picture of the page and then leaves: the window never has to be looked at
            if (_opts.CapturePath is { Length: > 0 } path) _ = CaptureAsync(path);
            return;
        }
        Log.Write($"navigation failed: {e.WebErrorStatus}");
        Waiting("面板打不开（" + e.WebErrorStatus + "）");
        _retry.Start();
    }

    /// <summary>
    /// Saves what the page renders (--capture). This is the only reliable way to check a WebView2 panel from a script:
    /// a desktop screenshot of the window comes back blank, because the page lives in a composited surface that GDI
    /// reads cannot see.
    /// </summary>
    async Task CaptureAsync(string path, int delayMs = 0)
    {
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs);
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await using (var file = File.Create(full))
                await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            Log.Write("captured " + full);
        }
        catch (Exception ex) { Log.Error("capture failed", ex); }
        finally { Application.Exit(); }
    }

    /// <summary>Starts the agent once, when the user pointed at its exe and it is not answering.</summary>
    void TryStartAgent()
    {
        if (_agentStarted || string.IsNullOrWhiteSpace(_opts.AgentExe) || !File.Exists(_opts.AgentExe)) return;
        _agentStarted = true;
        try
        {
            Process.Start(new ProcessStartInfo(_opts.AgentExe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(_opts.AgentExe)! });
        }
        catch (Exception) { /* the wait page keeps retrying; the tray item can open the settings page by hand */ }
    }

    async void RetryTick(object? sender, EventArgs e)
    {
        _retry.Stop();
        if (await ReachableAsync()) { Navigate(); return; }
        _retry.Start();
    }

    /// <summary>The page that stands in for the panel while the agent is missing; a check run captures it and leaves.</summary>
    void Waiting(string reason)
    {
        _showingWait = true;
        _web.NavigateToString(WaitingPage(reason, _opts.Url));
        if (_opts.CapturePath is { Length: > 0 } path) _ = CaptureAsync(path, delayMs: 600);
    }

    void ShowFatal(string title, string detail)
    {
        _retry.Stop();
        _showingWait = true;
        var html = "<!doctype html><meta charset=utf-8><style>" +
                   "html,body{height:100%;margin:0;background:#0b0d10;color:#e8eaed;font:15px/1.6 system-ui,'Segoe UI',sans-serif}" +
                   ".box{height:100%;display:flex;flex-direction:column;justify-content:center;align-items:center;text-align:center;padding:0 8vw}" +
                   "h1{font-size:20px;font-weight:600;margin:0 0 12px}pre{white-space:pre-wrap;color:#9aa0a6;margin:0;max-width:70ch}" +
                   "</style><div class=box><h1>" + Escape(title) + "</h1><pre>" + Escape(detail) + "</pre></div>";
        _web.NavigateToString(html);
    }

    static string WaitingPage(string reason, string url) =>
        "<!doctype html><meta charset=utf-8><style>" +
        "html,body{height:100%;margin:0;background:#0b0d10;color:#e8eaed;font:15px/1.6 system-ui,'Segoe UI',sans-serif}" +
        ".box{height:100%;display:flex;flex-direction:column;justify-content:center;align-items:center;text-align:center;gap:14px;padding:0 8vw}" +
        ".dot{width:34px;height:34px;border-radius:50%;border:3px solid #2a2f36;border-top-color:#7cc4ff;animation:spin 1s linear infinite}" +
        "@keyframes spin{to{transform:rotate(360deg)}}" +
        "h1{font-size:18px;font-weight:600;margin:0}p{margin:0;color:#9aa0a6}code{color:#7cc4ff}" +
        "small{color:#5f6368;margin-top:6px}" +
        "</style><div class=box><div class=dot></div><h1>" + Escape(reason) + "</h1>" +
        "<p>正在等待 <code>" + Escape(url) + "</code></p>" +
        "<small>每 2 秒重试一次 · 启动 agent 后会自动显示 · Ctrl+Alt+Q 退出</small></div>";

    static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        // the renderer died (GPU reset, out of memory): reload rather than leave a frozen panel on the wall
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            _retry.Stop();
            Navigate();
        }
    }

    // ---------------------------------------------------------------- geometry
    public void MoveTo(PanelDisplay display)
    {
        _display = display;
        ApplyGeometry(_opts.Fullscreen);
        _opts.Display = display.Number.ToString();
        _opts.DeviceName = display.DeviceName;
        _opts.Save();
    }

    public void ApplyGeometry(bool fullscreen)
    {
        _opts.Fullscreen = fullscreen;
        if (fullscreen)
        {
            FormBorderStyle = FormBorderStyle.None;
            Bounds = _display.Bounds;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            var size = _opts.WindowedSize is { Width: > 0, Height: > 0 } s
                ? s
                : new Size(Math.Min(1280, _display.Bounds.Width), Math.Min(800, _display.Bounds.Height));
            Bounds = new Rectangle(
                _display.Bounds.X + (_display.Bounds.Width - size.Width) / 2,
                _display.Bounds.Y + (_display.Bounds.Height - size.Height) / 2,
                size.Width, size.Height);
        }
    }

    public void ToggleFullscreen() => ApplyGeometry(!_opts.Fullscreen);

    public void SetTopmost(bool topmost)
    {
        _opts.Topmost = TopMost = topmost;
        _opts.Save();
    }

    public void Reload() => Navigate();

    // ---------------------------------------------------------------- pointer + lifetime
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _retry.Tick += RetryTick;
        _lastPointer = Cursor.Position;
        _idle.Tick += IdleTick;
        _idle.Start();
        Activate();
        Focus();
    }

    void IdleTick(object? sender, EventArgs e)
    {
        if (_opts.HideCursorSeconds <= 0) return;
        var now = Cursor.Position;
        if (now != _lastPointer)
        {
            _lastPointer = now;
            _lastMove = DateTime.UtcNow;
            if (_cursorHidden) { Cursor.Show(); _cursorHidden = false; }
            return;
        }
        if (_cursorHidden || (DateTime.UtcNow - _lastMove).TotalSeconds < _opts.HideCursorSeconds) return;
        if (!Bounds.Contains(now)) return;   // the pointer is on the other screen: leave it alone
        Cursor.Hide();
        _cursorHidden = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Alt+F4 or a stray window message must not black out the wall: hide, and let the tray bring it back
        if (e.CloseReason is CloseReason.UserClosing && _opts.Tray && !_shuttingDown)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _retry.Dispose();
            _idle.Dispose();
            if (_cursorHidden) Cursor.Show();
            _web.Dispose();
            _http.Dispose();
        }
        base.Dispose(disposing);
    }

    public void Shutdown()
    {
        _shuttingDown = true;
        _retry.Stop();
        _idle.Stop();
        if (_cursorHidden) Cursor.Show();
        _opts.Save();
        Close();
        Dispose();
    }
}
