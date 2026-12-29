# 任务栏歌词 Lite

**把正在播放的歌词，安静地放进 Windows 任务栏的空档里。**

[![最新版本](https://img.shields.io/github/v/release/Yuzcen/TaskbarLyricsLite?label=release)](https://github.com/Yuzcen/TaskbarLyricsLite/releases)
[![许可证](https://img.shields.io/github/license/Yuzcen/TaskbarLyricsLite)](LICENSE)
![平台](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)

![任务栏歌词效果](docs/taskbar.png)

任务栏歌词 Lite 是一款轻量的 Windows 桌面歌词工具。它把歌词显示在任务栏中间的空档（开始按钮与通知图标之间）：上一行是当前歌词，下一行优先显示翻译，没有翻译就显示下一句。不挡图标，不抢焦点，也不影响你正常用电脑。

目前只跟随网易云音乐桌面客户端。程序通过 Windows 系统媒体控制接口（SMTC）读取播放状态，结合本机的网易云播放队列和进度条校准歌词，无需注入播放器或安装 BetterNCM。

Windows x64 单文件版需要微软 [.NET 10 桌面运行时（x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。

## 主要特性

- **双行歌词，译文优先**：主歌词配一行次歌词，次行内容可以设为「译文优先」「仅译文」「仅下一句」或关闭。
- **切歌有歌名卡**。首句歌词前显示「歌名」与歌手，已有成对括号或引号的歌名保留原样。网易云音乐未运行时，任务栏显示“等待网易云音乐启动”。
- **跟随网易云播放进度**。拖动进度条后重新定位歌词，浏览器或其他播放器的声音不会抢占歌词。
- **歌词自动找、尽量配得准**：按网易云音乐 → QQ 音乐 → LRCLIB 的顺序查找，综合歌名、歌手与时长挑选，避开伴奏、翻唱和 Live 版本；听过的歌会缓存到本地，下次播放无需联网。
- **外观随手调**：字体、主副歌词的独立字号、粗体 / 斜体 / 下划线、颜色、次行透明度、对齐方式都能改。设置界面带实时预览，改完马上能在任务栏上看到。
- **动画轻，也能关**：切行有淡入和横向滑动；超长歌词自动来回滚动，不会溢出盖住任务栏图标；不需要动画可以直接关闭。
- **不打扰你操作**：歌词层不接收鼠标和键盘；运行全屏游戏或看全屏视频时自动隐藏，普通窗口最大化不会误隐藏。
- **居中还会避让**：默认优先对齐任务栏物理中线，图标太挤时自动把空间让出来；也可以关闭避让，让它始终严格居中。
- **好用的深色设置界面**：分区清晰，带排版和字体预览；改动即时生效，可以撤销、恢复默认，点「完成」才会保存。电脑上没有 WebView2 时会自动切换到功能完整的原生设置窗口。
- **托盘常驻，单实例运行**：左键托盘图标打开设置，右键菜单管理歌词与开机自启；再次双击程序会直接唤起已有窗口，不会开出第二个实例。
- **按需检查更新**。设置中可以手动检查新版本、查看更新日志，或开启自动检查。下载和安装由你决定。
- **设置页动效**。在「设置 → 系统行为」中选择「跟随系统」「开启」或「关闭」。默认跟随 Windows 动画效果，任务栏歌词的切行动画独立控制。

## 快速开始

1. 打开 [Releases](https://github.com/Yuzcen/TaskbarLyricsLite/releases) 下载最新版的 `TaskbarLyricsLite.exe`。
2. 双击运行。若启动器提示缺少 .NET，点击下载按钮前往微软官网，选择 **.NET Desktop Runtime 10 x64**，安装后重新打开程序。无需另装 SDK。关闭提示会退出本次启动。
3. 打开网易云音乐桌面客户端播放歌曲。歌词程序常驻系统托盘，歌词会显示在主屏任务栏的空档处。

支持 64 位 Windows 10 2004（版本 19041）及以上或 Windows 11。更新前先从托盘退出旧程序，再运行新版本，原有设置会保留。

## 操作方式

| 操作 | 作用 |
| --- | --- |
| 左键点击托盘图标 | 打开设置窗口 |
| 右键点击托盘图标 | 打开菜单：正在播放、显示歌词、开机自启、设置、打开日志文件夹、退出 |
| 再次双击程序 | 唤起已运行实例的设置窗口 |
| 设置里点「完成」 | 保存全部修改并关闭 |
| 设置里点「撤销更改」 | 恢复到上一次保存的状态 |

想暂时关闭歌词，在托盘右键取消「显示歌词」即可，程序会继续在后台待命。

## 设置里面有什么

| 分区 | 可以调整 |
| --- | --- |
| 歌词显示 | 显示歌词、歌名开场卡、切行动画、自动避让、次行内容（译文优先 / 仅译文 / 仅下一句 / 关闭） |
| 字体与外观 | 字体、主歌词与次歌词字号、粗体 / 斜体 / 下划线、颜色、次行透明度、对齐方式 |
| 同步与行为 | 歌词偏移（毫秒，用来微调固定的提前或延迟）、全屏时自动隐藏、开机自启 |
| 版本与更新 | 自动检查版本更新、检查更新、更新日志 |

设置窗口里的排版与字体预览使用固定示例文字，不会读取正在播放的歌曲。修改会立刻作用到任务栏歌词，点「完成」后才写入配置；如果改乱了，点「撤销更改」可以回到上次保存的样子，退出时也会询问是否保存未完成的修改。恢复默认设置不会改变开机自启状态。

## 版本与更新

在「设置」→「版本与更新」中可使用以下功能。

- **检查更新** 对比 GitHub 最新正式版与本机版本号，忽略本地测试后缀。发现更高版本时显示该版说明，可选择「前往 GitHub 下载」或「暂不更新」。没有更新时提示「当前已是最新版本」。连续检查在 5 分钟内复用结果。
- **自动检查版本更新** 默认关闭。开启并保存后，在启动时和每隔 24 小时检查，仅在有新版时提醒。同一进程对同一版本只自动提醒一次。程序不会自动下载或安装。
- **更新日志** 按版本查看发布说明，支持 Markdown 标题、列表和代码。按 Esc 返回设置。已有日志从本地读取，超过 24 小时再后台刷新。手动刷新复用最近 10 分钟的成功结果。网络异常或 GitHub 限流时保留缓存并延迟重试。

## 常见问题

**歌词和声音总是差一点？**
优先使用播放器提供的时间轴。若时间轴不可用，请展开网易云音乐的标准桌面窗口，让程序读取底栏进度条。窗口隐藏、最小化或使用不兼容的皮肤时，拖动进度条后可能暂时无法校准。固定的提前或延迟可以通过「歌词偏移」微调。

**用 QQ 音乐、Spotify 或网页播放时没有歌词？**
当前版本只跟随网易云音乐桌面客户端，旧配置中的「其他播放器」选项会被忽略。QQ 音乐和 LRCLIB 仍可作为补充歌词源。

**歌词搜不到，或者配到了别的歌？**
歌词会按网易云音乐、QQ 音乐、LRCLIB 的顺序查找，并按歌名、歌手和时长综合挑选，同时压低伴奏、翻唱、Live 版本的优先级，歌手对不上会大幅降分。尽管如此，仍可能遇到冷门歌搜不到或同名翻唱难分辨的情况；纯音乐会显示「歌名 / 纯音乐，请欣赏」，搜不到则显示「歌名 / 暂无歌词」。具体原因可以从托盘菜单的「打开日志文件夹」里查看。

**任务栏上看不到歌词？**
先确认托盘右键菜单里的「显示歌词」是勾选状态。另外，运行全屏应用、任务栏自动隐藏、任务栏空档太窄或位置无法确定时，歌词会暂时隐藏而不是压在图标上；本程序也只作用于主显示器，副屏任务栏不会显示。

**打开开始菜单或拖动托盘图标时，歌词会移动吗？**
歌词只在任务栏内显示。打开开始菜单、搜索或托盘折叠区时，继续使用原来的任务栏位置。启用自动避让时，图标排布改变后会重新测量空档。

**设置窗口看起来像普通的旧式窗口？**
系统缺少 Microsoft Edge WebView2 Runtime 或初始化失败时，程序会自动改用原生备用设置窗口，功能完整、修改即时保存。主程序和任务栏歌词本身不依赖 WebView2；安装 WebView2 后即可使用新版界面。

**怎么彻底删除？**
先在托盘右键取消「开机自启」，再退出程序，删除 `TaskbarLyricsLite.exe`；最后按需删除 `%APPDATA%\TaskbarLyricsLite` 和 `%LOCALAPPDATA%\TaskbarLyricsLite` 两个文件夹即可，程序不写其他位置。

## 数据与隐私

无需登录账号。匹配曲目时，程序在本机读取网易云播放队列，必要时分析网易云窗口底栏的进度条。图像不会保存或上传。检索歌词时会向网易云音乐、QQ 音乐或 LRCLIB 发送当前歌曲 ID 或歌名、歌手、时长等查询信息。

检查版本或刷新更新日志时会访问本项目的 GitHub 发布页或 API，自动检查默认关闭。设置界面资源随程序提供，只有点击下载或查看按钮才会在浏览器打开 GitHub。

| 数据 | 位置 |
| --- | --- |
| 设置 | `%APPDATA%\TaskbarLyricsLite\settings.json` |
| 歌词缓存 | `%LOCALAPPDATA%\TaskbarLyricsLite\cache\lyrics-cache.json`（最多 500 条，90 天过期） |
| 更新日志缓存 | `%LOCALAPPDATA%\TaskbarLyricsLite\cache\releases-v1.json` |
| 日志 | `%LOCALAPPDATA%\TaskbarLyricsLite\logs\app.log`（超过 2 MB 自动轮转） |
| 设置界面缓存 | `%LOCALAPPDATA%\TaskbarLyricsLite\settings-webview` |
| 开机自启 | 当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `TaskbarLyricsLite`（仅在你确认开启后写入） |

## 已知限制

- 只作用于主显示器的任务栏，多显示器情况下副屏任务栏不显示。
- 主要适配 Windows 11 的横向主任务栏；经典 Windows 10 任务栏只使用能够确定边界的空档，任务栏收起或空间不足时歌词会暂时隐藏。
- 没有可靠的时间轴或可识别的进度条时，歌词按播放状态估算，可能出现偏差。
- 依赖网易云音乐桌面客户端提供的系统媒体会话。歌词来自非官方接口，接口变更或版权限制可能导致个别歌曲搜不到。
- 关闭「自动避让」后歌词固定居中，可能盖住按钮或通知区域，但不会拦截鼠标点击。

## 开发者参考

<details>
<summary>源码构建、命令行参数与技术细节（点开查看）</summary>

### 从源码构建

环境：Windows 10 19041 及以上 / Windows 11（x64），.NET 10 LTS SDK。19041 为应用目标 API 版本，不代表仍受微软支持；建议使用仍在支持期的 Windows 11 或符合要求的 Windows 10 LTSC（21H2 及以上）。旧版 Windows 未经本次验证。参见 [微软 .NET 10 系统支持列表](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md)。

```powershell
# 调试构建并运行
dotnet build src/TaskbarLyricsLite -c Debug
src/TaskbarLyricsLite/bin/Debug/net10.0-windows10.0.19041.0/win-x64/TaskbarLyricsLite.exe

# 发布依赖系统 .NET 10 桌面运行时的单文件
dotnet publish src/TaskbarLyricsLite -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -p:DebugSymbols=false -o dist

# 附带项目许可证及实际打包依赖的第三方通知
Copy-Item LICENSE dist/LICENSE
pwsh -File scripts/Write-ThirdPartyNotices.ps1 -Executable dist/TaskbarLyricsLite.exe -OutputPath dist/THIRD-PARTY-NOTICES.txt
```

推送到 `main` 或向 `main` 提交 PR 时，GitHub Actions 会自动构建 Windows x64 单文件版本，可在 Actions 的 Artifacts 中下载。发布新版本时，先更新项目文件中的 Version / FileVersion，再把对应的 `v<版本号>` 标签推送到 main 的提交上；构建通过后会自动创建 GitHub Release，附带 EXE、SHA-256 校验文件、本项目 LICENSE 及与实际打包依赖版本对应的 THIRD-PARTY-NOTICES.txt。

### 命令行参数

| 参数 | 说明 |
| --- | --- |
| 无 | 正常启动（单实例） |
| `--demo` | 演示模式：不读取 SMTC，循环显示内置示例文字，用于查看显示效果和滚动动画 |
| `--settings` | 启动后直接打开设置窗口 |
| `--native-settings` | 使用原生备用设置窗口（不启动 WebView2） |
| `--isolated-profile <目录>` | 开发测试专用，独立设置 / 日志 / 缓存 / Mutex，不写自启注册表，不显示实际任务栏覆盖层 |
| `--isolated-overlay` | 与独立配置一起使用，允许真实任务栏歌词测试；原程序运行时拒绝启动，防止双开 |

调试时还可以设置环境变量 `TLL_DUMP=<png 路径>`，把覆盖层每一帧的位图导出，便于排查渲染问题。

### 同步机制

- 优先使用网易云通过 SMTC 提供的时间轴。没有时间轴时，根据歌名、歌手和专辑在本机 `%LOCALAPPDATA%\NetEase\CloudMusic\webdata\file\playingList` 匹配歌曲 ID 和时长，匹配不到时尝试使用歌词对应的时长。
- 在网易云 3.x 标准桌面窗口展开时，后台通过 `PrintWindow` 在本地识别底栏进度条的分界或拖动手柄中心，按曲目时长换算位置。支持普通界面和歌曲详情页的渐变进度条。只分析底栏附近的像素，不保存或上传图像。实际精度受进度条宽度和客户端刷新频率影响。
- 窗口最小化、隐藏、使用不兼容皮肤或没有可用时长时，从最后一次位置按播放状态估算，暂停时停止推进。此时中途启动、拖动或循环播放可能无法即时同步。恢复标准窗口后可重新校准。歌词偏移设置在进度校准后生效。

### 歌词来源与匹配

- 优先按网易云歌曲 ID 取词。未命中时按歌名和歌手搜索，保留 QQ 音乐与 LRCLIB 补词。这些来源不会接管播放进度。
- 支持标准 LRC 与网易云新版逐行 JSON 歌词、译文合并、署名行（作词 / 作曲 / 混音等）过滤、多余标题行清理。
- 候选结果按「标题 + 歌手 + 时长」打分，并惩罚伴奏 / 翻唱 / Live / Remix 等版本；歌手不匹配会大幅降分。
- 结果缓存在本地（最多 500 条，90 天过期），同一首歌再次播放时无需联网。

### 实现说明

- **播放信息**通过系统媒体会话筛选网易云音乐，忽略浏览器和其他播放器。
- **歌词覆盖层**使用独立的透明置顶窗口。系统面板临时将任务栏提升到桌面层之上时，由独立消息线程在任务栏内的透明子窗口显示同一帧。这个线程只处理窗口和位图，不查询 UIA，也不等待主界面线程。窗口不抢焦点、不接收鼠标，使用 `UpdateLayeredWindow` 绘制。前台切换时检查可见性，桌面窗口重排时立即检查任务栏是否遮住歌词，另有每 200 毫秒一次的兜底检查。任务栏重建期间清除旧位置，重新测量后恢复。遇到真正全屏的应用时按设置隐藏。
- **任务栏查询**在后台 MTA 线程执行。自动避让每次最多等待 1.5 秒，超时后先隐藏歌词，至少等 5 秒且上次查询结束后再试。关闭显示歌词后暂停测量，关闭自动避让后仅用 Win32 获取任务栏尺寸。
- **任务栏空档**：根据 UI Automation 缓存的可见控件矩形和通知区域边界选择空档，适配图标左对齐及居中排列。默认居中对齐时优先以当前主屏任务栏的物理中线构造安全对称区域，无足够空间才降级至安全空档；关闭自动避让时直接使用当前任务栏的实测范围固定居中，重新开启时恢复原对齐方式。窗口、任务栏按钮、托盘、显示器分辨率或 DPI 变化均会触发合并重测，另有定时复查；图标挤入时立即按新测量让位。
- **DPI**：Per-Monitor V2，UIA、Win32 屏幕位置及覆盖层尺寸统一为物理像素；只对字号、间距、速度等逻辑量应用一次 DPI 缩放。

### 目录结构

```
src/TaskbarLyricsLite/
├─ Program.cs                 入口、单实例、再次启动唤起设置
├─ TrayApp.cs                 托盘、定时轮询、曲目切换、歌词加载与显示调度
├─ AppSettings.cs             设置模型、默认值、JSON 读写
├─ Smtc/                     网易云会话、播放队列、进度条校准与播放时钟
├─ Lyrics/
│  ├─ LrcParser.cs            LRC / 网易云 JSON 歌词解析、译文合并、署名过滤
│  ├─ LyricMatcher.cs         候选匹配打分
│  ├─ LyricsSources.cs        网易云、QQ 音乐、LRCLIB 三个歌词源
│  └─ LyricsService.cs        多源编排与本地缓存
├─ UI/
│  ├─ TaskbarLayout.cs        UIAutomation 探测任务栏空档区域
│  ├─ OverlayWindow.cs        分层透明覆盖窗口（UpdateLayeredWindow）
│  ├─ OverlayRenderer.cs      双行绘制、对齐、滚动、动画
│  ├─ WebSettingsForm.cs      原生设置窗口 / 按需 WebView2 / 安全消息桥
│  ├─ SettingsPage.html       内嵌离线设置界面
│  ├─ PublishedRelease.cs     版本比较与 Markdown 发布说明
│  ├─ ReleaseCache.cs         更新日志缓存、条件请求与限流重试
│  ├─ ReleaseDialog.cs        原生更新提示与更新日志
│  ├─ SettingsEditSession.cs  设置事务 / 即时预览 / 确认 / 撤销
│  ├─ SettingsForm.cs         原生备用设置窗口与预览
│  └─ DarkControls.cs         开关、下拉框、颜色按钮
├─ Native/                    Win32 / GDI P/Invoke
└─ Util/                      颜色工具、日志、开机自启

tools/
├─ LyricsProbe/               命令行歌词检索测试（真实联网）
├─ shot/                      高 DPI 区域截图
└─ make-icon.py               生成应用图标
```

</details>

## 致谢

- [mo-jinran/Taskbar-Lyrics](https://github.com/mo-jinran/Taskbar-Lyrics)（作者：沫烬染，MIT）：感谢原项目带来的灵感。本项目借鉴了「在任务栏空档渲染双行文字歌词」的产品形态以及用 UI Automation 定位任务栏区域的思路，窗口、渲染、歌词、设置等均为独立实现，未复用原项目源码或资源。
- 歌词接口来自网易云音乐、QQ 音乐与 [LRCLIB](https://lrclib.net)，版权归各平台与权利人所有。

## 许可

本项目独立实现的代码与文档采用 [MIT](LICENSE) 许可证。

程序中的 .NET 启动器、Windows SDK、WebView2 SDK、Markdig、UI Automation Interop 等第三方组件仍适用各自的版权、许可与使用及再分发条件，不由本项目 MIT 许可证重新授权。详情见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)；构建和正式发版时自动根据实际程序内的组件版本生成对应通知，使用及再分发须遵守这些第三方条款。
