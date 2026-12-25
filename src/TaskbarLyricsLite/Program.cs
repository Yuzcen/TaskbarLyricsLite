namespace TaskbarLyricsLite;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var demo = args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
        var showSettings = args.Contains("--settings", StringComparer.OrdinalIgnoreCase);
        var nativeSettings = args.Contains("--native-settings", StringComparer.OrdinalIgnoreCase);
        var profileIndex = Array.FindIndex(args, a => a.Equals("--isolated-profile", StringComparison.OrdinalIgnoreCase));
        var isolated = profileIndex >= 0;
        const string productionMutex = "TaskbarLyricsLite_SingleInstance";
        var mutexName = productionMutex;
        var isolatedOverlay = isolated && args.Contains("--isolated-overlay", StringComparer.OrdinalIgnoreCase);
        if (isolated)
        {
            if (profileIndex + 1 >= args.Length || args[profileIndex + 1].StartsWith("--"))
                throw new ArgumentException("--isolated-profile requires an independent directory");
            var path = Path.GetFullPath(args[profileIndex + 1]);
            AppPaths.ConfigureIsolation(path);
            mutexName += "_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..20];
        }

        // A full isolated playback test must not cover the same taskbar as the existing production instance.
        // Hold the same production mutex for the lifetime of this explicitly requested test.
        bool guardCreated = true;
        using var overlayGuard = isolatedOverlay ? new Mutex(true, productionMutex, out guardCreated) : null;
        if (!guardCreated)
        {
            MessageBox.Show("任务栏歌词 Lite 已在运行 请先从托盘退出原程序再启动实际歌词测试", "任务栏歌词 Lite",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var mutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            // 已有实例：让它把设置窗口带到前台，自己直接退出
            var existing = isolated ? IntPtr.Zero : Native.FindWindow("TaskbarLyricsLiteOverlay", null);
            if (existing != IntPtr.Zero)
            {
                Log.Info("检测到已有实例，请求其打开设置窗口");
                Native.PostMessage(existing, Native.WM_APP_SHOW_SETTINGS, IntPtr.Zero, IntPtr.Zero);
                return;
            }

            MessageBox.Show(
                "任务栏歌词 Lite 已在运行，请在系统托盘中查看。",
                "任务栏歌词 Lite",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Error("未处理异常", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("未处理异常", e.ExceptionObject as Exception);

        try
        {
            Application.Run(new TrayApp(demo, showSettings, nativeSettings, isolatedOverlay));
        }
        catch (Exception ex)
        {
            Log.Error("程序异常退出", ex);
            MessageBox.Show("程序遇到错误并退出：\n" + ex.Message + "\n\n日志位置：" + AppPaths.LogFile,
                "任务栏歌词 Lite", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
