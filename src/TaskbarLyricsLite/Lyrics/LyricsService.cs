using System.Text.Encodings.Web;
using System.Text.Json;

namespace TaskbarLyricsLite.Lyrics;

public sealed class CacheEntry
{
    public LyricDocument Doc { get; set; } = new();
    public long FetchedAt { get; set; }
    public long LastAccess { get; set; }
}

/// <summary>歌词本地缓存：内存 + %LOCALAPPDATA%\TaskbarLyricsLite\cache\lyrics-cache.json（LRU 500 条）。</summary>
public sealed class LyricsCache
{
    private const int MaxEntries = 500;
    public static readonly TimeSpan NegativeTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(90);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);

    public LyricsCache()
    {
        Load();
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public LyricDocument? Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry)) return null;
            var age = TimeSpan.FromMilliseconds(Now - entry.FetchedAt);
            if (entry.Doc.IsEmpty)
            {
                if (age > NegativeTtl)
                {
                    _entries.Remove(key);
                    return null;
                }

                entry.LastAccess = Now;
                return entry.Doc;
            }

            if (age > MaxAge)
            {
                _entries.Remove(key);
                return null;
            }

            entry.LastAccess = Now;
            return entry.Doc;
        }
    }

    public void Put(string key, LyricDocument doc)
    {
        if (string.IsNullOrEmpty(key)) return;
        lock (_gate)
        {
            var now = Now;
            _entries[key] = new CacheEntry { Doc = doc, FetchedAt = now, LastAccess = now };
            PruneLocked(now);
            SaveLocked();
        }
    }

    private void PruneLocked(long now)
    {
        var nowDt = DateTimeOffset.FromUnixTimeMilliseconds(now);
        var expired = new List<string>();
        foreach (var (key, entry) in _entries)
        {
            var age = nowDt - DateTimeOffset.FromUnixTimeMilliseconds(entry.FetchedAt);
            if ((entry.Doc.IsEmpty && age > NegativeTtl) || age > MaxAge) expired.Add(key);
        }

        foreach (var key in expired) _entries.Remove(key);

        if (_entries.Count <= MaxEntries) return;
        foreach (var key in _entries.OrderByDescending(kv => kv.Value.LastAccess).Skip(MaxEntries).Select(kv => kv.Key).ToList())
            _entries.Remove(key);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(AppPaths.LyricsCacheFile)) return;
            var json = File.ReadAllText(AppPaths.LyricsCacheFile);
            var data = JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(json, JsonOptions);
            if (data == null) return;
            lock (_gate)
            {
                foreach (var (key, entry) in data)
                {
                    if (entry?.Doc == null) continue;
                    _entries[key] = entry;
                }

                PruneLocked(Now);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取歌词缓存失败: " + ex.Message);
        }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.CacheDir);
            var json = JsonSerializer.Serialize(_entries, JsonOptions);
            var tmp = AppPaths.LyricsCacheFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.LyricsCacheFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Warn("保存歌词缓存失败: " + ex.Message);
        }
    }
}

/// <summary>
/// 歌词解析入口。第一轮并发搜索网易云与 QQ 音乐，按“网易云优先”取词；
/// 都没结果时用纯歌名重搜，并同时检索 LRCLIB。每个来源先对候选打分（歌名、歌手、时长、版本关键词）再取词。
/// </summary>
public sealed class LyricsService
{
    private const int MaxCandidatesPerSource = 3;

    private readonly LyricsCache _cache = new();
    private readonly ILyricSource _netEase = new NetEaseSource();
    private readonly ILyricSource _qq = new QqMusicSource();
    private readonly ILyricSource _lrclib = new LrclibSource();

    public LyricDocument? GetCached(TrackQuery query)
    {
        var key = query.CacheKey;
        if (key == "|") return null;
        return _cache.Get(key);
    }

    public async Task<LyricDocument> ResolveAsync(TrackQuery query, CancellationToken ct)
    {
        var key = query.CacheKey;
        if (key != "|")
        {
            var cached = _cache.Get(key);
            if (cached != null) return cached;
        }

        var hadNetworkError = false;
        LyricDocument? pureFallback = null;
        var pureFallbackScore = 0.0;

        using var searchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var searchToken = searchCts.Token;

        LyricDocument Finish(LyricDocument doc)
        {
            try { searchCts.Cancel(); } catch { /* ignore */ }
            if (key != "|") _cache.Put(key, doc);
            return doc;
        }

        // 0. 播放器通过 SMTC Genres 给出歌曲 ID（如 NCM-123456）时直接按 ID 取词
        if (query.SongIdHint > 0)
        {
            try
            {
                var netEase = (NetEaseSource)_netEase;
                var candidate = await netEase.GetCandidateByIdAsync(query.SongIdHint, ct).ConfigureAwait(false);
                if (candidate != null)
                {
                    var doc = await netEase.FetchAsync(candidate, ct).ConfigureAwait(false);
                    if (doc != null && (doc.Lines.Count > 0 || doc.PureMusic))
                    {
                        doc.MatchTitle = candidate.Title;
                        doc.MatchArtist = candidate.Artist;
                        doc.MatchedDurationMs = candidate.DurationMs;
                        if (doc.Lines.Count > 0) CleanLeadingTitleLine(doc, query);
                        Log.Info($"[歌词] 按 ID 命中：{query.Describe()} → 网易云《{candidate.Title}》- {candidate.Artist}，" +
                                 $"{(doc.PureMusic ? "纯音乐" : doc.Lines.Count + " 行")}");
                        return Finish(doc);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                hadNetworkError = true;
                Log.Warn($"按歌曲 ID 取词失败 id={query.SongIdHint}: {ex.Message}");
            }
        }

        var primary = BuildQuery(query.Title, query.Artist);
        var titleOnly = (query.Title ?? "").Trim();
        var hasTitleOnlyVariant = titleOnly.Length > 0 && !string.Equals(titleOnly, primary, StringComparison.OrdinalIgnoreCase);

        // 第一轮：网易云与 QQ 音乐并发搜索，但优先使用网易云的结果
        var neSearchTask = SafeSearchAsync(_netEase, primary, searchToken);
        var qqSearchTask = SafeSearchAsync(_qq, primary, searchToken);

        var neSearch = await neSearchTask.ConfigureAwait(false);
        hadNetworkError |= neSearch.Error;
        if (neSearch.List.Count > 0)
        {
            var r = await TrySourceAsync(_netEase, neSearch.List, query, ct).ConfigureAwait(false);
            hadNetworkError |= r.Error;
            if (r.Doc != null) return Finish(r.Doc);
            if (r.Pure != null)
            {
                pureFallback = r.Pure;
                pureFallbackScore = r.PureScore;
                if (pureFallbackScore >= LyricMatcher.StrongScore) return Finish(pureFallback);
            }
        }

        var qqSearch = await qqSearchTask.ConfigureAwait(false);
        hadNetworkError |= qqSearch.Error;
        if (qqSearch.List.Count > 0)
        {
            var r = await TrySourceAsync(_qq, qqSearch.List, query, ct).ConfigureAwait(false);
            hadNetworkError |= r.Error;
            if (r.Doc != null) return Finish(r.Doc);
            if (r.Pure != null && r.PureScore > pureFallbackScore)
            {
                pureFallback = r.Pure;
                pureFallbackScore = r.PureScore;
                if (pureFallbackScore >= LyricMatcher.StrongScore) return Finish(pureFallback);
            }
        }

        // 第二轮：纯歌名重搜网易云/QQ，并同时查询 LRCLIB
        var lrTask = SafeSearchAsync(_lrclib, primary, searchToken);
        Task<(List<LyricCandidate> List, bool Error)>? neExtraTask = null;
        Task<(List<LyricCandidate> List, bool Error)>? qqExtraTask = null;
        if (hasTitleOnlyVariant)
        {
            neExtraTask = SafeSearchAsync(_netEase, titleOnly, searchToken);
            qqExtraTask = SafeSearchAsync(_qq, titleOnly, searchToken);
        }

        if (neExtraTask != null)
        {
            var extra = await neExtraTask.ConfigureAwait(false);
            hadNetworkError |= extra.Error;
            if (extra.List.Count > 0)
            {
                var r = await TrySourceAsync(_netEase, extra.List, query, ct).ConfigureAwait(false);
                hadNetworkError |= r.Error;
                if (r.Doc != null) return Finish(r.Doc);
                if (r.Pure != null && r.PureScore > pureFallbackScore)
                {
                    pureFallback = r.Pure;
                    pureFallbackScore = r.PureScore;
                }
            }
        }

        if (qqExtraTask != null)
        {
            var extra = await qqExtraTask.ConfigureAwait(false);
            hadNetworkError |= extra.Error;
            if (extra.List.Count > 0)
            {
                var r = await TrySourceAsync(_qq, extra.List, query, ct).ConfigureAwait(false);
                hadNetworkError |= r.Error;
                if (r.Doc != null) return Finish(r.Doc);
                if (r.Pure != null && r.PureScore > pureFallbackScore)
                {
                    pureFallback = r.Pure;
                    pureFallbackScore = r.PureScore;
                }
            }
        }

        var lrSearch = await lrTask.ConfigureAwait(false);
        hadNetworkError |= lrSearch.Error;
        if (lrSearch.List.Count > 0)
        {
            var r = await TrySourceAsync(_lrclib, lrSearch.List, query, ct).ConfigureAwait(false);
            hadNetworkError |= r.Error;
            if (r.Doc != null) return Finish(r.Doc);
            if (r.Pure != null && r.PureScore > pureFallbackScore)
            {
                pureFallback = r.Pure;
                pureFallbackScore = r.PureScore;
            }
        }

        if (pureFallback != null)
        {
            Log.Info($"[歌词] 使用纯音乐结果：{query.Describe()}（匹配 {pureFallbackScore:F2}）");
            return Finish(pureFallback);
        }

        var notFound = new LyricDocument();
        Log.Info($"[歌词] 未找到：{query.Describe()}");
        if (key != "|" && !hadNetworkError) _cache.Put(key, notFound);
        return notFound;
    }

    private static async Task<(List<LyricCandidate> List, bool Error)> SafeSearchAsync(
        ILyricSource source, string query, CancellationToken ct)
    {
        try
        {
            var list = await source.SearchAsync(query, ct).ConfigureAwait(false);
            return (list, false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"{source.Name} 搜索异常: {ex.Message}");
            return (new List<LyricCandidate>(), true);
        }
    }

    private async Task<(LyricDocument? Doc, LyricDocument? Pure, double PureScore, bool Error)> TrySourceAsync(
        ILyricSource source, List<LyricCandidate> raw, TrackQuery query, CancellationToken ct)
    {
        var ranked = Rank(query, raw);
        LyricDocument? pure = null;
        var pureScore = 0.0;

        foreach (var candidate in ranked)
        {
            LyricDocument? doc;
            try
            {
                doc = await source.FetchAsync(candidate, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warn($"{source.Name} 取词异常: {ex.Message}");
                return (null, pure, pureScore, true);
            }

            if (doc == null) continue;
            doc.MatchTitle = candidate.Title;
            doc.MatchArtist = candidate.Artist;
            doc.MatchedDurationMs = candidate.DurationMs;
            if (doc.SongId == 0) doc.SongId = candidate.NumericId;

            if (doc.Lines.Count > 0)
            {
                CleanLeadingTitleLine(doc, query);
                if (doc.Lines.Count > 0)
                {
                    doc.HasTranslation = doc.Lines.Any(l => !string.IsNullOrWhiteSpace(l.Translation));
                    Log.Info($"[歌词] {query.Describe()} → {source.Name}《{candidate.Title}》- {candidate.Artist}" +
                             $"（{candidate.DurationMs / 1000.0:F0}s，匹配 {candidate.Score:F2}，{doc.Lines.Count} 行" +
                             $"{(doc.HasTranslation ? "，含译文" : "")}）");
                    return (doc, pure, pureScore, false);
                }
            }

            if (!doc.PureMusic) continue;
            Log.Info($"[歌词] 纯音乐候选：{query.Describe()} → {source.Name}《{candidate.Title}》- {candidate.Artist}（匹配 {candidate.Score:F2}）");
            if (candidate.Score > pureScore)
            {
                pure = doc;
                pureScore = candidate.Score;
            }
        }

        return (null, pure, pureScore, false);
    }

    /// <summary>去掉 QQ 音乐等歌词开头形如“晴天 - 周杰伦 (Jay Chou)”的标题行。</summary>
    private static void CleanLeadingTitleLine(LyricDocument doc, TrackQuery query)
    {
        if (doc.Lines.Count <= 1) return;
        var first = doc.Lines[0];
        if (first.Time > 3.0) return;
        var text = first.Text;
        if (!text.Contains(" - ", StringComparison.Ordinal)) return;

        var normalizedText = TextNorm.Normalize(text);
        var normalizedTitle = TextNorm.Normalize(query.Title);
        if (normalizedTitle.Length >= 2 && normalizedText.StartsWith(normalizedTitle, StringComparison.Ordinal))
            doc.Lines.RemoveAt(0);
    }

    private static string BuildQuery(string? title, string? artist)
    {
        title = (title ?? "").Trim();
        artist = (artist ?? "").Trim();
        return artist.Length == 0 ? title : $"{title} {artist}";
    }

    private static List<LyricCandidate> Rank(TrackQuery query, List<LyricCandidate> raw)
    {
        foreach (var candidate in raw)
        {
            var m = LyricMatcher.Evaluate(query, candidate);
            candidate.Score = m.Score;
            candidate.TitleScore = m.Title;
        }

        return raw
            .Where(LyricMatcher.IsAcceptable)
            .GroupBy(c => $"{TextNorm.Normalize(c.Title)}|{TextNorm.Normalize(c.Artist)}|{c.DurationMs / 2000}")
            .Select(g => g.OrderByDescending(c => c.Score).First())
            .OrderByDescending(c => c.Score)
            .ThenByDescending(c => c.TitleScore)
            .Take(MaxCandidatesPerSource)
            .ToList();
    }
}
