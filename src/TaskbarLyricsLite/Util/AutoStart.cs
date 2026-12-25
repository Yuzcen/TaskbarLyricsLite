using Microsoft.Win32;

namespace TaskbarLyricsLite;

public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TaskbarLyricsLite";

    private static string ExecutablePath
    {
        get
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && Path.GetFileNameWithoutExtension(path)
                    .Equals("TaskbarLyricsLite", StringComparison.OrdinalIgnoreCase))
                return path;
            // 单文件发布时 Assembly.Location 为空，退回程序目录
            return Path.Combine(AppContext.BaseDirectory, "TaskbarLyricsLite.exe");
        }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Apply(bool enabled)
    {
        if (!TryApply(enabled, out var error)) Log.Warn(error ?? "设置开机自启失败");
    }

    public static bool TryApply(bool enabled, out string? error)
    {
        error = null;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (key == null) throw new IOException("无法打开启动项");
            if (enabled)
                key.SetValue(ValueName, $"\"{ExecutablePath}\"", RegistryValueKind.String);
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            error = "设置开机自启失败: " + ex.Message;
            return false;
        }
    }
}
