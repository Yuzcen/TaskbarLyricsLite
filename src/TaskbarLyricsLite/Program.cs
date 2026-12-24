namespace TaskbarLyricsLite;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var demo = args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, "TaskbarLyricsLite_SingleInstance", out var createdNew);
        if (!createdNew)
        {
            // 已有实例：让它把设置窗口带到前台，自己直接退出
            var existing = Native.FindWindow("TaskbarLyricsLiteOverlay", null);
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
            Application.Run(new TrayApp(demo));
        }
        catch (Exception ex)
        {
            Log.Error("程序异常退出", ex);
            MessageBox.Show("程序遇到错误并退出：\n" + ex.Message + "\n\n日志位置：" + AppPaths.LogFile,
                "任务栏歌词 Lite", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
