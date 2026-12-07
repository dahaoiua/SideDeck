using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SideDeck.Display;

/// <summary>
/// 托盘 + 全局快捷键 + 浏览器进程的看护人。
/// 面板已经不在这个进程里了（浏览器才是显示者），所以这里的「显示/隐藏」等于「开/关那个浏览器窗口」。
/// 快捷键必须是全局的：副屏上那个窗口是全屏的，焦点根本过不来，没有全局热键就只能去任务管理器杀进程。
/// </summary>
public sealed class TrayShell : IDisposable
{
    const int WM_HOTKEY = 0x0312;
    const int WM_DISPLAYCHANGE = 0x007E;
    const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_NOREPEAT = 0x4000;
    const int HK_QUIT = 1, HK_FULLSCREEN = 2, HK_RELOAD = 3;

    readonly Options _opts;
    readonly HotkeyWindow _hotkeys;
    readonly BrowserLauncher _launcher;
    NotifyIcon? _tray;
    ToolStripMenuItem? _displaysMenu;
    ToolStripMenuItem? _showItem;
    ToolStripMenuItem? _topmostItem;
    ToolStripMenuItem? _fullscreenItem;
    bool _quitting;
    bool _starting;

    public TrayShell(Options opts)
    {
        _opts = opts;
        _launcher = new BrowserLauncher(opts);
        _launcher.Exited += () =>
        {
            if (_quitting) return;
            Post(RefreshMenu);
            Post(() => Notify("面板已关闭", "从托盘「显示面板」或 Ctrl+Alt+R 重新打开"));
        };

        _hotkeys = new HotkeyWindow();
        _hotkeys.HotkeyPressed += OnHotkey;
        _hotkeys.DisplayChanged += OnDisplayChanged;
        RegisterHotkeys();
    }

    void RegisterHotkeys()
    {
        // 注册失败（别的程序占了这组键）不是致命错误，托盘菜单能做同样的事
        NativeMethods.RegisterHotKey(_hotkeys.Handle, HK_QUIT, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x51);       // Q
        NativeMethods.RegisterHotKey(_hotkeys.Handle, HK_FULLSCREEN, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x46); // F
        NativeMethods.RegisterHotKey(_hotkeys.Handle, HK_RELOAD, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x52);     // R
    }

    public void Run()
    {
        BuildTray();
        ShowPanel();
        Application.Run();
    }

    /// <summary>再次双击 exe 时信号这个事件，而不是开出第二个面板。</summary>
    public void ListenForWake(EventWaitHandle handle)
    {
        ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => Post(ShowPanel), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    // ---------------------------------------------------------------- 面板 = 浏览器窗口

    async void ShowPanel()
    {
        if (_launcher.IsRunning) { _launcher.Activate(); RefreshMenu(); return; }
        if (_starting) return; // 连续两次点击不要并发起两个浏览器
        _starting = true;
        try
        {
            // 探测和启动都会阻塞几秒，放后台线程：托盘菜单不能卡住
            var ready = await Task.Run(() =>
            {
                if (_opts.WaitSeconds <= 0) return true;
                if (BrowserLauncher.WaitForPanel(_opts.Url, TimeSpan.FromSeconds(_opts.WaitSeconds))) return true;
                StartAgentIfConfigured();
                return false;
            });

            if (!ready)
            {
                Log.Write("panel url not answering: " + _opts.Url);
                Notify("面板地址还没响应", "仍然打开浏览器；等 agent 起来后按 Ctrl+Alt+R 重载");
            }

            if (!await Task.Run(_launcher.Start))
            {
                Notify("打不开浏览器", "看日志：" + Log.File);
                return;
            }
            await Task.Delay(600);
            RefreshMenu();
        }
        catch (InvalidOperationException ex)
        {
            // Locate() 找不到浏览器时抛的就是它，消息已经是给人看的
            Log.Write("show panel: " + ex.Message);
            Notify("找不到浏览器", ex.Message);
        }
        catch (Exception ex)
        {
            Log.Error("show panel", ex);
            Notify("面板没能打开", ex.Message);
        }
        finally { _starting = false; }
    }

    /// <summary>重开一个：换屏、换全屏状态、或者 agent 重启之后都走这里。</summary>
    async void RestartPanel()
    {
        try { await Task.Run(_launcher.Restart); }
        catch (Exception ex) { Log.Error("restart", ex); Notify("重开失败", ex.Message); }
        RefreshMenu();
    }

    void HidePanel()
    {
        _launcher.Stop();
        RefreshMenu();
    }

    void StartAgentIfConfigured()
    {
        if (string.IsNullOrWhiteSpace(_opts.AgentExe)) return;
        try
        {
            if (!File.Exists(_opts.AgentExe)) { Log.Write("agent exe missing: " + _opts.AgentExe); return; }
            Log.Write("starting agent: " + _opts.AgentExe);
            Process.Start(new ProcessStartInfo(_opts.AgentExe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(_opts.AgentExe)! });
        }
        catch (Exception ex) { Log.Error("start agent", ex); }
    }

    // ---------------------------------------------------------------- 托盘

    void BuildTray()
    {
        if (!_opts.Tray) return;

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("SideDeck 面板") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());

        _showItem = new ToolStripMenuItem("显示面板", null, (_, _) => { if (_launcher.IsRunning) HidePanel(); else ShowPanel(); });
        menu.Items.Add(_showItem);

        _displaysMenu = new ToolStripMenuItem("显示在");
        menu.Items.Add(_displaysMenu);

        _fullscreenItem = new ToolStripMenuItem("全屏", null, (_, _) => ToggleFullscreen());
        menu.Items.Add(_fullscreenItem);

        _topmostItem = new ToolStripMenuItem("置顶", null, (_, _) => ToggleTopmost());
        menu.Items.Add(_topmostItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("重新载入面板", null, (_, _) => RestartPanel()));
        menu.Items.Add(new ToolStripMenuItem("打开布局编辑器…", null, (_, _) => OpenAgentPage()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("退出", null, (_, _) => Quit()));

        _tray = new NotifyIcon
        {
            Text = "SideDeck 面板",
            ContextMenuStrip = menu,
            Visible = true,
            Icon = LoadIcon(),
        };
        _tray.DoubleClick += (_, _) =>
        {
            if (_launcher.IsRunning) HidePanel();
            else ShowPanel();
        };
        RefreshMenu();
    }

    static Icon LoadIcon()
    {
        try
        {
            if (Icon.ExtractAssociatedIcon(Application.ExecutablePath) is { } icon) return icon;
        }
        catch (Exception) { /* 退回到系统图标 */ }
        return SystemIcons.Application;
    }

    void RefreshMenu()
    {
        if (_tray is null) return;

        if (_displaysMenu is not null)
        {
            _displaysMenu.DropDownItems.Clear();
            var current = _launcher.Display;
            foreach (var display in Displays.All())
            {
                var item = new ToolStripMenuItem(display.Label) { Checked = current.DeviceName == display.DeviceName };
                var target = display;
                item.Click += (_, _) => MovePanelTo(target);
                _displaysMenu.DropDownItems.Add(item);
            }
        }

        if (_showItem is not null) _showItem.Text = _launcher.IsRunning ? "隐藏面板" : "显示面板";
        if (_fullscreenItem is not null) _fullscreenItem.Checked = _opts.Fullscreen && !_opts.Kiosk;
        if (_topmostItem is not null) _topmostItem.Checked = _opts.Topmost;
    }

    void Notify(string title, string text)
    {
        if (_tray is null) return;
        try
        {
            _tray.BalloonTipTitle = title;
            _tray.BalloonTipText = text;
            _tray.ShowBalloonTip(4000);
        }
        catch (Exception) { /* 气泡提示失败无所谓 */ }
    }

    void OpenAgentPage()
    {
        try { Process.Start(new ProcessStartInfo(_opts.Url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("open editor", ex); }
    }

    // ---------------------------------------------------------------- 开关项

    /// <summary>全屏状态写在命令行里，所以切换等于重开一次浏览器窗口。</summary>
    void ToggleFullscreen()
    {
        if (_opts.Kiosk) { _opts.Kiosk = false; _opts.Fullscreen = true; }
        else if (_opts.Fullscreen) _opts.Fullscreen = false;
        else _opts.Fullscreen = true;

        _opts.Save();
        if (_launcher.IsRunning) RestartPanel();
        else RefreshMenu();
    }

    void ToggleTopmost()
    {
        _opts.Topmost = !_opts.Topmost;
        _opts.Save();
        if (_opts.Topmost && _launcher.IsRunning) RestartPanel(); // 置顶只能在窗口建出来那一刻设
        else RefreshMenu();
    }

    void MovePanelTo(PanelDisplay display)
    {
        Log.Write("move panel to " + display.DeviceName);
        Task.Run(() => _launcher.MoveTo(display)).ContinueWith(_ => Post(RefreshMenu));
    }

    // ---------------------------------------------------------------- 事件

    void OnHotkey(int id)
    {
        switch (id)
        {
            case HK_QUIT: Quit(); break;
            case HK_FULLSCREEN: ToggleFullscreen(); break;
            case HK_RELOAD: RestartPanel(); break;
        }
    }

    /// <summary>屏幕加了一块、拔了一块、换了个位置：不能把面板留在已经不存在的那块屏上。</summary>
    void OnDisplayChanged()
    {
        var all = Displays.All();
        var stillThere = all.FirstOrDefault(d => d.DeviceName == _launcher.Display.DeviceName);
        var target = stillThere ?? (all.Count > 0 ? Displays.Resolve("secondary") : null);
        if (target is not null && target.DeviceName != _launcher.Display.DeviceName)
        {
            Log.Write("display layout changed, panel moves to " + target.DeviceName);
            MovePanelTo(target);
        }
        else RefreshMenu();
    }

    /// <summary>
    /// 浏览器退出的通知来自后台线程，托盘菜单却只能在 UI 线程碰。
    /// 没有窗体可以 BeginInvoke，就把委托排进热键窗口的消息队列，让它回到 UI 线程执行。
    /// </summary>
    void Post(Action action) => _hotkeys.Post(action);

    void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Log.Write("quit");
        _launcher.Stop();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        Application.Exit();
    }

    public void Dispose()
    {
        NativeMethods.UnregisterHotKey(_hotkeys.Handle, HK_QUIT);
        NativeMethods.UnregisterHotKey(_hotkeys.Handle, HK_FULLSCREEN);
        NativeMethods.UnregisterHotKey(_hotkeys.Handle, HK_RELOAD);
        _launcher.Dispose();
        _tray?.Dispose();
        _hotkeys.Dispose();
    }

    sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        const int WM_RUN = 0x0400 + 100; // WM_APP + 100

        readonly Queue<Action> _queue = new();

        public event Action<int>? HotkeyPressed;
        public event Action? DisplayChanged;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams { Caption = "SideDeck.Display.Hotkeys" });
        }

        /// <summary>从任何线程投递一段代码，在创建这个窗口的线程（UI 线程）上执行。</summary>
        public void Post(Action action)
        {
            if (Handle == IntPtr.Zero) { action(); return; }
            lock (_queue) _queue.Enqueue(action);
            PostMessage(Handle, WM_RUN, IntPtr.Zero, IntPtr.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_RUN)
            {
                Action? next = null;
                lock (_queue) { if (_queue.Count > 0) next = _queue.Dequeue(); }
                next?.Invoke();
                return;
            }
            if (m.Msg == WM_HOTKEY) HotkeyPressed?.Invoke(m.WParam.ToInt32());
            else if (m.Msg == WM_DISPLAYCHANGE) DisplayChanged?.Invoke();
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }

    static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
