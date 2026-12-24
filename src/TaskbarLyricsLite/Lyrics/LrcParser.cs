using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TaskbarLyricsLite.Lyrics;

public sealed class LyricLine
{
    /// <summary>行开始时间（秒）。</summary>
    public double Time { get; set; }

    public string Text { get; set; } = "";

    /// <summary>对应译文，没有则为空串。</summary>
    public string Translation { get; set; } = "";
}

public sealed class LyricDocument
{
    public List<LyricLine> Lines { get; set; } = new();
    public bool HasTranslation { get; set; }
    public bool PureMusic { get; set; }
    public string Source { get; set; } = "";
    public long SongId { get; set; }
    public string MatchTitle { get; set; } = "";
    public string MatchArtist { get; set; } = "";
    public long MatchedDurationMs { get; set; }

    public bool IsEmpty => Lines.Count == 0 && !PureMusic;
}

/// <summary>
/// LRC 解析器。同时支持标准 LRC、网易云新版 JSON 行格式（{"t":0,"c":[{"tx":"..."}]}），
/// 以及逐字歌词中形如 "(123,45,0)" 的字级时间标记清理。
/// </summary>
public static class LrcParser
{
    private static readonly Regex TimeTag = new(
        @"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WordTime = new(
        @"\(\s*\d+\s*,\s*\d+\s*,\s*\d+\s*\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // 常见制作人员署名行（“作词：”“混音工程：”等）。只匹配行首的“角色：”形式，避免误伤歌词正文。
    private static readonly Regex CreditLine = new(
        @"^\s*(作词|作曲|编曲|制作人|制作|监制|出品|出品人|出品方|联合出品|发行|发行公司|词|曲|编|" +
        @"歌|演唱|演唱者|原唱|原唱歌手|歌手|声优|配音|CV|" +
        @"录音|录音师|录音助理|录音工程|录音室|录音棚|混音|混音师|混音助理|混音工程|混音室|母带|母带处理|母带工程|母带后期处理|后期|后期制作|缩混|" +
        @"和声|合声|合声编写|和声编写|和音|伴唱|配唱|配唱制作人|人声|人声编辑|声乐|声乐指导|" +
        @"吉他|贝斯|鼓|键盘|钢琴|弦乐|弦乐编写|小提琴|中提琴|大提琴|长笛|双簧管|单簧管|小号|长号|圆号|竖琴|打击乐|合成器|管弦乐|" +
        @"策划|统筹|企划|文案|宣传|营销|版权|行政|财务|法务|经纪|制作统筹|音乐总监|制作总监|艺人统筹|制作助理|企划统筹|" +
        @"封面|封面设计|摄影|设计|导演|剪辑|调色|特效|MV|" +
        @"OP|SP|Produced\s+by|Composed\s+by|Written\s+by|Lyrics?\s+by|Arranged\s+by|Mixed\s+by|Mastered\s+by|" +
        @"Lyricist|Composer|Arranger|Publisher|Publishing|Recording|Mixing|Mastering|Vocal|Vocals|Backing\s+Vocals?|" +
        @"Guitar|Bass|Drums|Keys|Piano|Strings|Programmed|Programming|Engineer|Production|A&R|Marketing|Design|Artwork|Photography)" +
        @"\s*[:：∶]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex CreditSuffixLine = new(
        @"^\s*[\u4e00-\u9fa5A-Za-z& ]{2,14}(工程|工程师|助理|制作人|编写|录音师|混音师|母带师|监制|统筹|策划人?|出品人?|设计师?)\s*[:：∶]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex PureLine = new(
        @"纯音乐|没有填词|请您?欣赏|此歌曲为|instrumental",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex MultiSpace = new(@"\s+", RegexOptions.Compiled);

    public static bool IsCredit(string text) => CreditLine.IsMatch(text) || CreditSuffixLine.IsMatch(text);

    public static bool IsPureText(string text) => text.Length <= 60 && PureLine.IsMatch(text);

    /// <summary>解析歌词文本（不删除制作人员信息）。</summary>
    public static List<LyricLine> Parse(string? raw)
    {
        var result = new List<LyricLine>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        raw = raw.Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('\uFEFF');
        foreach (var rawLine in raw.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (line[0] == '{')
            {
                TryParseJsonLine(line, result);
                continue;
            }

            if (line[0] != '[') continue;
            var matches = TimeTag.Matches(line);
            if (matches.Count == 0) continue; // [ti:]、[ar:] 等元数据

            var last = matches[^1];
            var text = CleanText(line[(last.Index + last.Length)..]);
            if (text.Length == 0) continue;

            foreach (Match m in matches)
            {
                var time = ParseTime(m);
                if (time >= 0) result.Add(new LyricLine { Time = time, Text = text });
            }
        }

        result.Sort((a, b) => a.Time.CompareTo(b.Time));
        return Dedupe(result);
    }

    private static void TryParseJsonLine(string line, List<LyricLine> result)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (!root.TryGetProperty("t", out var tEl) || tEl.ValueKind != JsonValueKind.Number) return;
            var ms = tEl.GetDouble();
            if (ms < 0) return; // 负时间是制作人员信息
            if (!root.TryGetProperty("c", out var cEl) || cEl.ValueKind != JsonValueKind.Array) return;

            var sb = new StringBuilder();
            foreach (var part in cEl.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object
                    && part.TryGetProperty("tx", out var tx)
                    && tx.ValueKind == JsonValueKind.String)
                {
                    sb.Append(tx.GetString());
                }
            }

            var text = CleanText(WordTime.Replace(sb.ToString(), ""));
            if (text.Length > 0) result.Add(new LyricLine { Time = ms / 1000.0, Text = text });
        }
        catch (JsonException)
        {
            // 不是合法的 JSON 行，忽略
        }
    }

    private static double ParseTime(Match m)
    {
        var minutes = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var seconds = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var fraction = 0.0;
        if (m.Groups[3].Success)
        {
            var f = m.Groups[3].Value;
            var value = double.Parse(f, CultureInfo.InvariantCulture);
            fraction = f.Length switch
            {
                1 => value / 10.0,
                2 => value / 100.0,
                _ => value / 1000.0,
            };
        }

        return minutes * 60.0 + seconds + fraction;
    }

    public static string CleanText(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = text.Replace('\u3000', ' ').Replace("\u200b", "").Replace("\ufeff", "");
        return MultiSpace.Replace(text, " ").Trim();
    }

    private static List<LyricLine> Dedupe(List<LyricLine> lines)
    {
        if (lines.Count < 2) return lines;
        var output = new List<LyricLine>(lines.Count);
        foreach (var line in lines)
        {
            if (output.Count > 0)
            {
                var prev = output[^1];
                if (Math.Abs(prev.Time - line.Time) < 0.0005 && prev.Text == line.Text) continue;
            }

            output.Add(line);
        }

        return output;
    }

    /// <summary>把译文按时间就近合并进正文（±0.8 秒内）。</summary>
    public static void MergeTranslation(List<LyricLine> original, List<LyricLine> translated)
    {
        if (original.Count == 0 || translated.Count == 0) return;

        var trans = translated.Where(t => !string.IsNullOrWhiteSpace(t.Text) && !IsCredit(t.Text)).ToList();
        if (trans.Count == 0) return;

        var j = 0;
        foreach (var line in original)
        {
            while (j + 1 < trans.Count &&
                   Math.Abs(trans[j + 1].Time - line.Time) <= Math.Abs(trans[j].Time - line.Time))
            {
                j++;
            }

            var candidate = trans[j];
            if (Math.Abs(candidate.Time - line.Time) > 0.8) continue;
            if (string.IsNullOrWhiteSpace(candidate.Text)) continue;

            var primary = line.Text.Trim();
            var translation = candidate.Text.Trim();

            // 译文与正文完全相同：不重复显示
            if (string.Equals(translation, primary, StringComparison.Ordinal)) continue;

            // 网易云部分歌曲把译文直接附在正文里，如 "I wanna stay（我想留下）"：
            // 把括号里的译文拆到第二行，避免重复显示
            var stripped = false;
            foreach (var (open, close) in new[] { ('（', '）'), ('(', ')') })
            {
                var suffix = open + translation + close;
                if (primary.Length > suffix.Length && primary.EndsWith(suffix, StringComparison.Ordinal))
                {
                    line.Text = primary[..^suffix.Length].TrimEnd();
                    stripped = true;
                    break;
                }
            }

            if (stripped || !string.Equals(translation, line.Text, StringComparison.Ordinal))
                line.Translation = translation;
        }
    }

    /// <summary>
    /// 由原始歌词文本构建歌词文档。返回 null 表示这份数据里既没有歌词也不是纯音乐。
    /// </summary>
    public static LyricDocument? BuildDocument(
        string source, string? rawLrc, string? rawTrans, Func<LyricDocument> createMeta, bool explicitPure)
    {
        var parsed = Parse(rawLrc);
        var lines = parsed.Where(l => !IsCredit(l.Text)).ToList();

        if (lines.Count > 0 && lines.All(l => IsPureText(l.Text)))
        {
            lines.Clear();
            explicitPure = true;
        }

        if (lines.Count > 0)
        {
            var transLines = Parse(rawTrans);
            MergeTranslation(lines, transLines);

            var doc = createMeta();
            doc.Source = source;
            doc.Lines = lines;
            doc.HasTranslation = lines.Any(l => !string.IsNullOrWhiteSpace(l.Translation));
            doc.PureMusic = false;
            return doc;
        }

        // 没有可用歌词行：标记为纯音乐，或视为无歌词
        if (explicitPure || parsed.Count > 0)
        {
            var doc = createMeta();
            doc.Source = source;
            doc.Lines = new List<LyricLine>();
            doc.HasTranslation = false;
            doc.PureMusic = true;
            return doc;
        }

        return null;
    }
}
