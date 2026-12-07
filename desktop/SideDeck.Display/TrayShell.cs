using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SideDeck.Display;

/// <summary>
/// Owns the panel window and the tray icon: which display the panel is on, whether it stays on top, and how to quit
/// without a title bar to close. The hotkeys are global, so the panel can be refreshed or hidden while the focus is in
/// another app on the main screen.
/// </summary>
public sealed class TrayShell : IDisposable
{
    const int WM_HOTKEY = 0x0312;
    const int WM_DISPLAYCHANGE = 0x007E;
    const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_NOREPEAT = 0x4000;
    const int HK_QUIT = 1, HK_FULLSCREEN = 2, HK_RELOAD = 3;

    readonly Options _opts;
    readonly HotkeyWindow _hotkeys;
    PanelForm? _panel;
    NotifyIcon? _tray;
    ToolStripMenuItem? _displaysMenu;
    ToolStripMenuItem? _showItem;
    ToolStripMenuItem? _topmostItem;
    ToolStripMenuItem? _fullscreenItem;
    bool _quitting;

    public TrayShell(Options opts)
    {
        _opts = opts;
        _hotkeys = new HotkeyWindow();
        _hotkeys.HotkeyPressed += OnHotkey;
        _hotkeys.DisplayChanged += OnDisplayChanged;
        RegisterHotkeys();
    }

    void RegisterHotkeys()
    {
        // a conflict (another app already owns the combination) is not fatal: the tray menu still does the same things
        NativeMethods.RegisterHotKey(_hotkeys.Handle, HK_QUIT, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x51);        // Q
        NativeMethods.RegisterHotKey(_hotkeys.Handle, HK_FULLSCREEN, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x46);  // F
        NativeMethods.RegisterHotKey(_hotkeys.Handle, HK_RELOAD, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, 0x52);      // R
    }

    public void Run()
    {
        ShowPanel();
        BuildTray();
        Application.Run();
    }

    /// <summary>A second launch of the exe signals this event instead of opening a second panel.</summary>
    public void ListenForWake(EventWaitHandle handle)
    {
        ThreadPool.RegisterWaitForSingleObject(handle, (_, _) =>
        {
            if (_panel is { IsHandleCreated: true } panel) panel.BeginInvoke(new Action(ShowPanel));
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    // ---------------------------------------------------------------- panel
    void ShowPanel()
    {
        if (_panel is null || _panel.IsDisposed)
        {
            _panel = new PanelForm(_opts);
            _panel.Show();
        }
        else
        {
            _panel.Show();
            _panel.Activate();
        }
        RefreshMenu();
    }

    void HidePanel()
    {
        _panel?.Hide();
        RefreshMenu();
    }

    // ---------------------------------------------------------------- tray
    void BuildTray()
    {
        if (!_opts.Tray) return;

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("SideDeck 面板") { Enabled = false });
        menu.Items.Add(new ToolStripSeparator());

        _showItem = new ToolStripMenuItem("显示面板", null, (_, _) => ShowPanel());
        menu.Items.Add(_showItem);

        _displaysMenu = new ToolStripMenuItem("显示在");
        menu.Items.Add(_displaysMenu);

        _fullscreenItem = new ToolStripMenuItem("全屏", null, (_, _) => _panel?.ToggleFullscreen());
        menu.Items.Add(_fullscreenItem);

        _topmostItem = new ToolStripMenuItem("置顶", null, (_, _) => _panel?.SetTopmost(!_opts.Topmost));
        menu.Items.Add(_topmostItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("重新载入面板", null, (_, _) => _panel?.Reload()));
        menu.Items.Add(new ToolStripMenuItem("打开布局编辑器…", null, (_, _) => OpenEditor()));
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
            if (_panel is { Visible: true }) HidePanel();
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
        catch (Exception) { /* fall through to the stock icon */ }
        return SystemIcons.Application;
    }

    void RefreshMenu()
    {
        if (_tray is null) return;

        if (_displaysMenu is not null)
        {
            _displaysMenu.DropDownItems.Clear();
            var current = _panel?.Display;
            foreach (var display in Displays.All())
            {
                var item = new ToolStripMenuItem(display.Label)
                {
                    Checked = current is not null && current.DeviceName == display.DeviceName,
                    CheckOnClick = false,
                };
                var target = display;
                item.Click += (_, _) => _panel?.MoveTo(target);
                _displaysMenu.DropDownItems.Add(item);
            }
        }

        if (_showItem is not null) _showItem.Text = _panel is { Visible: true } ? "隐藏面板" : "显示面板";
        if (_fullscreenItem is not null) _fullscreenItem.Checked = _opts.Fullscreen;
        if (_topmostItem is not null) _topmostItem.Checked = _opts.Topmost;
    }

    void OpenEditor()
    {
        try { Process.Start(new ProcessStartInfo(_panel?.AgentRoot ?? "http://127.0.0.1:8765/") { UseShellExecute = true }); }
        catch (Exception) { /* no browser: nothing to do */ }
    }

    // ---------------------------------------------------------------- events
    void OnHotkey(int id)
    {
        switch (id)
        {
            case HK_QUIT: Quit(); break;
            case HK_FULLSCREEN: if (_panel is { Visible: true }) _panel.ToggleFullscreen(); else ShowPanel(); break;
            case HK_RELOAD: if (_panel is { Visible: true }) _panel.Reload(); else ShowPanel(); break;
        }
    }

    /// <summary>A monitor was added, removed or rearranged: the panel must not be left on a screen that is gone.</summary>
    void OnDisplayChanged()
    {
        if (_panel is null) { RefreshMenu(); return; }
        var all = Displays.All();
        var stillThere = all.FirstOrDefault(d => d.DeviceName == _panel.Display.DeviceName);
        if (stillThere is null && all.Count > 0)
            _panel.MoveTo(Displays.Resolve("secondary"));
        else
            _panel.ApplyGeometry(_opts.Fullscreen);
        RefreshMenu();
    }

    void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _panel?.Shutdown();
        _panel = null;
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        Application.Exit();
    }

    public void Dispose()
    {
        NativeMethods.UnregisterHotKey(_hotkeys.Handle, HK_QUIT);
        NativeMethods.UnregisterHotKey(_hotkeys.Handle, HK_FULLSCREEN);
        NativeMethods.UnregisterHotKey(_hotkeys.Handle, HK_RELOAD);
        _panel?.Dispose();
        _tray?.Dispose();
        _hotkeys.Dispose();
    }

    sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        public event Action<int>? HotkeyPressed;
        public event Action? DisplayChanged;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams { Caption = "SideDeck.Display.Hotkeys" });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY) HotkeyPressed?.Invoke(m.WParam.ToInt32());
            else if (m.Msg == WM_DISPLAYCHANGE) DisplayChanged?.Invoke();
            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }

    static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
