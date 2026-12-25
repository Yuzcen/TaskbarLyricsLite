using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarLyricsLite;

public enum TextAlignment
{
    Left = 0,
    Center = 1,
    Right = 2,
}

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
    public bool IncludeOtherPlayers { get; set; } = false;
    public bool ShowTitleCard { get; set; } = true;
    public bool Animate { get; set; } = true;
    public bool AutoAvoid { get; set; } = true;
    public SecondaryMode Secondary { get; set; } = SecondaryMode.TranslationThenNext;

    // 字体与颜色
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    public float PrimarySize { get; set; } = 10.5f;
    public float SecondarySize { get; set; } = 9f;
    public bool PrimaryBold { get; set; } = true;
    public bool SecondaryBold { get; set; } = false;
    public string PrimaryColor { get; set; } = "#FFFFFF";
    public string SecondaryColor { get; set; } = "#FFFFFF";
    public int SecondaryOpacity { get; set; } = 72;
    public TextAlignment Alignment { get; set; } = TextAlignment.Center;
    [JsonIgnore]
    public TextAlignment EffectiveAlignment => AutoAvoid ? Alignment : TextAlignment.Center;

    // 同步与行为
    public int LyricOffsetMs { get; set; }
    public bool HideWhenFullscreen { get; set; } = true;
    public bool AutoStart { get; set; } = false;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = "Microsoft YaHei UI";
        PrimarySize = Math.Clamp(PrimarySize, 6f, 30f);
        SecondarySize = Math.Clamp(SecondarySize, 6f, 26f);
        SecondaryOpacity = Math.Clamp(SecondaryOpacity, 10, 100);
        LyricOffsetMs = Math.Clamp(LyricOffsetMs, -5000, 5000);
        if (!Enum.IsDefined(Secondary)) Secondary = SecondaryMode.TranslationThenNext;
        if (!Enum.IsDefined(Alignment)) Alignment = TextAlignment.Center;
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

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var tmp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("保存设置失败: " + ex.Message);
        }
    }
}

public static class AppPaths
{
    public static string ConfigDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TaskbarLyricsLite");

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskbarLyricsLite");

    public static string LogsDir { get; } = Path.Combine(DataDir, "logs");
    public static string CacheDir { get; } = Path.Combine(DataDir, "cache");
    public static string SettingsFile { get; } = Path.Combine(ConfigDir, "settings.json");
    public static string LogFile { get; } = Path.Combine(LogsDir, "app.log");
    public static string LyricsCacheFile { get; } = Path.Combine(CacheDir, "lyrics-cache.json");
}
