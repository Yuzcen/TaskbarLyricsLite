# 任务栏歌词 Lite（Taskbar Lyrics Lite）

一个简单、轻量的 Windows 任务栏文字歌词工具，受 [mo-jinran/Taskbar-Lyrics](https://github.com/mo-jinran/Taskbar-Lyrics) 启发，由本项目独立实现。

不同于原项目基于 BetterNCM 的实现，本项目使用 C# / .NET 10 LTS 独立实现「任务栏空档处显示双行文字歌词」，通过 Windows SMTC 识别网易云音乐桌面客户端的曲目与播放状态，结合本机播放队列和进度条校准歌词。无需注入播放器或安装 BetterNCM。

![任务栏效果](docs/taskbar.png)

![设置窗口](docs/settings.png)

## 功能

- 任务栏空档处显示两行歌词：主歌词 + 次行（译文优先，否则显示下一句）
- 歌名开场卡：第一句歌词出现前先显示歌名与歌手
- 切行淡入 + 横向滑动的轻量动画，可关闭
- 超长歌词自动往返滚动，不会溢出遮住任务栏图标
- 字体、主副歌词独立字号 / 加粗 / 斜体 / 下划线 / 颜色、次行透明度、对齐方式、自动避让与歌词偏移（毫秒）均可调整
- 仅跟随网易云音乐桌面客户端，旧版“识别其他播放器”配置自动忽略
- 真正的全屏应用 / 游戏时自动隐藏；普通最大化窗口、前台切换不会让歌词误消失
- 托盘图标：左键打开设置，右键菜单可切换显示歌词、开机自启、查看当前播放
- 再次双击程序会直接唤起已有实例的设置窗口（单实例运行）
- 深色设置窗口，排版与字体预览、非线性交互动效；修改实时预览和应用，完成后持久化，撤销可恢复上一次保存的配置
- 播放器不上报进度时自动按播放状态估算进度（详见下文「关于同步」）

## 使用

1. 在 [Releases](https://github.com/Yuzcen/TaskbarLyricsLite/releases) 下载 `TaskbarLyricsLite.exe`，双击运行。新版单文件程序依赖微软 [.NET 10 桌面运行时（Windows x64）](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。若启动时提示缺少 .NET，可点击下载按钮前往微软官网，选择 **.NET Desktop Runtime 10 x64**，安装后重新打开程序。桌面运行时已包含基础运行时，无需安装 SDK。关闭提示会退出本次启动，程序不会自行下载或安装运行时。
2. 启动后程序只在系统托盘常驻，歌词会显示在任务栏的空档区域（开始按钮与托盘图标之间）。
3. 托盘图标左键 = 设置窗口；右键 = 菜单（正在播放 / 显示歌词 / 开机自启 / 设置… / 打开日志文件夹 / 退出）。
4. 想关闭歌词：托盘右键取消「显示歌词」，或在设置里关闭。
5. 设置窗口中的排版预览与字体预览使用固定示例，不读取实际歌曲内容；调整可即时影响歌词覆盖层。修改后选择「完成」保存，选择「撤销更改」恢复；退出设置窗口时会询问是否保存未完成的更改。开机自启仅在确认保存后写入系统，恢复默认保留自启状态。

新设置窗口使用 Windows 已有的 Microsoft Edge WebView2 Runtime，加载程序内部的离线界面资源。不需要下载界面或登陆账号；只在打开设置时启动 WebView2，关闭即释放。电脑没有 WebView2 或初始化失败时，自动回到功能完整的原生 WinForms 设置（即时保存）。主程序和任务栏歌词不依赖 WebView2。

命令行参数：

| 参数 | 说明 |
| --- | --- |
| 无 | 正常启动（单实例） |
| `--demo` | 演示模式：不读取 SMTC，循环显示内置示例文字，用于查看显示效果和滚动动画 |
| `--settings` | 启动后直接打开设置窗口 |
| `--native-settings` | 使用原生备用设置窗口（不启动 WebView2） |
| `--isolated-profile <目录>` | 开发测试专用，独立设置/日志/缓存/Mutex，不写自启注册表，不显示实际任务栏覆盖层 |
| `--isolated-overlay` | 与独立配置一起使用，允许真实任务栏歌词测试；原程序运行时拒绝启动，防止双开 |

## 版本与更新

在「设置」→「版本与更新」中可使用以下功能。

- **检查更新** 对比 GitHub 最新正式版与本机版本号，忽略本地测试后缀。发现更高版本时显示该版说明，可选择「前往 GitHub 下载」或「暂不更新」。没有更新时提示「当前已是最新版本」。连续检查在 5 分钟内复用结果。
- **自动检查版本更新** 默认关闭。开启并保存后，在启动时和每隔 24 小时检查，仅在有新版时提醒。同一进程对同一版本只自动提醒一次。程序不会自动下载或安装。
- **更新日志** 按版本查看发布说明，支持 Markdown 标题、列表和代码。按 Esc 返回设置。已有日志从本地读取，超过 24 小时再后台刷新。手动刷新复用最近 10 分钟的成功结果。网络异常或 GitHub 限流时保留缓存并延迟重试。

## 关于同步

- 优先使用网易云通过 SMTC 提供的时间轴。没有时间轴时，根据歌名、歌手和专辑在本机 `%LOCALAPPDATA%\NetEase\CloudMusic\webdata\file\playingList` 匹配歌曲 ID 和时长，匹配不到时尝试使用歌词对应的时长。
- 在网易云 3.x 标准桌面窗口展开时，后台通过 `PrintWindow` 在本地识别底栏进度条的分界或拖动手柄中心，按曲目时长换算位置。支持普通界面和歌曲详情页的渐变进度条。只分析底栏附近的像素，不保存或上传图像。实际精度受进度条宽度和客户端刷新频率影响。
- 窗口最小化、隐藏、使用不兼容皮肤或没有可用时长时，从最后一次位置按播放状态估算，暂停时停止推进。此时中途启动、拖动或循环播放可能无法即时同步。恢复标准窗口后可重新校准。歌词偏移设置在进度校准后生效。

## 歌词来源与匹配

- 优先按网易云歌曲 ID 取词。未命中时按歌名和歌手搜索，保留 QQ 音乐与 LRCLIB 补词。这些来源不会接管播放进度。
- 支持标准 LRC 与网易云新版逐行 JSON 歌词、译文合并、署名行（作词/作曲/混音等）过滤、多余标题行清理。
- 候选结果按「标题 + 歌手 + 时长」打分，并惩罚伴奏/翻唱/Live/Remix 等版本；歌手不匹配会大幅降分，尽量避免把歌词配到同名翻唱上。
- 结果缓存在本地（最多 500 条，90 天过期），同一首歌再次播放时无需联网。

## 数据与隐私

- 设置：`%APPDATA%\TaskbarLyricsLite\settings.json`
- 更新日志缓存：`%LOCALAPPDATA%\TaskbarLyricsLite\cache\releases-v1.json`
- 歌词缓存：`%LOCALAPPDATA%\TaskbarLyricsLite\cache\lyrics-cache.json`
- 日志：`%LOCALAPPDATA%\TaskbarLyricsLite\logs\app.log`（超过 2 MB 自动轮转）
- 设置界面 WebView2 的本地缓存：`%LOCALAPPDATA%\TaskbarLyricsLite\settings-webview`，界面无外部导航或网络资源
- 开机自启：当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值名 `TaskbarLyricsLite`

本程序不登录任何账号，不收集、不上传收听记录。联网只发生在：向上述公开歌词接口发送当前歌曲的标题、歌手、时长等信息来检索歌词。歌词来源为非官方接口，若接口变更可能导致暂时搜不到歌词，可在日志中查看具体原因。

## 已知限制

- 只针对主显示器的任务栏；多显示器中副屏任务栏不显示。
- 主要适配 Windows 11 的主屏横向任务栏；在经典 Windows 10 任务栏上只使用能够确定边界的空档。任务栏收起、空间太小或无法可靠定位时，歌词会暂时隐藏，而不会占用图标区域。
- 纯音乐或找不到歌词时会显示「歌名 / 纯音乐，请欣赏」或「歌名 / 暂无歌词」的信息卡。
- 默认开启「自动避让」：居中时优先锁定任务栏物理中线，中心没有足够空间时再使用安全空档。可在设置中关闭自动避让，使歌词固定居中（此时可能盖住按钮或通知区域，但不会拦截鼠标点击）。

## 从源码构建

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

### 自动构建与发布

- 推送到 `main` 或向 `main` 提交 PR 时，GitHub Actions 自动构建 Windows x64 单文件版本；在 Actions 的 Artifacts 中下载构建结果。
- 发布新版本时，先更新项目文件中的 Version / FileVersion，再将对应的 `v<版本号>` 标签推送到 main 的提交上；构建通过后自动创建 GitHub Release，附带 EXE、SHA-256 校验文件、本项目 LICENSE 及与实际打包依赖版本对应的 THIRD-PARTY-NOTICES.txt。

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
├─ shot/                      高 DPI 屏幕区域截图
└─ make-icon.py               生成应用图标
```

调试辅助：设置环境变量 `TLL_DUMP=<png 路径>` 可以把覆盖层每一帧的位图导出，便于排查渲染问题。

## 实现说明

- **播放信息**通过系统媒体会话筛选网易云音乐，忽略浏览器和其他播放器。
- **歌词覆盖层**使用独立的透明置顶窗口，避免通过窗口所有权关联 Explorer 的输入队列。窗口不抢焦点、不接收鼠标，使用 `UpdateLayeredWindow` 绘制。前台切换时检查可见性，桌面窗口重排时立即检查任务栏是否遮住歌词，另有每 200 毫秒一次的兜底检查。任务栏重建期间清除旧位置，重新测量后恢复。遇到真正全屏的应用时按设置隐藏。
- **任务栏查询**在后台 MTA 线程执行。自动避让每次最多等待 1.5 秒，超时后先隐藏歌词，至少等 5 秒且上次查询结束后再试。关闭显示歌词后暂停测量，关闭自动避让后仅用 Win32 获取任务栏尺寸。
- **任务栏空档**：根据 UI Automation 缓存的可见控件矩形和通知区域边界选择空档，适配图标左对齐及居中排列。默认居中对齐时优先以当前主屏任务栏的物理中线构造安全对称区域，无足够空间才降级至安全空档；关闭自动避让时直接使用当前任务栏的实测范围固定居中，重新开启时恢复原对齐方式。窗口、任务栏按钮、托盘、显示器分辨率或 DPI 变化均会触发合并重测，另有定时复查；图标挤入时立即按新测量让位。
- **DPI**：Per-Monitor V2，UIA、Win32 屏幕位置及覆盖层尺寸统一为物理像素；只对字号、间距、速度等逻辑量应用一次 DPI 缩放。

## 致谢

- [mo-jinran/Taskbar-Lyrics](https://github.com/mo-jinran/Taskbar-Lyrics)（作者：沫烬染，MIT）：感谢原项目带来的灵感。本项目借鉴「在任务栏空档渲染双行文字歌词」的产品形态及用 UI Automation 定位任务栏区域的思路，窗口、渲染、歌词、设置等均为独立实现，未复用原项目源码或资源。
- 歌词接口来自网易云音乐、QQ 音乐与 [LRCLIB](https://lrclib.net)，版权归各平台与权利人所有。

## 许可

本项目独立实现的代码与文档采用 [MIT](LICENSE) 许可证。

程序中的 .NET 启动器、Windows SDK、WebView2 SDK、Markdig、UI Automation Interop 等第三方组件仍适用各自的版权、许可与使用及再分发条件，不由本项目 MIT 许可证重新授权。详情见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)；构建和正式发版时自动根据实际程序内的组件版本生成对应通知，使用及再分发须遵守这些第三方条款。
