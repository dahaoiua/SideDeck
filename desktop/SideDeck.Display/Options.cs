using System.Text.Json;
using System.Text.Json.Serialization;

namespace SideDeck.Display;

/// <summary>
/// How the panel window behaves. Command line wins over the saved file, and only what the tray changes is written back,
/// so a shortcut with --display 1 keeps working after the user moves the window from the tray once.
/// </summary>
public sealed class Options
{
    public const string DefaultUrl = "http://127.0.0.1:8765/panel/";

    public string Url { get; set; } = DefaultUrl;
    /// <summary>"secondary", "primary", a 1-based number or part of a device name. See <see cref="Displays.Resolve"/>.</summary>
    public string Display { get; set; } = "secondary";
    /// <summary>The device name last confirmed, so a display that was unplugged and re-plugged in another port still wins.</summary>
    public string? DeviceName { get; set; }
    public bool Topmost { get; set; }
    /// <summary>Seconds without mouse movement before the pointer hides (0 = never). A panel looks odd with a cursor parked on it.</summary>
    public int HideCursorSeconds { get; set; } = 3;
    public bool Fullscreen { get; set; } = true;
    /// <summary>Optional: the agent's exe. When the agent is not answering, the window starts it instead of only waiting.</summary>
    public string? AgentExe { get; set; }
    /// <summary>Optional window size for --windowed (0 = the display's work area, which is what a test run wants).</summary>
    public Size WindowedSize { get; set; } = Size.Empty;

    public bool DevTools { get; set; }
    public bool Tray { get; set; } = true;

    // command-line only, never saved
    [JsonIgnore] public bool List { get; set; }
    [JsonIgnore] public bool Help { get; set; }
    [JsonIgnore] public bool Windowed { get; set; }
    [JsonIgnore] public string? ConfigPath { get; set; }
    /// <summary>--capture &lt;png&gt;: save what the page renders once it has loaded, then quit. Used for checks and docs.</summary>
    [JsonIgnore] public string? CapturePath { get; set; }

    public static string ConfigFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDeck", "display.json");

    public static Options Load(string[] args)
    {
        var opts = new Options();

        // --config first: the rest of the line may modify what the file holds
        var configArg = Value(args, "--config");
        opts.ConfigPath = string.IsNullOrWhiteSpace(configArg) ? ConfigFile : configArg;
        if (File.Exists(opts.ConfigPath))
        {
            try
            {
                var saved = JsonSerializer.Deserialize<Options>(File.ReadAllText(opts.ConfigPath));
                if (saved is not null)
                {
                    saved.ConfigPath = opts.ConfigPath;
                    saved.PendingDisplay = null;
                    opts = saved;
                }
            }
            catch (Exception) { /* a broken file must not keep the panel off the screen: start from the defaults */ }
        }

        if (Value(args, "--url") is { Length: > 0 } url) opts.Url = url;
        if (Value(args, "--display") is { Length: > 0 } display) opts.Display = display;
        if (Value(args, "--agent") is { Length: > 0 } agent) opts.AgentExe = agent;
        if (Value(args, "--capture") is { Length: > 0 } capture) opts.CapturePath = capture;
        if (int.TryParse(Value(args, "--hide-cursor"), out var hide)) opts.HideCursorSeconds = Math.Max(0, hide);
        if (Value(args, "--windowed") is { Length: > 0 } size && TryParseSize(size, out var ws)) { opts.Windowed = true; opts.WindowedSize = ws; }
        else if (args.Contains("--windowed")) opts.Windowed = true;
        if (opts.Windowed) opts.Fullscreen = false;

        if (args.Contains("--topmost")) opts.Topmost = true;
        if (args.Contains("--no-topmost")) opts.Topmost = false;
        if (args.Contains("--devtools")) opts.DevTools = true;
        if (args.Contains("--no-tray")) opts.Tray = false;
        opts.List = args.Contains("--list") || args.Contains("--list-displays");
        opts.Help = args.Contains("--help") || args.Contains("-h") || args.Contains("/?");

        var displaySpec = opts.Display;
        var resolved = Displays.ResolveSaved(opts.DeviceName, displaySpec);
        opts.PendingDisplay = resolved;
        return opts;
    }

    [JsonIgnore] public PanelDisplay? PendingDisplay { get; set; }

    public void Save()
    {
        try
        {
            var path = ConfigPath ?? ConfigFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, SaveOptions));
        }
        catch (Exception) { /* the window still runs; only the next start loses the choice */ }
    }

    static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

    static string? Value(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
    }

    static bool TryParseSize(string text, out Size size)
    {
        size = Size.Empty;
        var parts = text.Split('x', 'X', ',');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var w) || !int.TryParse(parts[1], out var h)) return false;
        if (w < 200 || h < 200) return false;
        size = new Size(w, h);
        return true;
    }

    public string HelpText => """
        SideDeck.Display — 把 SideDeck 面板显示在电脑的某个屏幕上（默认副屏，全屏无边框）

          --url <url>            面板地址，默认 http://127.0.0.1:8765/panel/
          --display <选择>       secondary（默认，副屏）/ primary（主屏）/ 1、2…（屏幕序号）/ 设备名片段
          --topmost              置顶
          --hide-cursor <秒>     鼠标静止多少秒后隐藏指针，0 为不隐藏，默认 3
          --windowed [WxH]       窗口模式，便于调试
          --agent <exe>          agent 未启动时顺带启动它
          --capture <png>        加载完成后把页面渲染结果另存为图片并退出（自检用）
          --devtools             允许 F12 打开开发者工具
          --no-tray              不显示托盘图标（Ctrl+Alt+Q 仍然可以退出）
          --config <file>        配置文件，默认 %LOCALAPPDATA%\SideDeck\display.json
          --list                 列出所有屏幕
          --help                 显示这份说明

        快捷键：Ctrl+Alt+Q 退出，Ctrl+Alt+F 全屏/窗口切换，Ctrl+Alt+R 重新载入面板
        面板内：← → 翻页（面板自带），F11 全屏切换
        """;
}
