# 任务栏歌词 Lite

**把正在播放的歌词，安静地放进 Windows 任务栏的空档里。**

[![最新版本](https://img.shields.io/github/v/release/Yuzcen/TaskbarLyricsLite?label=release)](https://github.com/Yuzcen/TaskbarLyricsLite/releases)
[![许可证](https://img.shields.io/github/license/Yuzcen/TaskbarLyricsLite)](LICENSE)
![平台](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)

![任务栏歌词效果](docs/taskbar.png)

任务栏歌词 Lite 是一款轻量的 Windows 桌面歌词工具。它把歌词显示在任务栏中间的空档（开始按钮与通知图标之间）：上一行是当前歌词，下一行优先显示翻译，没有翻译就显示下一句。不挡图标，不抢焦点，也不影响你正常用电脑。

它不注入播放器、不依赖 BetterNCM，也不要求特定版本的网易云音乐。程序只通过 Windows 自带的媒体控制接口（SMTC）读取播放信息——只要播放器把歌名、歌手和播放状态接入了系统，它就能显示歌词。网易云音乐开箱即用，QQ 音乐、Spotify、网页里的视频等其他应用也可以在设置里开启支持。

单文件绿色版，下载双击就能用，不需要安装 .NET 运行时或其他组件。

## 主要特性

- **双行歌词，译文优先**：主歌词配一行次歌词，次行内容可以设为「译文优先」「仅译文」「仅下一句」或关闭。
- **切歌有歌名卡**：第一句歌词出现前先显示歌名与歌手，换歌不突兀。
- **不挑播放器**：默认只识别网易云音乐，避免被其他声音干扰；在设置里打开「其他播放器」后，支持 QQ 音乐、Spotify、浏览器等所有接入系统媒体控制的应用。
- **歌词自动找、尽量配得准**：按网易云音乐 → QQ 音乐 → LRCLIB 的顺序查找，综合歌名、歌手与时长挑选，避开伴奏、翻唱和 Live 版本；听过的歌会缓存到本地，下次播放无需联网。
- **外观随手调**：字体、主副歌词的独立字号、粗体 / 斜体 / 下划线、颜色、次行透明度、对齐方式都能改。设置界面带实时预览，改完马上能在任务栏上看到。
- **动画轻，也能关**：切行有淡入和横向滑动；超长歌词自动来回滚动，不会溢出盖住任务栏图标；不需要动画可以直接关闭。
- **不打扰你操作**：歌词层不接收鼠标和键盘；运行全屏游戏或看全屏视频时自动隐藏，普通窗口最大化不会误隐藏。
- **居中还会避让**：默认优先对齐任务栏物理中线，图标太挤时自动把空间让出来；也可以关闭避让，让它始终严格居中。
- **好用的深色设置界面**：分区清晰，带排版和字体预览；改动即时生效，可以撤销、恢复默认，点「完成」才会保存。电脑上没有 WebView2 时会自动切换到功能完整的原生设置窗口。
- **托盘常驻，单实例运行**：左键托盘图标打开设置，右键菜单管理歌词与开机自启；再次双击程序会直接唤起已有窗口，不会开出第二个实例。
- **绿色便携**：一个 exe 就是全部程序，配置、缓存和日志都写在当前用户目录，想清理时删掉即可。

## 快速开始

1. 打开 [Releases](https://github.com/Yuzcen/TaskbarLyricsLite/releases) 下载最新版的 `TaskbarLyricsLite.exe`。
2. 双击运行。程序常驻系统托盘，歌词会自动出现在主屏任务栏的空档处。
3. 打开播放器放一首歌，歌词就会跟着走了。

系统要求：Windows 10 2004（版本 19041）及以上，或 Windows 11，64 位。首次运行如果弹出 Windows 安全提示，点「更多信息 → 仍要运行」即可。更新版本前，请先从托盘退出旧程序，再运行新版本；原有设置会保留。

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
| 歌词显示 | 显示歌词、歌名开场卡、切行动画、自动避让、次行内容（译文优先 / 仅译文 / 仅下一句 / 关闭）、识别其他播放器 |
| 字体与外观 | 字体、主歌词与次歌词字号、粗体 / 斜体 / 下划线、颜色、次行透明度、对齐方式 |
| 同步与行为 | 歌词偏移（毫秒，用来微调固定的提前或延迟）、全屏时自动隐藏、开机自启 |

设置窗口里的排版与字体预览使用固定示例文字，不会读取正在播放的歌曲。修改会立刻作用到任务栏歌词，点「完成」后才写入配置；如果改乱了，点「撤销更改」可以回到上次保存的样子，退出时也会询问是否保存未完成的修改。恢复默认设置不会改变开机自启状态。

## 常见问题

**歌词和声音总是差一点？**
网易云音乐目前会通过系统接口提供歌名、歌手和播放 / 暂停状态，但没有提供可用的播放进度。程序拿不到可靠进度时，会按播放状态估算歌词走到了哪里，所以可能出现一些偏差，切歌或拖动进度条后也可能重新偏一点。可以在设置里调整「歌词偏移」微调；如果播放器以后补上了时间轴，程序会自动切回精确同步，不需要任何设置。

**用 QQ 音乐、Spotify 或网页播放时没有歌词？**
程序默认只识别网易云音乐。到设置里打开「其他播放器」即可，前提是应用接入了 Windows 媒体控制（大多数主流播放器都支持）；完全没有接入系统媒体控制的应用无法读取。

**歌词搜不到，或者配到了别的歌？**
歌词会按网易云音乐、QQ 音乐、LRCLIB 的顺序查找，并按歌名、歌手和时长综合挑选，同时压低伴奏、翻唱、Live 版本的优先级，歌手对不上会大幅降分。尽管如此，仍可能遇到冷门歌搜不到或同名翻唱难分辨的情况；纯音乐会显示「歌名 / 纯音乐，请欣赏」，搜不到则显示「歌名 / 暂无歌词」。具体原因可以从托盘菜单的「打开日志文件夹」里查看。

**任务栏上看不到歌词？**
先确认托盘右键菜单里的「显示歌词」是勾选状态。另外，运行全屏应用、任务栏自动隐藏、任务栏空档太窄或位置无法确定时，歌词会暂时隐藏而不是压在图标上；本程序也只作用于主显示器，副屏任务栏不会显示。

**设置窗口看起来像普通的旧式窗口？**
系统缺少 Microsoft Edge WebView2 Runtime 或初始化失败时，程序会自动改用原生备用设置窗口，功能完整、修改即时保存。主程序和任务栏歌词本身不依赖 WebView2；安装 WebView2 后即可使用新版界面。

**怎么彻底删除？**
先在托盘右键取消「开机自启」，再退出程序，删除 `TaskbarLyricsLite.exe`；最后按需删除 `%APPDATA%\TaskbarLyricsLite` 和 `%LOCALAPPDATA%\TaskbarLyricsLite` 两个文件夹即可，程序不写其他位置。

## 数据与隐私

本程序不登录任何账号，不收集、不上传收听记录。唯一的联网行为是：需要新歌词时，把当前歌曲的歌名、歌手、时长发给网易云音乐、QQ 音乐或 LRCLIB 的公开接口查询歌词。歌词来源为非官方接口，接口调整时可能暂时搜不到歌词。设置界面的资源全部内置在程序里，不会打开外部网页；WebView2 只在打开设置时启动，关闭设置即释放。

| 数据 | 位置 |
| --- | --- |
| 设置 | `%APPDATA%\TaskbarLyricsLite\settings.json` |
| 歌词缓存 | `%LOCALAPPDATA%\TaskbarLyricsLite\cache\lyrics-cache.json`（最多 500 条，90 天过期） |
| 日志 | `%LOCALAPPDATA%\TaskbarLyricsLite\logs\app.log`（超过 2 MB 自动轮转） |
| 设置界面缓存 | `%LOCALAPPDATA%\TaskbarLyricsLite\settings-webview` |
| 开机自启 | 当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `TaskbarLyricsLite`（仅在你确认开启后写入） |

## 已知限制

- 只作用于主显示器的任务栏，多显示器情况下副屏任务栏不显示。
- 主要适配 Windows 11 的横向主任务栏；经典 Windows 10 任务栏只使用能够确定边界的空档，任务栏收起或空间不足时歌词会暂时隐藏。
- 播放器不上报进度时，歌词同步为估算，可能有少量偏差。
- 只能读取接入系统媒体控制的播放器；歌词来自非官方接口，接口变更或版权限制可能导致个别歌曲搜不到。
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

# 发布自包含单文件
dotnet publish src/TaskbarLyricsLite -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o dist

# 附带项目许可证及实际打包依赖的第三方通知
Copy-Item LICENSE dist/LICENSE
pwsh -File scripts/Write-ThirdPartyNotices.ps1 -Executable dist/TaskbarLyricsLite.exe -OutputPath dist/THIRD-PARTY-NOTICES.txt
```

推送到 `main` 或向 `main` 提交 PR 时，GitHub Actions 会自动构建 Windows x64 自包含版本，可在 Actions 的 Artifacts 中下载。发布新版本时，先更新项目文件中的 Version / FileVersion，再把对应的 `v<版本号>` 标签推送到 main 的提交上；构建通过后会自动创建 GitHub Release，附带 EXE、SHA-256 校验文件、本项目 LICENSE 及与实际打包依赖版本对应的 THIRD-PARTY-NOTICES.txt。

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

- 播放器上报的时间轴可靠（时长有效、位置在合理范围内且持续变化）时，直接使用真实进度 + 插值。
- 播放器完全没有提供进度，或时间轴超过 2.5 秒没有变化（卡死）时，按播放状态逐拍累加估算进度；暂停时停住，切歌时归零。
- 估算模式在换歌或拖动进度条后可能出现偏移，属于播放器不提供进度的固有限制；网易云在 SMTC 中补齐时间轴后会自动切回精确同步。

### 歌词来源与匹配

- 按 **网易云音乐 → QQ 音乐 → LRCLIB** 的顺序检索，网易云与 QQ 并发搜索、优先采用网易云结果，匹配不合格时由后一个来源补位。
- 支持标准 LRC 与网易云新版逐行 JSON 歌词、译文合并、署名行（作词 / 作曲 / 混音等）过滤、多余标题行清理。
- 候选结果按「标题 + 歌手 + 时长」打分，并惩罚伴奏 / 翻唱 / Live / Remix 等版本；歌手不匹配会大幅降分。
- 结果缓存在本地（最多 500 条，90 天过期），同一首歌再次播放时无需联网。

### 实现说明

- **播放信息**：`Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager`。多个会话同时存在时，按「正在播放 + 网易云 + 当前会话」打分选一个。
- **歌词覆盖层**：`WS_POPUP` + `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST` 的置顶无边框窗口，GDI+ 绘制到 32bpp 预乘位图后拷入 DIB Section，再用 `UpdateLayeredWindow` 整窗推送，逐像素透明、不抢焦点、不接收鼠标。只有动画或长句滚动时绘制计时器才运行，静止时不重绘。窗口以 `Shell_TrayWnd` 为宿主（只设 owner，不是 `WS_CHILD`），系统会始终保持从属窗口在任务栏之上；另有每 200 ms 的轻量守护核对原生窗口实际可见性、置顶状态和宿主关系。任务栏被重建（如 explorer 重启）时自动重建并重新挂靠，前台切换时也会独立于媒体轮询立刻检查。真正全屏时按设置隐藏，普通最大化窗口不按全屏处理。
- **任务栏空档**：根据 UI Automation 缓存的可见控件矩形和通知区域边界选择空档，适配图标左对齐及居中排列。默认居中对齐时优先以当前主屏任务栏的物理中线构造安全对称区域，无足够空间才降级至安全空档；关闭自动避让时直接使用当前任务栏的实测范围固定居中，重新开启时恢复原对齐方式。窗口、任务栏按钮、托盘、显示器分辨率或 DPI 变化均会触发合并重测，另有定时复查；图标挤入时立即按新测量让位。
- **DPI**：Per-Monitor V2，UIA、Win32 屏幕位置及覆盖层尺寸统一为物理像素；只对字号、间距、速度等逻辑量应用一次 DPI 缩放。

### 目录结构

```
src/TaskbarLyricsLite/
├─ Program.cs                 入口、单实例、再次启动唤起设置
├─ TrayApp.cs                 托盘、定时轮询、曲目切换、歌词加载与显示调度
├─ AppSettings.cs             设置模型、默认值、JSON 读写
├─ Smtc/SmtcWatcher.cs        SMTC 会话选择、媒体信息、时间轴可靠性与进度估算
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

自包含便携程序中的 .NET 运行时、Windows SDK、WebView2 SDK、UI Automation Interop 等第三方组件仍适用各自的版权、许可与使用及再分发条件，不由本项目 MIT 许可证重新授权。详情见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)；构建和正式发版时自动根据实际程序内的组件版本生成对应通知，使用及再分发须遵守这些第三方条款。
