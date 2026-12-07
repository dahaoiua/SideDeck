# SideDeck Display — 把面板直接放在电脑副屏上

PhoneBox / SideDeck 原本的用法是「旧安卓手机 + 电脑上的 agent」：agent 采集数据，手机上的 WebView 显示面板。
这个目录补上缺的那一半 —— **一台电脑的第二块屏幕就是面板本身**，不用旧手机、不用 USB、不用配对。

```
┌──────────────┐   HTTP/WS   ┌────────────────────────┐
│ SideDeck     │ 127.0.0.1   │ Edge / Chrome（app 模式）│  ← 副屏
│ agent (.NET) │◄───────────►│ 全屏显示 /panel/ 页面   │
│   :8765      │             └────────────────────────┘
└──────────────┘                        ▲
                                        │ 起浏览器 / 定位 / 重开 / 退出
                             ┌──────────┴──────────┐
                             │ SideDeck.Display    │  托盘 + 全局热键
                             └─────────────────────┘
```

面板页面和手机上显示的是**同一份**（`android/app/src/main/assets/www/`，agent 在 `/panel/` 原样提供），
所以布局、控件、翻页、深夜模式和手机版一致。

**窗口这件事交给本机浏览器**，`SideDeck.Display.exe` 只管「起浏览器、放哪块屏、什么时候重开、怎么退出」。
这么选的原因很实在：这块页面本来就是为手机 WebView 写的，浏览器能原样跑；而 Chromium 进全屏时是由窗口管理器
按「窗口在哪块屏」去吸附的，坐标不用自己算 —— 自绘窗口得在带缩放的副屏上跟 DPI 反复搏斗。顺带还省掉了
WebView2 那 150MB 的运行时依赖。

---

## 快速开始

先跑 agent（装好的 `PhoneBoxAgent.exe`，或者仓库里的 `dotnet run`），然后：

```bat
cd desktop\SideDeck.Display
dotnet build -c Release
bin\Release\net8.0-windows\SideDeck.Display.exe --display secondary
```

也可以直接双击 `desktop\run-panel.cmd`。

> 需要本机装有 **Edge 或 Chrome**（Windows 10/11 自带 Edge）；编译需要 .NET 8 SDK。
> 想要一个不依赖 .NET 运行时的单文件版本：双击 `desktop\build.cmd`，产物在 `desktop\SideDeck.Display\out\`。

## 参数

| 参数 | 说明 |
|---|---|
| `--display <选择>` | `secondary`（默认，副屏）、`primary`、`1`/`2`…（屏幕序号）、`DISPLAY1` 这类设备名片段 |
| `--url <地址>` | 面板地址，默认 `http://127.0.0.1:8765/panel/` |
| `--kiosk` | 全屏且 Esc/F11 都退不出来，适合专用副屏 |
| `--fullscreen` | 全屏但能退出（默认就是这个） |
| `--windowed` | 窗口模式，调试布局用 |
| `--topmost` | 置顶（贴在墙面屏上时开） |
| `--browser <edge\|chrome\|路径>` | 指定浏览器，默认先找 Edge 再找 Chrome |
| `--profile <目录>` | 独立浏览器配置目录，默认 `%LOCALAPPDATA%\SideDeck\browser` |
| `--agent <exe>` | 面板地址不通时顺带把 agent 拉起来 |
| `--wait <秒>` | 等 agent 的秒数，默认 8；超时也照样开浏览器 |
| `--capture <png>` | 从正在显示的面板抓一帧存成图片（面板要先开着） |
| `--debug-port <端口>` | 面板的调试端口，默认 `9333` |
| `--no-tray` | 不建托盘图标 |
| `--print-cmd` | 只打印将要执行的浏览器命令行，不真的启动 |
| `--list` | 打印所有屏幕 |
| `--config <file>` | 配置文件，默认 `%LOCALAPPDATA%\SideDeck\display.json` |

## 托盘与快捷键

托盘菜单：显示/隐藏面板、**显示在**（列出所有屏幕，点一下就搬过去）、全屏、置顶、重新载入、打开布局编辑器、退出。
双击托盘图标 = 隐藏/显示。

- `Ctrl+Alt+Q` 退出（会把浏览器窗口一起关掉）
- `Ctrl+Alt+F` 全屏/窗口切换
- `Ctrl+Alt+R` 重开面板（agent 重启之后按这个）
- 面板内 `← →` 翻页（面板自带）

因为副屏上是全屏窗口、焦点过不去，这几个热键是**全局**的 —— 鼠标停在主屏上也能用。

## 自己检查它

```bat
:: 有哪些屏幕，序号是什么
SideDeck.Display.exe --list

:: 它到底会执行什么（调坐标、查选中的浏览器都用这个）
SideDeck.Display.exe --print-cmd

:: 面板真的渲染成什么样：从正在显示的面板里抓一帧
SideDeck.Display.exe --capture shot.png
```

`%LOCALAPPDATA%\SideDeck\display.log` 里能看到每次启动的屏幕选择、浏览器命令行、面板是否应答、调试端口有没有起来。

仓库里还有一份不依赖托盘的全自动自检：`python .local/e2e-launcher.py` —— 起 demo 后端、用真启动器打开面板，
再靠调试端口证明「视口正好等于副屏、无 JS 报错、能精确关闭」。

## 常见问题

**只显示「无法访问此网站」**：agent 没起。启动器默认会先等 8 秒（`--wait`），等不到也照样开浏览器；
agent 起来后按 `Ctrl+Alt+R`。也可以加 `--agent <PhoneBoxAgent.exe>` 让它顺手把 agent 拉起来。

**打不开浏览器 / 提示找不到 Edge 或 Chrome**：用 `--browser` 指定完整路径，比如
`--browser "C:\Program Files\Google\Chrome\Application\chrome.exe"`。

**关不掉面板，Alt+F4 也没反应**：那是 `--kiosk` 模式（默认不是）。按 `Ctrl+Alt+Q` 退出，或者在托盘里选「退出」。

**竖屏副屏字太大 / 放不下**：面板按 `100vw × 100vh` 铺满窗口，任何尺寸都能显示；但**布局本身**要在
agent 的布局编辑器里为这块屏幕调（竖屏就少放列、多放行）。布局编辑器地址：`http://127.0.0.1:8765/`。

**鼠标指针挡在面板上**：Chromium 在全屏/无边框窗口里静止一会儿会自己把指针藏起来，不用额外处理。

**截图截不到面板**：正常。Chromium 的画面在合成层里，`BitBlt` / `PrintWindow` 抓出来是黑块或底下窗口的旧内容。
要证据就用 `--capture`，它是让浏览器自己出图。

## 两个实现上的约束（改代码前先看）

1. **必须用独立的 `--user-data-dir`**。共享默认 profile 时，第二次启动会把 URL「转发」给用户正在用的那个 Edge 进程，
   然后自己退出 —— 之后「关闭面板」就会顺手关掉用户的浏览器。
2. **必须一直开着 localhost 的调试端口（9333）**。同一个 profile 的第二个进程转发完就退出，光靠
   「杀掉我起的那个进程」关不掉窗口；有端口就能精确地问一句「还活着吗」、再用 CDP 的 `Browser.close` 关掉它。
   `--capture` 也走这个端口。端口只监听 127.0.0.1，不对外。

另外，DPI 感知写在 `app.manifest` 里而不是项目属性里：屏幕矩形在 `SetHighDpiMode()` 之前就会被读到
（列屏、打印命令行、解析 `--display`），没有 manifest 那些早期读取拿到的是虚拟化后的 864×1536，
传给浏览器的坐标就全错。

## 为什么不塞进 agent

agent 是跨平台的 .NET 10 程序，加了窗口就得给 Windows 单开一个 TFM 和 WinForms 依赖，还得跟着它的发布流水线走。
这个启动器只有 Windows 需要，又不碰任何数据采集，所以做成独立的 8.0-windows 小程序：agent 升级不用重编它，反过来也一样。
