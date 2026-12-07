using System.Text.Json;
using System.Text.Json.Serialization;

namespace SideDeck.Display;

/// <summary>
/// 启动器配置。这个进程不再自己造窗口：面板交给本机浏览器（Edge/Chrome 的 --app 全屏窗口）显示，
/// 它只负责「放哪块屏幕上、什么时候重开、怎么退出」。
/// 命令行优先于配置文件；托盘里改过的那一项写回去，所以带 --display 1 的快捷方式下次启动仍然按命令行走。
/// </summary>
public sealed class Options
{
    public const string DefaultUrl = "http://127.0.0.1:8765/panel/";

    public string Url { get; set; } = DefaultUrl;
    /// <summary>"secondary"、"primary"、1 起的序号或设备名片段。见 <see cref="Displays.Resolve"/>。</summary>
    public string Display { get; set; } = "secondary";
    /// <summary>上次确认过的设备名：副屏拔了插到另一个口，靠它认得出还是同一块屏。</summary>
    public string? DeviceName { get; set; }
    /// <summary>--kiosk：连 Esc/F11 都退不出来，适合专门的副屏。</summary>
    public bool Kiosk { get; set; }
    /// <summary>默认 --start-fullscreen：铺满整块屏，但 Esc/F11 还能退出，出问题时不用杀进程。</summary>
    public bool Fullscreen { get; set; } = true;
    public bool Topmost { get; set; }
    public bool Tray { get; set; } = true;
    /// <summary>edge / chrome / 浏览器 exe 的完整路径。留空则自动找。</summary>
    public string? Browser { get; set; }
    /// <summary>独立浏览器配置目录。留空用 %LOCALAPPDATA%\SideDeck\browser。</summary>
    public string? Profile { get; set; }
    /// <summary>可选：agent 的 exe。面板地址不通时顺手把它拉起来。</summary>
    public string? AgentExe { get; set; }
    /// <summary>等 agent 起来的秒数，超时也照样开浏览器（页面会显示连接失败，Ctrl+Alt+R 重试）。</summary>
    public int WaitSeconds { get; set; } = 8;

    // 只在命令行上出现，不写进配置文件
    [JsonIgnore] public bool List { get; set; }
    [JsonIgnore] public bool Help { get; set; }
    [JsonIgnore] public bool Windowed { get; set; }
    [JsonIgnore] public bool PrintCommand { get; set; }
    /// <summary>--capture &lt;png&gt;：用无头浏览器把页面渲染成一张图然后退出，自检用。</summary>
    [JsonIgnore] public string? CapturePath { get; set; }
    [JsonIgnore] public int? DebugPort { get; set; }
    [JsonIgnore] public string? ConfigPath { get; set; }
    [JsonIgnore] public PanelDisplay? PendingDisplay { get; set; }

    public static string ConfigFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDeck", "display.json");

    public static Options Load(string[] args)
    {
        var opts = new Options();

        // --config 先读：后面几项是在文件内容上做覆盖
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
            catch (Exception) { /* 配置文件坏了不能把面板挡在屏幕外：从默认值继续 */ }
        }

        if (Value(args, "--url") is { Length: > 0 } url) opts.Url = url;
        if (Value(args, "--display") is { Length: > 0 } display) opts.Display = display;
        if (Value(args, "--browser") is { Length: > 0 } browser) opts.Browser = browser;
        if (Value(args, "--profile") is { Length: > 0 } profile) opts.Profile = profile;
        if (Value(args, "--agent") is { Length: > 0 } agent) opts.AgentExe = agent;
        if (Value(args, "--capture") is { Length: > 0 } capture) opts.CapturePath = capture;
        if (int.TryParse(Value(args, "--debug-port"), out var port) && port > 0) opts.DebugPort = port;
        if (int.TryParse(Value(args, "--wait"), out var wait)) opts.WaitSeconds = Math.Clamp(wait, 0, 120);

        if (args.Contains("--kiosk")) { opts.Kiosk = true; opts.Fullscreen = true; }
        if (args.Contains("--fullscreen")) { opts.Kiosk = false; opts.Fullscreen = true; }
        if (args.Contains("--windowed")) { opts.Windowed = true; opts.Fullscreen = false; opts.Kiosk = false; }

        if (args.Contains("--topmost")) opts.Topmost = true;
        if (args.Contains("--no-topmost")) opts.Topmost = false;
        if (args.Contains("--no-tray")) opts.Tray = false;
        opts.PrintCommand = args.Contains("--print-cmd");
        opts.List = args.Contains("--list") || args.Contains("--list-displays");
        opts.Help = args.Contains("--help") || args.Contains("-h") || args.Contains("/?");

        opts.PendingDisplay = Displays.ResolveSaved(opts.DeviceName, opts.Display);
        return opts;
    }

    /// <summary>托盘里换过屏、切过置顶之后把它记下来，下次启动不用重新点一遍。</summary>
    public void Save()
    {
        try
        {
            var path = ConfigPath ?? ConfigFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, SaveOptions));
        }
        catch (Exception) { /* 面板照常跑，只是下次启动丢了这次的选择 */ }
    }

    static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

    static string? Value(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[i + 1] : null;
    }

    public string HelpText => """
        SideDeck.Display — 用本机浏览器把 SideDeck 面板全屏放到某块屏幕上（默认副屏）
                          它自己不画界面，只负责开浏览器、定位、重开和退出。

          --url <url>            面板地址，默认 http://127.0.0.1:8765/panel/
          --display <选择>       secondary（默认，副屏）/ primary（主屏）/ 1、2…（屏幕序号）/ 设备名片段
          --kiosk                全屏且 Esc/F11 都退不出来（适合专用副屏）
          --fullscreen           全屏但可以退出（默认）
          --windowed             窗口模式，便于调试
          --topmost              置顶（浏览器窗口，尽力而为）
          --browser <edge|chrome|路径>  用哪个浏览器，默认先找 Edge 再找 Chrome
          --profile <目录>       独立浏览器配置目录，默认 %LOCALAPPDATA%\SideDeck\browser
          --agent <exe>          面板地址不通时顺便启动 agent
          --wait <秒>            等 agent 的秒数，默认 8，超时也照样开浏览器
          --capture <png>        从正在显示的面板抓一帧存成图片（面板要先开着）
          --debug-port <端口>     面板的调试端口，默认 9333（固定值便于排查和自检）
          --no-tray              不建托盘图标（Ctrl+Alt+Q 仍然可以退出）
          --config <file>        配置文件，默认 %LOCALAPPDATA%\SideDeck\display.json
          --print-cmd            只打印将要执行的浏览器命令行，不真的启动
          --list                 列出所有屏幕
          --help                 显示这份说明

        快捷键：Ctrl+Alt+Q 退出 / Ctrl+Alt+R 重开面板 / Ctrl+Alt+F 全屏与窗口切换
        托盘：显示在（哪块屏）、置顶、重新载入面板、退出
        """;
}
