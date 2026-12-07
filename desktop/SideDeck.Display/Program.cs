using System.Runtime.InteropServices;

namespace SideDeck.Display;

static class Program
{
    const string MutexName = @"Local\SideDeck.Display";
    const string WakeEventName = @"Local\SideDeck.Display.Show";

    [STAThread]
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("unhandled: " + e.ExceptionObject);
        Application.ThreadException += (_, e) => Log.Error("ui thread", e.Exception);

        var opts = Options.Load(args);
        Log.Write("start " + string.Join(' ', args));

        if (opts.Help) { WriteToConsole(opts.HelpText); return 0; }
        if (opts.List)
        {
            WriteToConsole(Displays.Describe());
            return 0;
        }

        // PerMonitorV2: 屏幕矩形的单位必须和浏览器窗口坐标一致，否则副屏带缩放就会偏。
        // 正常情况下 app.manifest 已经设好，这里只是兜底（返回 false 说明确实已经设过了）。
        if (!Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)) Log.Write("high dpi mode already set (app.manifest)");

        if (opts.PrintCommand)
        {
            // 只是把命令行打出来，不启动：调坐标、查 --browser 到底选了什么，都靠它
            try { WriteToConsole(new BrowserLauncher(opts).DescribeCommand()); return 0; }
            catch (Exception ex) { WriteToConsole(ex.Message); return 2; }
        }

        if (opts.CapturePath is { Length: > 0 } capturePath)
        {
            // 抓的是「正在显示的那一帧」，所以面板必须先开着
            var ok = BrowserLauncher.Capture(opts.DebugPort ?? BrowserLauncher.DefaultDebugPort, capturePath, out var error);
            WriteToConsole(ok ? "captured " + Path.GetFullPath(capturePath) : "capture failed: " + error);
            return ok ? 0 : 1;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            // already running (a second shortcut, or "start with Windows" plus a manual start): just bring it forward
            if (EventWaitHandle.TryOpenExisting(WakeEventName, out var wake)) wake.Set();
            return 0;
        }

        using var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        Log.Write("displays: " + Displays.Describe().Replace(Environment.NewLine, " | "));
        using var shell = new TrayShell(opts);
        shell.ListenForWake(wakeEvent);
        shell.Run();
        return 0;
    }

    /// <summary>
    /// A WinExe has no console of its own, so --help and --list attach to the window that started them. Launched from a
    /// shortcut there is none: the text goes to a message box instead of vanishing.
    /// </summary>
    static void WriteToConsole(string text)
    {
        if (AttachConsole(AttachParentProcess))
        {
            Console.Out.Write(text + Environment.NewLine);
            Console.Out.Flush();
            FreeConsole();
            return;
        }
        MessageBox.Show(text, "SideDeck.Display", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    const int AttachParentProcess = -1;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FreeConsole();
}
