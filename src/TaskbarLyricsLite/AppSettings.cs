using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarLyricsLite;

public enum TextAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
}

public enum MotionMode { System, On, Off }

public enum SecondaryMode
{
    /// <summary>有译文显示译文，没有译文时显示下一句。</summary>
    TranslationThenNext = 0,
    TranslationOnly = 1,
    NextOnly = 2,
    None = 3,
}

/// <summary>用户配置，保存在 %APPDATA%\TaskbarLyricsLite\settings.json。</summary>
public sealed class AppSettings
{
    // 歌词显示
    public bool ShowLyrics { get; set; } = true;
    public bool ShowTitleCard { get; set; } = true;
    public bool Animate { get; set; } = true;
    public bool AutoAvoid { get; set; } = true;
    public bool ShowCover { get; set; } = true;
    // 逻辑像素，独立于播放时间偏移。关闭避让时按整个任务栏对齐。
    public int HorizontalOffset { get; set; }
    public int VerticalOffset { get; set; }
    public TextAlignment ManualAlignment { get; set; } = TextAlignment.Center;
    public SecondaryMode Secondary { get; set; } = SecondaryMode.TranslationThenNext;

    // 沿用旧的 FontFamily 键作为主歌词字体，旧配置首次载入时将它复制给副歌词。
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    private string? _secondaryFontFamily;
    public string SecondaryFontFamily
    {
        get => _secondaryFontFamily ?? FontFamily;
        set => _secondaryFontFamily = value;
    }
    public float LineSpacing { get; set; }
    public float LetterSpacing { get; set; }
    public float PrimarySize { get; set; } = 10.5f;
    public float SecondarySize { get; set; } = 9f;
    public bool PrimaryBold { get; set; } = true;
    public bool PrimaryItalic { get; set; }
    public bool PrimaryUnderline { get; set; }
    public bool SecondaryBold { get; set; } = false;
    public bool SecondaryItalic { get; set; }
    public bool SecondaryUnderline { get; set; }
    public string PrimaryColor { get; set; } = "#FFFFFF";
    public string SecondaryColor { get; set; } = "#FFFFFF";
    public int SecondaryOpacity { get; set; } = 72;
    public TextAlignment Alignment { get; set; } = TextAlignment.Center;
    [JsonIgnore]
    public TextAlignment EffectiveAlignment => AutoAvoid ? Alignment : ManualAlignment;
    [JsonIgnore]
    public bool EffectiveCover => ShowCover && EffectiveAlignment != TextAlignment.Center;

    // 同步与行为
    public int LyricOffsetMs { get; set; }
    public bool HideWhenFullscreen { get; set; } = true;
    public bool AutoStart { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public MotionMode SettingsMotion { get; set; } = MotionMode.System;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(FontFamily) || FontFamily.Length > 128) FontFamily = "Microsoft YaHei UI";
        if (string.IsNullOrWhiteSpace(_secondaryFontFamily) || _secondaryFontFamily.Length > 128)
            SecondaryFontFamily = FontFamily;
        HorizontalOffset = Math.Clamp(HorizontalOffset, -600, 600);
        VerticalOffset = Math.Clamp(VerticalOffset, -24, 24);
        LineSpacing = float.IsFinite(LineSpacing) ? Math.Clamp(LineSpacing, -6f, 12f) : 0f;
        LetterSpacing = float.IsFinite(LetterSpacing) ? Math.Clamp(LetterSpacing, -1f, 6f) : 0f;
        PrimarySize = float.IsFinite(PrimarySize) ? Math.Clamp(PrimarySize, 6f, 30f) : 10.5f;
        SecondarySize = float.IsFinite(SecondarySize) ? Math.Clamp(SecondarySize, 6f, 26f) : 9f;
        SecondaryOpacity = Math.Clamp(SecondaryOpacity, 10, 100);
        LyricOffsetMs = Math.Clamp(LyricOffsetMs, -5000, 5000);
        if (!Enum.IsDefined(Secondary)) Secondary = SecondaryMode.TranslationThenNext;
        if (!Enum.IsDefined(SettingsMotion)) SettingsMotion = MotionMode.System;
        if (!Enum.IsDefined(Alignment)) Alignment = TextAlignment.Center;
        if (!Enum.IsDefined(ManualAlignment)) ManualAlignment = TextAlignment.Center;
        PrimaryColor = ColorUtil.NormalizeHex(PrimaryColor, "#FFFFFF");
        SecondaryColor = ColorUtil.NormalizeHex(SecondaryColor, "#FFFFFF");
    }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            var path = AppPaths.SettingsFile;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                {
                    settings.Normalize();
                    return settings;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取设置失败，使用默认设置: " + ex.Message);
        }

        var defaults = new AppSettings();
        defaults.Normalize();
        return defaults;
    }

    public static void Save(AppSettings settings) => TrySave(settings, out _);

    // Write beside the destination so a successful move is atomic. A failed write
    // must not replace the last committed settings; callers can surface the error.
    public static bool TrySave(AppSettings settings, out string? error)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var copy = settings.Clone();
            copy.Normalize();
            var json = JsonSerializer.Serialize(copy, JsonOptions);
            tmp = AppPaths.SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), leaveOpen: true);
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Warn("保存设置失败: " + ex.Message);
            return false;
        }
        finally
        {
            if (tmp is not null)
            {
                try { File.Delete(tmp); }
                catch { /* best effort cleanup of our own temporary file */ }
            }
        }
    }
}

public static class AppPaths
{
    public static string ConfigDir { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarLyricsLite");

    public static string DataDir { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarLyricsLite");

    public static bool IsIsolated { get; private set; }

    // Must be called before settings/cache/log initialization. This never mutates
    // the production directories and is intended for opt-in testing.
    public static void ConfigureIsolation(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(root);
        ConfigDir = Path.Combine(full, "config");
        DataDir = Path.Combine(full, "data");
        IsIsolated = true;
    }

    public static string LogsDir => Path.Combine(DataDir, "logs");
    public static string CacheDir => Path.Combine(DataDir, "cache");
    public static string SettingsFile => Path.Combine(ConfigDir, "settings.json");
    public static string LogFile => Path.Combine(LogsDir, "app.log");
    public static string LyricsCacheFile => Path.Combine(CacheDir, "lyrics-cache.json");
}
