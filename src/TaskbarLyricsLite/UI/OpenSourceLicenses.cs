namespace TaskbarLyricsLite.UI;

internal static class OpenSourceLicenses
{
    internal static string Read(bool thirdParty)
    {
        if (thirdParty) return ReadResource("TaskbarLyricsLite.THIRD-PARTY-NOTICES.txt");

        const string notice = "Copyright (c) 2026-2027 Taskbar-Lyrics-Lite contributors\n" +
            "本项目按 GPL-3.0-only 授权。您可以按许可证条款修改和再分发。本程序不提供担保。";
        return $"{notice}\n\n{ReadResource("TaskbarLyricsLite.LICENSE")}\n\n" +
            $"v1.0.3 及以前版本的 MIT 声明\n\n{ReadResource("TaskbarLyricsLite.LICENSE-MIT")}";
    }

    private static string ReadResource(string resource)
    {
        using var stream = typeof(OpenSourceLicenses).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"缺少内嵌许可证 {resource}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
