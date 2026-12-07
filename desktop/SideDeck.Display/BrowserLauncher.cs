using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace SideDeck.Display;

/// <summary>
/// 面板的真实显示者：让 Edge/Chrome 用 app 模式打开 agent 的 /panel/，窗口铺满指定屏幕。
///
/// 为什么用浏览器而不是自绘窗口：这一页本来就是塞进手机 WebView 写的，浏览器能原样跑；
/// 而且 Chromium 进全屏时是窗口管理器按「窗口在哪块屏」去吸附的，坐标不用自己算 ——
/// 自绘窗口得在带缩放的副屏上跟 DPI 打架，这里直接绕开了。
///
/// 两条硬约束：
/// 1) 始终用独立的 user-data-dir。共享默认 profile 时第二次启动会附到用户自己的 Edge 进程上，
///    「关闭面板」就会顺手关掉用户正在用的浏览器。
/// 2) 始终开着 localhost 的调试端口。同一个 profile 的第二个进程会把 URL 转发给已有实例然后自己退出
///    （这是 Chromium 的常态，不是意外），只靠“杀我起的那个进程”关不掉窗口；
///    有了调试端口就能精确地问一句「还活着吗」、再用 Browser.close 精确关掉它。
/// </summary>
public sealed class BrowserLauncher : IDisposable
{
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

    /// <summary>固定端口而不是随机：日志里、排查时、外部自检脚本都能直接连上来。</summary>
    public const int DefaultDebugPort = 9333;

    readonly Options _opts;
    Process? _proc;
    string? _exe;

    public BrowserLauncher(Options opts)
    {
        _opts = opts;
        Display = opts.PendingDisplay ?? Displays.Resolve(opts.Display);
    }

    public PanelDisplay Display { get; private set; }

    public int DebugPort => _opts.DebugPort ?? DefaultDebugPort;

    /// <summary>调试端口能应答就算面板还在 —— 比 Process.HasExited 可靠：转发的那个进程早就退了。</summary>
    public bool IsRunning => DevTools.Alive(DebugPort);

    public string ProfilePath => string.IsNullOrWhiteSpace(_opts.Profile)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDeck", "browser")
        : _opts.Profile;

    // ---------------------------------------------------------------- 找浏览器

    /// <summary>edge / chrome / 完整路径 / 留空。找不到时返回 null，调用方给出人能看懂的错误。</summary>
    public static string? Locate(string? spec)
    {
        if (!string.IsNullOrWhiteSpace(spec))
        {
            var text = spec.Trim();
            if (text.Contains('/') || text.Contains('\\') || text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return File.Exists(text) ? text : null;
        }

        var wantEdge = string.IsNullOrWhiteSpace(spec) || spec.Equals("edge", StringComparison.OrdinalIgnoreCase);
        var wantChrome = string.IsNullOrWhiteSpace(spec) || spec.Equals("chrome", StringComparison.OrdinalIgnoreCase);

        if (wantEdge && AppPath("msedge.exe") is { } edge) return edge;
        if (wantChrome && AppPath("chrome.exe") is { } chrome) return chrome;

        var fallbacks = new (bool Wanted, string Path)[]
        {
            (wantEdge, @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
            (wantEdge, @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"),
            (wantChrome, @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
            (wantChrome, @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"),
        };
        foreach (var (wanted, path) in fallbacks)
            if (wanted && File.Exists(path)) return path;

        return null;
    }

    /// <summary>注册表里的安装路径比硬编码可靠：32/64 位视图各查一遍。</summary>
    static string? AppPath(string exeName)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var root in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(root, view);
                using var key = baseKey.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
                if (key?.GetValue(null) is string value && File.Exists(value)) return value;
            }
            catch (Exception) { /* 权限或视图不支持：换下一个候选 */ }
        }
        return null;
    }

    public string Exe => _exe ??= Locate(_opts.Browser) ?? throw new InvalidOperationException(
        "找不到 Edge 或 Chrome。用 --browser 指定浏览器 exe 的完整路径。");

    // ---------------------------------------------------------------- 命令行

    public IReadOnlyList<string> BuildArgs(PanelDisplay display)
    {
        var bounds = display.Bounds;
        var args = new List<string>
        {
            "--app=" + _opts.Url,
            "--user-data-dir=" + ProfilePath,
            // 独立 profile 会被当成首次运行，不关掉这些会弹登录/引导气泡挡住面板
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-sync",
            "--disable-extensions",
            "--disable-features=Translate,MediaRouter",
            // 副屏上的窗口长期不在前台，Chromium 默认会节流定时器和动画，时钟就不走了
            "--disable-background-timer-throttling",
            "--disable-renderer-backgrounding",
            "--disable-backgrounding-occluded-windows",
            "--window-position=" + bounds.X + "," + bounds.Y,
            "--window-size=" + bounds.Width + "," + bounds.Height,
            // 只监听 127.0.0.1：用来确认「面板还在」和精确关掉它
            "--remote-debugging-port=" + DebugPort,
        };

        if (_opts.Kiosk) args.Add("--kiosk");
        else if (_opts.Fullscreen) args.Add("--start-fullscreen");

        return args;
    }

    public string DescribeCommand()
    {
        var args = BuildArgs(Display).Select(a => a.Contains(' ') ? '"' + a + '"' : a);
        return Quote(Exe) + " " + string.Join(' ', args);
    }

    static string Quote(string path) => path.Contains(' ') ? '"' + path + '"' : path;

    // ---------------------------------------------------------------- 生命周期

    public bool Start()
    {
        var exe = Exe;               // 找不到浏览器直接抛，调用方有给人看的消息
        CloseExisting();             // 上一轮没退干净的先收掉，否则新窗口会被它接管、关不掉

        Directory.CreateDirectory(ProfilePath);
        Log.Write("launch: " + DescribeCommand());

        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in BuildArgs(Display)) psi.ArgumentList.Add(a);

            _proc = Process.Start(psi);
            if (_proc is null) { Log.Write("launch: Process.Start returned null"); return false; }

            try
            {
                _proc.EnableRaisingEvents = true;
                _proc.Exited += (_, _) => { Log.Write("launcher process exited"); Exited?.Invoke(); };
            }
            catch (Exception) { /* 事件挂不上不影响显示，只是菜单状态要等下一次刷新 */ }

            if (_opts.Topmost) ApplyTopmostWhenReady();
        }
        catch (Exception ex)
        {
            Log.Error("launch failed", ex);
            return false;
        }

        // 等端口应答才算真的开了：这一句同时证明「是这个浏览器」「页面进程活着」
        for (var i = 0; i < 60; i++)
        {
            if (DevTools.Alive(DebugPort))
            {
                Log.Write("panel up on port " + DebugPort);
                return true;
            }
            Thread.Sleep(150);
        }

        Log.Write("panel port never answered: " + DebugPort);
        return false;
    }

    /// <summary>用户自己点掉了窗口（Alt+F4）——不是错误，只是回到「面板未显示」。</summary>
    public event Action? Exited;

    public void Stop()
    {
        var closed = DevTools.Close(DebugPort);
        if (closed) Log.Write("panel closed via devtools");

        var proc = _proc;
        _proc = null;
        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    // 只杀这棵树：独立 user-data-dir 意味着它下面只有这个面板的进程
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
            }
            catch (Exception ex) { Log.Error("stop failed", ex); }
            finally { proc.Dispose(); }
        }

        // 转发式启动时上面的进程早退了，兜底再看一眼端口
        for (var i = 0; i < 10 && DevTools.Alive(DebugPort); i++) Thread.Sleep(200);
    }

    void CloseExisting()
    {
        if (!DevTools.Alive(DebugPort)) return;
        Log.Write("stale panel instance found on port " + DebugPort + ", closing it first");
        DevTools.Close(DebugPort);
        for (var i = 0; i < 15 && DevTools.Alive(DebugPort); i++) Thread.Sleep(200);
    }

    public void Restart() { Stop(); Start(); }

    /// <summary>换屏：坐标在命令行里，改坐标只能重开一个窗口。</summary>
    public void MoveTo(PanelDisplay display)
    {
        Display = display;
        _opts.DeviceName = display.DeviceName;
        _opts.Save();
        if (IsRunning) Restart();
        else Start();
    }

    public void Activate()
    {
        var proc = _proc;
        if (proc is null) return;
        try
        {
            proc.Refresh();
            if (proc.MainWindowHandle != IntPtr.Zero) SetForegroundWindow(proc.MainWindowHandle);
        }
        catch (Exception) { /* 窗口还没建好：下一次再说 */ }
    }

    /// <summary>置顶只能作用在真实 HWND 上，所以等窗口建出来再设一次。</summary>
    async void ApplyTopmostWhenReady()
    {
        for (var i = 0; i < 75; i++)
        {
            await Task.Delay(200);
            var proc = _proc;
            if (proc is null) return;
            try
            {
                proc.Refresh();
                if (proc.HasExited) return;
                if (proc.MainWindowHandle != IntPtr.Zero)
                {
                    SetWindowPos(proc.MainWindowHandle, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                    Log.Write("topmost applied");
                    return;
                }
            }
            catch (Exception) { /* 继续等 */ }
        }
        Log.Write("topmost: 窗口句柄一直没出现，跳过");
    }

    // ---------------------------------------------------------------- 抓图（自检 / 文档）

    /// <summary>
    /// --capture：从正在显示的面板里抓一帧 PNG。
    /// 为什么不走 headless 的 --screenshot：面板一直开着 websocket，「加载完成」永远等不到，
    /// Edge 158 上实测会挂到超时；而且 headless 渲染的东西和屏幕上的不是一回事。
    /// 走调试端口的好处是抓到的就是副屏上真实那一帧，包括首帧动画之后的样子。
    /// </summary>
    public static bool Capture(int port, string png, out string error) =>
        DevTools.Capture(port, png, out error);

    // ---------------------------------------------------------------- 探测 agent

    /// <summary>
    /// 面板地址通不通。启动前问一句，好在日志里说清到底是 agent 没起还是浏览器没开。
    /// UseProxy=false：面板在本机（或局域网），系统代理会把 127.0.0.1 也劫走 —— 这台机器上就踩过。
    /// </summary>
    public static bool WaitForPanel(string url, TimeSpan timeout)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(2),
        };
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                using var res = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                if (res.IsSuccessStatusCode) return true;
            }
            catch (Exception) { /* 连不上：继续等 */ }

            if (DateTime.UtcNow >= deadline) return false;
            Thread.Sleep(300);
        }
    }

    public void Dispose() => Stop();

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    // ---------------------------------------------------------------- 调试端口

    /// <summary>
    /// 只做两件事：问「还活着吗」、让它自己关掉。
    /// 走 CDP 而不是 taskkill：面板可能是一个不属于我们的进程在显示（转发式启动），
    /// 而且这里面还有 Windows 自己的 WebView2 进程，不能按名字批量杀。
    /// </summary>
    static class DevTools
    {
        static HttpClient Http() => new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(1) };

        public static bool Alive(int port)
        {
            try
            {
                using var http = Http();
                var text = http.GetStringAsync($"http://127.0.0.1:{port}/json/version").GetAwaiter().GetResult();
                return text.Contains("webSocketDebuggerUrl", StringComparison.Ordinal);
            }
            catch (Exception) { return false; }
        }

        public static bool Close(int port)
        {
            try
            {
                var task = Task.Run(async () =>
                {
                    using var http = Http();
                    var text = await http.GetStringAsync($"http://127.0.0.1:{port}/json/version");
                    var url = JsonDocument.Parse(text).RootElement.GetProperty("webSocketDebuggerUrl").GetString();
                    if (string.IsNullOrEmpty(url)) return false;

                    using var ws = new ClientWebSocket();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await ws.ConnectAsync(new Uri(url), cts.Token);
                    var payload = Encoding.UTF8.GetBytes("{\"id\":1,\"method\":\"Browser.close\"}");
                    await ws.SendAsync(payload, WebSocketMessageType.Text, true, cts.Token);
                    return true;
                });

                if (!task.Wait(3000)) return false;

                // 关掉之后端口应该很快消失，等它一下，避免紧接着的启动撞上旧的
                for (var i = 0; i < 15 && Alive(port); i++) Thread.Sleep(100);
                return task.Result;
            }
            catch (Exception ex)
            {
                Log.Write("devtools close: " + ex.GetType().Name);
                return false;
            }
        }

        public static bool Capture(int port, string png, out string error)
        {
            error = "";
            var target = Path.GetFullPath(png);

            try
            {
                var task = Task.Run(async () =>
                {
                    using var http = Http();
                    var list = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/json/list"));
                    string? wsUrl = null;
                    foreach (var t in list.RootElement.EnumerateArray())
                    {
                        if (t.TryGetProperty("type", out var type) && type.GetString() == "page"
                            && t.TryGetProperty("webSocketDebuggerUrl", out var u))
                        {
                            wsUrl = u.GetString();
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(wsUrl)) return "面板里没有页面（先把它打开）";

                    using var ws = new ClientWebSocket();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await ws.ConnectAsync(new Uri(wsUrl), cts.Token);

                    // id 0 先开 Page 域，id 1 才是截图；下面的循环只认 id 1
                    await ws.SendAsync(Encoding.UTF8.GetBytes("{\"id\":0,\"method\":\"Page.enable\"}"),
                        WebSocketMessageType.Text, true, cts.Token);
                    await ws.SendAsync(
                        Encoding.UTF8.GetBytes("{\"id\":1,\"method\":\"Page.captureScreenshot\",\"params\":{\"format\":\"png\"}}"),
                        WebSocketMessageType.Text, true, cts.Token);

                    // 一张 1080x1920 的 PNG 有几百 KB，base64 后要分好几帧才收得完
                    var buffer = new byte[64 * 1024];
                    var sb = new StringBuilder();
                    while (!cts.IsCancellationRequested)
                    {
                        var r = await ws.ReceiveAsync(buffer, cts.Token);
                        if (r.MessageType == WebSocketMessageType.Close) break;
                        sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
                        if (!r.EndOfMessage) continue;

                        using var doc = JsonDocument.Parse(sb.ToString());
                        sb.Clear();
                        if (!doc.RootElement.TryGetProperty("id", out var idEl) || idEl.GetInt32() != 1) continue;
                        if (!doc.RootElement.TryGetProperty("result", out var result)) return "截图失败：" + doc.RootElement.ToString();
                        var data = result.GetProperty("data").GetString();
                        if (data is null) return "响应里没有图片数据";

                        var folder = Path.GetDirectoryName(target);
                        if (folder is not null) Directory.CreateDirectory(folder);
                        await File.WriteAllBytesAsync(target, Convert.FromBase64String(data), cts.Token);
                        return "";
                    }
                    return "读取截图超时";
                });

                if (!task.Wait(20000)) { error = "读取截图超时"; return false; }
                error = task.Result;
                if (error.Length == 0) Log.Write("captured " + target);
                return error.Length == 0;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log.Error("capture failed", ex);
                return false;
            }
        }
    }
}
