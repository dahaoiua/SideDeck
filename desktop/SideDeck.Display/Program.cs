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

        // PerMonitorV2: the panel must use each screen's own pixels, or a 4K second screen would show a blurry upscale
        if (!Application.SetHighDpiMode(HighDpiMode.PerMonitorV2)) Log.Write("high dpi mode was already set by the runtime config");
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
