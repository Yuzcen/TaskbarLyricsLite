using Markdig;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace TaskbarLyricsLite.UI;

internal sealed record PublishedRelease(Version Version, string Tag, string Date, string Notes)
{
    internal const string Page = "https://github.com/Yuzcen/TaskbarLyricsLite/releases";
    internal const string UpToDate = "当前已是最新版本";
    internal static readonly string Current = typeof(PublishedRelease).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    // 本地测试后缀不代表应回退到同编号的正式版。
    internal static Version? NewerVersion(Uri? location, string current)
    {
        if (location == null || !Version.TryParse(current.Split('-', '+')[0], out var installed))
            throw new InvalidDataException();
        var target = new Uri(new Uri(Page + "/latest"), location);
        const string prefix = Page + "/tag/v";
        if (!target.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal) ||
            !Version.TryParse(target.AbsoluteUri[prefix.Length..], out var remote) ||
            target.AbsoluteUri != prefix + remote)
            throw new InvalidDataException();
        return remote > installed ? remote : null;
    }

    internal static Task<PublishedRelease?> CheckAsync(CancellationToken token) =>
        ReleaseCache.Shared.CheckAsync().WaitAsync(token);

    internal string Status(string current)
    {
        if (!Version.TryParse(current.Split('-', '+')[0], out var installed)) return $"最新正式版 {Tag}";
        if (Version > installed) return $"有新版本可用  {Tag}";
        if (Version == installed && !current.Contains('-')) return "已是最新正式版";
        return $"暂无更高版本，最新正式版为 {Tag}";
    }

    internal static PublishedRelease[] Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var releases = new List<PublishedRelease>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
                !item.TryGetProperty("prerelease", out var pre) || pre.ValueKind != JsonValueKind.False ||
                !item.TryGetProperty("tag_name", out var name) || name.ValueKind != JsonValueKind.String) continue;
            var tag = name.GetString()!;
            var number = tag.StartsWith('v') ? tag[1..] : tag;
            if (!Version.TryParse(number, out var version) || number != version.ToString()) continue;
            var date = item.TryGetProperty("published_at", out var time) && time.ValueKind == JsonValueKind.String &&
                time.TryGetDateTimeOffset(out var published) ? published.ToLocalTime().ToString("yyyy-MM-dd") : "";
            var body = item.TryGetProperty("body", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim() : null;
            releases.Add(new(version, tag, date, string.IsNullOrWhiteSpace(body) ? "此版本未提供更新说明。" : body));
        }
        return releases.OrderByDescending(r => r.Version).ToArray();
    }

    private static readonly MarkdownPipeline Formatting = new MarkdownPipelineBuilder()
        .DisableHtml().UsePipeTables().UseEmphasisExtras().Build();

    internal string Body
    {
        get
        {
            // 版本已在标题栏中显示，保留其他自定义标题。
            int end = Notes.IndexOf('\n');
            return end >= 0 && Notes[..end].TrimEnd() == $"# TaskbarLyricsLite {Tag}"
                ? Notes[(end + 1)..].TrimStart() : Notes;
        }
    }

    internal string RenderHtml() => Markdown.ToHtml(Body, Formatting);

    internal static string ErrorText(Exception ex) => ex switch
    {
        UpdateCheckException => ex.Message,
        OperationCanceledException => "检查超时，请稍后重试",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests }
            => "GitHub 暂时限制了请求，请稍后重试",
        HttpRequestException => "无法连接 GitHub，请检查网络后重试",
        _ => "无法读取版本信息，请稍后重试"
    };

    internal static void OpenPage(PublishedRelease? release)
    {
        var url = release == null ? Page : Page + "/tag/" + release.Tag;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    public override string ToString() => $"{Tag}    {Date}";
}
