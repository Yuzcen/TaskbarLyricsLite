using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskbarLyricsLite.Lyrics;

public sealed class TrackQuery
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public long DurationMs { get; init; }
    public long SongIdHint { get; init; }

    public string CacheKey => TextNorm.Normalize(Title) + "|" + TextNorm.Normalize(Artist);

    public string Describe() => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Title} - {Artist}";
}

public sealed class LyricCandidate
{
    public string Source { get; init; } = "";
    public string Id { get; init; } = "";
    public long NumericId { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public long DurationMs { get; init; }
    public string? Extra { get; init; }
    public bool Instrumental { get; init; }

    public double Score { get; set; }
    public double TitleScore { get; set; }

    public string Describe() => $"{Title} - {Artist} ({DurationMs / 1000.0:F0}s) [{Source}]";
}

public readonly record struct MatchResult(double Score, double Title, double Artist, double Duration, double Penalty);

public static partial class TextNorm
{
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b(feat\.?|ft\.?|featuring|with)\b.*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Featuring();

    private static string Fold(string? input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var s = input.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        // 去掉零宽字符与常见不可见符号
        return s.Replace("\u200b", "").Replace("\ufeff", "").Trim();
    }

    /// <summary>只保留文字与数字（含中日韩文字），用于标题/歌手的紧凑比较。</summary>
    public static string Normalize(string? input)
    {
        var s = Fold(input);
        if (s.Length == 0) return "";
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter or UnicodeCategory.OtherLetter
                or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    /// <summary>去掉括号内容、副标题与 "feat." 后的核心歌名。</summary>
    public static string BaseTitle(string? input)
    {
        var s = Fold(input);
        if (s.Length == 0) return "";
        s = Regex.Replace(s, @"[\(\[【（][^\)\]】）]*[\)\]】）]", " ");
        var dash = Regex.Split(s, @"\s+[-–—]\s+");
        if (dash.Length > 1 && dash[0].Trim().Length > 0) s = dash[0];
        s = Featuring().Replace(s, " ");
        return Normalize(s);
    }

    public static string[] SplitArtists(string? artist)
    {
        var s = Fold(artist);
        if (s.Length == 0) return Array.Empty<string>();
        var parts = Regex.Split(s, @"\s*(?:[/、,，&;；]|\bfeat\.?|\bft\.?|\bfeaturing\b|\bwith\b|\bx\b|\bvs\.?)\s*", RegexOptions.IgnoreCase);
        return parts.Select(Normalize).Where(p => p.Length > 0).Distinct().ToArray();
    }

    /// <summary>基于编辑距离的相似度（0~1）。</summary>
    public static double LevenshteinRatio(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 1;
        // 过长文本先截断，避免无意义开销
        if (a.Length > 80) a = a[..80];
        if (b.Length > 80) b = b[..80];

        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }

            (prev, cur) = (cur, prev);
        }

        var distance = prev[b.Length];
        return 1.0 - (double)distance / Math.Max(a.Length, b.Length);
    }
}

public static class LyricMatcher
{
    /// <summary>候选低于该分数视为不可用。</summary>
    public const double AcceptScore = 0.60;

    /// <summary>歌名相似度低于该值直接丢弃。</summary>
    public const double AcceptTitle = 0.68;

    /// <summary>候选为“纯音乐/无歌词”时可接受的强匹配分数。</summary>
    public const double StrongScore = 0.80;

    private static readonly string[] StrongVersionWords =
    {
        "伴奏", "纯音乐", "钢琴", "吉他", "翻唱", "cover", "remix", "dj", "karaoke", "instrumental",
        "演奏", "弹唱", "八音盒", "古筝", "二胡", "笛子", "口琴", "萨克斯", "女声", "男声", "童声", "童音",
        "萌音", "烟嗓", "戏腔", "加速", "降调", "升调", "变速", "sped up", "nightcore", "slowed", "reverb",
        "8d", "demo", "片段", "试听", "铃声", "串烧", "mashup", "改编", "鬼畜", "纯享", "翻自", "原唱", "翻唱版",
    };

    private static readonly string[] WeakVersionWords =
    {
        "live", "现场", "演唱会", "音乐会", "音乐节", "不插电", "acoustic", "unplugged",
    };

    public static MatchResult Evaluate(TrackQuery query, LyricCandidate cand)
    {
        var title = TitleScore(query.Title, cand.Title);
        var artist = ArtistScore(query.Artist, cand.Artist);
        var duration = DurationScore(query.DurationMs, cand.DurationMs);
        var penalty = VersionPenalty(query.Title, cand.Title);

        // 查询带有明确的歌手时，歌手对不上基本可以断定是翻唱/同名曲，直接压低分数
        if (HasMeaningfulArtist(query.Artist) && artist < 0.55) penalty += 0.35;

        // 官方标识（歌曲 ID）直连时不需要靠分数判断
        var score = 0.50 * title + 0.30 * artist + 0.20 * duration - penalty;
        return new MatchResult(score, title, artist, duration, penalty);
    }

    public static bool HasMeaningfulArtist(string? artist)
    {
        var normalized = TextNorm.Normalize(artist);
        if (normalized.Length == 0) return false;
        return normalized is not ("unknown" or "unknownartist" or "未知" or "未知歌手" or "未知艺术家" or "variousartists" or "群星" or "佚名");
    }

    public static bool IsAcceptable(LyricCandidate cand) =>
        cand.TitleScore >= AcceptTitle && cand.Score >= AcceptScore;

    private static double TitleScore(string? queryTitle, string? candidateTitle)
    {
        var qn = TextNorm.Normalize(queryTitle);
        var cn = TextNorm.Normalize(candidateTitle);
        if (qn.Length == 0 || cn.Length == 0) return 0;
        if (qn == cn) return 1.0;

        var qb = TextNorm.BaseTitle(queryTitle);
        var cb = TextNorm.BaseTitle(candidateTitle);
        if (qb.Length > 0 && qb == cb) return 0.92;

        if (qb.Length >= 2 && cb.Length >= 2 && (qb.Contains(cb, StringComparison.Ordinal) || cb.Contains(qb, StringComparison.Ordinal)))
        {
            var ratio = (double)Math.Min(qb.Length, cb.Length) / Math.Max(qb.Length, cb.Length);
            return 0.70 + 0.18 * ratio;
        }

        var lev = TextNorm.LevenshteinRatio(qb.Length > 0 ? qb : qn, cb.Length > 0 ? cb : cn);
        return lev >= 0.75 ? lev * 0.85 : 0.0;
    }

    private static double ArtistScore(string? queryArtist, string? candidateArtist)
    {
        var qTokens = TextNorm.SplitArtists(queryArtist);
        if (qTokens.Length == 0) return 0.65; // 没有歌手信息时保持中性
        var cTokens = TextNorm.SplitArtists(candidateArtist);
        if (cTokens.Length == 0) return 0.05;

        var qAll = TextNorm.Normalize(queryArtist);
        var cAll = TextNorm.Normalize(candidateArtist);
        if (qAll == cAll) return 1.0;

        var best = 0.0;
        foreach (var q in qTokens)
        {
            foreach (var c in cTokens)
            {
                double s;
                if (q == c) s = 1.0;
                else if (q.Length >= 2 && c.Length >= 2 && (q.Contains(c, StringComparison.Ordinal) || c.Contains(q, StringComparison.Ordinal)))
                    s = 0.80;
                else
                {
                    var lev = TextNorm.LevenshteinRatio(q, c);
                    s = lev >= 0.62 ? lev * 0.78 : 0.0;
                }

                if (s > best) best = s;
            }
        }

        // 整体字符串包含关系（如 "周杰伦" vs "周杰伦 / 费玉清"）
        if (best < 0.78 && qAll.Length >= 2 && cAll.Length >= 2 &&
            (qAll.Contains(cAll, StringComparison.Ordinal) || cAll.Contains(qAll, StringComparison.Ordinal)))
        {
            best = Math.Max(best, 0.78);
        }

        return best;
    }

    private static double DurationScore(long queryMs, long candidateMs)
    {
        if (queryMs <= 0 || candidateMs <= 0) return 0.68; // 未知时长：中性
        var diff = Math.Abs(queryMs - candidateMs);
        if (diff <= 1500) return 1.0;
        if (diff <= 4000) return 0.90;
        if (diff <= 8000) return 0.65;
        if (diff <= 15000) return 0.35;
        if (diff <= 25000) return 0.10;
        return 0.0;
    }

    private static double VersionPenalty(string? queryTitle, string? candidateTitle)
    {
        var q = (queryTitle ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var c = (candidateTitle ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        if (q.Length == 0 || c.Length == 0) return 0;

        var penalty = 0.0;
        foreach (var w in StrongVersionWords)
        {
            if (c.Contains(w, StringComparison.Ordinal) && !q.Contains(w, StringComparison.Ordinal))
            {
                penalty = Math.Max(penalty, 0.30);
            }
        }

        if (penalty == 0)
        {
            foreach (var w in WeakVersionWords)
            {
                if (!c.Contains(w, StringComparison.Ordinal) || q.Contains(w, StringComparison.Ordinal)) continue;
                // live 等英文词需要按词边界匹配，避免误伤普通单词
                if (w[0] is >= 'a' and <= 'z')
                {
                    if (Regex.IsMatch(c, $@"(?<![a-z]){Regex.Escape(w)}(?![a-z])")) penalty = Math.Max(penalty, 0.16);
                }
                else
                {
                    penalty = Math.Max(penalty, 0.16);
                }
            }
        }

        // 候选带有额外括号内容而查询没有：多半是另一个版本
        var qHasBracket = q.IndexOfAny(new[] { '(', '[', '（', '【' }) >= 0;
        var cHasBracket = c.IndexOfAny(new[] { '(', '[', '（', '【' }) >= 0;
        if (cHasBracket && !qHasBracket) penalty += 0.05;

        return penalty;
    }
}
