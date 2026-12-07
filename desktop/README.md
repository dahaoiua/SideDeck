# SideDeck Display — 把面板直接放在电脑副屏上

PhoneBox / SideDeck 原本的用法是「旧安卓手机 + 电脑上的 agent」：agent 采集数据，手机上的 WebView 显示面板。
这个目录补上缺的那一半 —— **一台电脑的第二块屏幕就是面板本身**，不用旧手机、不用 USB、不用配对。

```
┌──────────────┐   HTTP/WS   ┌────────────────────────┐
│ SideDeck     │ 127.0.0.1   │ SideDeck.Display       │
│ agent (.NET) │◄───────────►│ 全屏窗口 + WebView2    │  ← 副屏
│   :8765      │             │ 显示 /panel/ 页面      │
└──────────────┘             └────────────────────────┘
```

面板页面和手机上显示的是**同一份**（`android/app/src/main/assets/www/`，agent 在 `/panel/` 原样提供），
所以布局、控件、翻页手势、深夜模式都和手机版一致。这个程序只负责「窗口」这件事：铺满指定屏幕、无边框、光标准时隐藏、掉线自动重连。

---

## 快速开始

```bat
cd desktop\SideDeck.Display
dotnet build -c Release
```

先跑 agent（装好的 `PhoneBoxAgent.exe`，或者仓库里的 `dotnet run`），然后：

```bat
bin\Release\net8.0-windows\SideDeck.Display.exe --display secondary --topmost
```

也可以直接双击 `desktop\run-panel.cmd`。

> 需要 Windows 10/11 自带的 **WebView2 运行时**（绝大多数机器已有）；.NET 8 桌面运行时同理。
> 想要一个不依赖运行时的单文件版本：双击 `desktop\build.cmd`，产物在 `desktop\SideDeck.Display\out\`。

## 参数

| 参数 | 说明 |
|---|---|
| `--display <选择>` | `secondary`（默认，副屏）、`primary`、`1`/`2`…（屏幕序号）、`DISPLAY1` 这类设备名片段 |
| `--url <地址>` | 面板地址，默认 `http://127.0.0.1:8765/panel/` |
| `--topmost` | 置顶（墙上那种面板建议开） |
| `--hide-cursor <秒>` | 鼠标静止多久后隐藏指针，`0` 不隐藏，默认 3 |
| `--windowed [WxH]` | 窗口模式，调试用 |
| `--agent <exe>` | agent 没起来时顺带把它拉起来 |
| `--capture <png>` | 加载完把页面渲染结果另存为图片并退出（自检用） |
| `--devtools` | 允许 F12 |
| `--no-tray` | 不建托盘图标 |
| `--list` | 打印所有屏幕 |
| `--config <file>` | 配置文件，默认 `%LOCALAPPDATA%\SideDeck\display.json` |

## 托盘与快捷键

托盘菜单：显示/隐藏面板、**显示在**（列出所有屏幕，点一下就搬过去）、全屏、置顶、重新载入、打开布局编辑器、退出。
双击托盘图标 = 隐藏/显示。

- `Ctrl+Alt+Q` 退出
- `Ctrl+Alt+F` 全屏/窗口切换
- `Ctrl+Alt+R` 重新载入面板
- 面板内 `← →` 翻页（面板自带，和手机音量键同一个动作）

## 自己检查它

```bat
:: 有哪些屏幕，序号是什么
SideDeck.Display.exe --list

:: 面板到底渲染成什么样（不依赖桌面上盖了谁）
SideDeck.Display.exe --url http://127.0.0.1:8765/panel/ --capture shot.png --no-tray
```

`%LOCALAPPDATA%\SideDeck\display.log` 里能看到每次启动的屏幕选择、WebView2 是否就绪、导航成功/失败。

## 常见问题

**窗口是黑的，日志里写着 navigation failed**：agent 没起。窗口会显示「正在等待 …」并每 2 秒重试，agent 起来后自动显示，
不需要重启这个程序。也可以加 `--agent <PhoneBoxAgent.exe>` 让它顺手把 agent 拉起来。

**分辨率 / 缩放对不上**：程序是 PerMonitorV2 感知的，窗口按目标屏幕的真实像素铺满（125% 缩放的屏幕也准）。
日志里的 `panel shown at {…}` 打的是逻辑坐标，`--list` 打的是物理像素，两者对不上是正常的。

**竖屏副屏字太大 / 横向溢出**：面板是 12×6 的网格，按 `100vw × 100vh` 铺满窗口，所以任何尺寸都能显示；
但**布局本身**要在 agent 的布局编辑器里为这块屏幕调（竖屏就少放列、多放行）。布局编辑器地址：`http://127.0.0.1:8765/`。

**截图截不到面板**：正常。WebView2 的内容在合成层里，`BitBlt` / `PrintWindow` 抓不到（会得到黑块或窗口底下的旧画面）。
要证据就用 `--capture`。

## 为什么不塞进 agent

agent 是跨平台的 .NET 10 程序，加了窗口就得给 Windows 单开一个 TFM 和 WinForms 依赖，还得跟着它的发布流水线走。
这个窗口只有 Windows 需要，又不碰任何数据采集，所以做成独立的 8.0-windows 小程序：agent 升级不用重编它，反过来也一样。
