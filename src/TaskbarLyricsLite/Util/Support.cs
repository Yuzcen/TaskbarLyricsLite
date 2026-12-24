using System.Drawing;
using System.Globalization;
using System.Text;

namespace TaskbarLyricsLite;

public static class ColorUtil
{
    /// <summary>把 "#RRGGBB" / "#AARRGGBB" 解析为不透明 RGB 颜色（透明度由单独的设置控制）。</summary>
    public static Color Parse(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 8) s = s.Substring(2); // 忽略原有 alpha，统一由透明度设置控制
        if (s.Length != 6) return fallback;
        if (!int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return fallback;
        return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static string NormalizeHex(string? hex, string fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        var s = hex.Trim();
        if (s.Length == 8) s = "#" + s.Substring(2);
        if (s.Length == 7 && s[0] == '#' && int.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
            return s.ToUpperInvariant();
        return fallback;
    }

    public static Color WithOpacity(Color c, double opacity)
    {
        var a = (int)Math.Round(255 * Math.Clamp(opacity, 0, 1));
        return Color.FromArgb(a, c.R, c.G, c.B);
    }
}

public static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 2 * 1024 * 1024;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex == null ? message : $"{message}: {ex.GetType().Name} {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogsDir);
                var file = new FileInfo(AppPaths.LogFile);
                if (file.Exists && file.Length > MaxBytes)
                {
                    var old = AppPaths.LogFile + ".old";
                    File.Delete(old);
                    File.Move(AppPaths.LogFile, old);
                }

                var line = $"[{DateTime.Now:MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(AppPaths.LogFile, line, Encoding.UTF8);
            }
        }
        catch
        {
            // 日志失败不应影响主流程
        }
    }
}
