namespace TaskbarLyricsLite.UI;

internal static class OpenSourceLicenses
{
    internal static string Read(bool thirdParty)
    {
        var resource = thirdParty ? "TaskbarLyricsLite.THIRD-PARTY-NOTICES.txt" : "TaskbarLyricsLite.LICENSE";
        using var stream = typeof(OpenSourceLicenses).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"缺少内嵌许可证 {resource}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
