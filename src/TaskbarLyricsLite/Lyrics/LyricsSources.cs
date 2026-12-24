using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace TaskbarLyricsLite.Lyrics;

public interface ILyricSource
{
    string Name { get; }

    /// <summary>按关键词搜索候选曲目（不带评分）。</summary>
    Task<List<LyricCandidate>> SearchAsync(string query, CancellationToken ct);

    /// <summary>获取候选曲目的歌词。</summary>
    Task<LyricDocument?> FetchAsync(LyricCandidate candidate, CancellationToken ct);
}

internal static class HttpUtil
{
    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static async Task<string> GetAsync(
        string url,
        string? referer,
        CancellationToken ct,
        string? cookie = null,
        string? userAgent = null,
        int attempts = 2,
        int timeoutMs = 6500)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent ?? BrowserUserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.6");
                if (!string.IsNullOrEmpty(referer)) request.Headers.TryAddWithoutValidation("Referer", referer);
                if (!string.IsNullOrEmpty(cookie)) request.Headers.TryAddWithoutValidation("Cookie", cookie);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(timeoutMs);
                using var response = await Client
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException($"HTTP {(int)response.StatusCode}");

                return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw last ?? new HttpRequestException("请求失败");
    }
}

internal static class JsonHelp
{
    public static string Str(this JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    public static long Long(this JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetInt64(out var l) ? l : (long)v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var s)) return s;
        return 0;
    }

    public static double Dbl(this JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetDouble(out var d) ? d : 0;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) return s;
        return 0;
    }

    public static bool Bool(this JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static bool TryArr(this JsonElement e, string name, out JsonElement arr)
    {
        arr = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out arr) && arr.ValueKind == JsonValueKind.Array;
    }

    public static bool TryObj(this JsonElement e, string name, out JsonElement obj)
    {
        obj = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out obj) && obj.ValueKind == JsonValueKind.Object;
    }
}

/// <summary>网易云音乐歌词源。搜索使用公开搜索接口，歌词使用 LRC / 译文接口。</summary>
public sealed class NetEaseSource : ILyricSource
{
    private const string Referer = "https://music.163.com/";
    private const string Cookie = "os=pc; appver=8.9.70";

    public string Name => "网易云";

    public async Task<List<LyricCandidate>> SearchAsync(string query, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(query);
        Exception? last = null;
        foreach (var endpoint in new[] { "cloudsearch/pc", "search/get" })
        {
            try
            {
                var url = $"https://music.163.com/api/{endpoint}?s={encoded}&type=1&limit=20&offset=0";
                var text = await HttpUtil.GetAsync(url, Referer, ct, Cookie).ConfigureAwait(false);
                var list = ParseSearch(text);
                if (list.Count > 0) return list;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        if (last != null) Log.Warn($"网易云搜索失败: {last.Message}");
        return new List<LyricCandidate>();
    }

    private static List<LyricCandidate> ParseSearch(string text)
    {
        var output = new List<LyricCandidate>();
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (!root.TryObj("result", out var result)) return output; // 返回加密串等异常情况
        if (!result.TryArr("songs", out var songs)) return output;

        foreach (var song in songs.EnumerateArray())
        {
            var id = song.Long("id");
            var name = song.Str("name");
            if (id <= 0 || string.IsNullOrWhiteSpace(name)) continue;

            var artist = "";
            if (song.TryArr("ar", out var ar)) artist = JoinNames(ar, "name");
            else if (song.TryArr("artists", out var artists)) artist = JoinNames(artists, "name");

            var album = song.TryObj("al", out var al) ? al.Str("name")
                : song.TryObj("album", out var alb) ? alb.Str("name") : "";
            var duration = song.Long("dt");
            if (duration <= 0) duration = song.Long("duration");

            output.Add(new LyricCandidate
            {
                Source = "网易云",
                Id = id.ToString(CultureInfo.InvariantCulture),
                NumericId = id,
                Title = name,
                Artist = artist,
                Album = album,
                DurationMs = duration,
            });
        }

        return output;
    }

    private static string JoinNames(JsonElement array, string property)
    {
        var names = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            var n = item.Str(property);
            if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim());
        }

        return string.Join(" / ", names);
    }

    /// <summary>通过歌曲 ID 直接取元数据（用于 NCM-xxx 标识或调试）。</summary>
    public async Task<LyricCandidate?> GetCandidateByIdAsync(long id, CancellationToken ct)
    {
        try
        {
            var url = $"https://music.163.com/api/song/detail?ids=[{id}]";
            var text = await HttpUtil.GetAsync(url, Referer, ct, Cookie).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryArr("songs", out var songs) || songs.GetArrayLength() == 0) return null;
            var song = songs[0];
            var artist = song.TryArr("ar", out var ar) ? JoinNames(ar, "name")
                : song.TryArr("artists", out var artists) ? JoinNames(artists, "name") : "";
            return new LyricCandidate
            {
                Source = "网易云",
                Id = id.ToString(CultureInfo.InvariantCulture),
                NumericId = id,
                Title = song.Str("name"),
                Artist = artist,
                Album = song.TryObj("al", out var al) ? al.Str("name") : "",
                DurationMs = song.Long("dt"),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"网易云歌曲详情失败 id={id}: {ex.Message}");
            return null;
        }
    }

    public async Task<LyricDocument?> FetchAsync(LyricCandidate candidate, CancellationToken ct)
    {
        if (candidate.NumericId <= 0) return null;
        var id = candidate.NumericId;

        string lrc = "", trans = "", yrc = "", ytlrc = "";
        bool pure = false;

        // 老接口返回标准 LRC，最稳定
        try
        {
            var url = $"https://music.163.com/api/song/lyric?id={id}&lv=-1&kv=-1&tv=-1";
            var text = await HttpUtil.GetAsync(url, Referer, ct, Cookie).ConfigureAwait(false);
            ReadLyricJson(text, out lrc, out trans, out _, out _, out pure);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"网易云歌词接口失败 id={id}: {ex.Message}");
        }

        // 新接口补充：逐字歌词 / 新版 JSON 行格式
        if (string.IsNullOrWhiteSpace(lrc) && !pure)
        {
            try
            {
                var url = $"https://music.163.com/api/song/lyric/v1?tv=-1&lv=-1&rv=0&kv=0&yv=0&ytv=0&yrv=0&cp=false&id={id}";
                var text = await HttpUtil.GetAsync(url, Referer, ct, Cookie).ConfigureAwait(false);
                ReadLyricJson(text, out lrc, out trans, out yrc, out ytlrc, out var pure2);
                pure |= pure2;
                if (string.IsNullOrWhiteSpace(lrc)) lrc = yrc;
                if (string.IsNullOrWhiteSpace(trans)) trans = ytlrc;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warn($"网易云歌词 v1 接口失败 id={id}: {ex.Message}");
            }
        }

        LyricDocument Meta() => new()
        {
            SongId = id,
            MatchTitle = candidate.Title,
            MatchArtist = candidate.Artist,
            MatchedDurationMs = candidate.DurationMs,
        };

        return LrcParser.BuildDocument("网易云", lrc, trans, Meta, pure);
    }

    private static void ReadLyricJson(
        string text, out string lrc, out string trans, out string yrc, out string ytlrc, out bool pure)
    {
        lrc = ""; trans = ""; yrc = ""; ytlrc = "";
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryObj("lrc", out var lrcObj)) lrc = lrcObj.Str("lyric");
        if (root.TryObj("tlyric", out var tlyricObj)) trans = tlyricObj.Str("lyric");
        if (root.TryObj("yrc", out var yrcObj)) yrc = yrcObj.Str("lyric");
        if (root.TryObj("ytlrc", out var ytlrcObj)) ytlrc = ytlrcObj.Str("lyric");
        pure = root.Bool("nolyric") || root.Bool("uncollected");
    }
}

/// <summary>QQ 音乐歌词源：匿名搜索对华语原唱很准，作为网易云搜不到原曲时的补充。</summary>
public sealed class QqMusicSource : ILyricSource
{
    private const string Referer = "https://y.qq.com/";

    public string Name => "QQ音乐";

    public async Task<List<LyricCandidate>> SearchAsync(string query, CancellationToken ct)
    {
        // 先走速度很快的 smartbox 联想搜索（通常 0.2~0.8 秒），没有结果再回退到慢一些的网页搜索
        var output = await SearchSmartBoxAsync(query, ct).ConfigureAwait(false);
        if (output.Count > 0) return output;
        return await SearchWebAsync(query, ct).ConfigureAwait(false);
    }

    private async Task<List<LyricCandidate>> SearchSmartBoxAsync(string query, CancellationToken ct)
    {
        var output = new List<LyricCandidate>();
        try
        {
            var url = "https://c.y.qq.com/splcloud/fcgi-bin/smartbox_new.fcg?key=" +
                      Uri.EscapeDataString(query) + "&format=json&g_tk=5381";
            var text = await HttpUtil.GetAsync(url, Referer, ct, attempts: 1, timeoutMs: 5000).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryObj("data", out var data) ||
                !data.TryObj("song", out var song) ||
                !song.TryArr("itemlist", out var items))
            {
                return output;
            }

            foreach (var item in items.EnumerateArray())
            {
                var mid = item.Str("mid");
                var name = item.Str("name");
                if (string.IsNullOrWhiteSpace(mid) || string.IsNullOrWhiteSpace(name)) continue;
                if (!mid.All(char.IsLetterOrDigit)) continue;

                output.Add(new LyricCandidate
                {
                    Source = "QQ音乐",
                    Id = mid,
                    Title = name,
                    Artist = item.Str("singer"),
                    DurationMs = 0, // smartbox 不提供时长，评分时按未知处理
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"QQ 音乐 smartbox 搜索失败: {ex.Message}");
        }

        return output;
    }

    private async Task<List<LyricCandidate>> SearchWebAsync(string query, CancellationToken ct)
    {
        var url = "https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w=" + Uri.EscapeDataString(query) +
                  "&format=json&p=1&n=15&cr=1&new_json=1&aggr=1";
        var output = new List<LyricCandidate>();
        try
        {
            var text = await HttpUtil.GetAsync(url, Referer, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!root.TryObj("data", out var data) || !data.TryObj("song", out var song) || !song.TryArr("list", out var list))
                return output;

            foreach (var item in list.EnumerateArray())
            {
                var mid = item.Str("mid");
                var name = item.Str("name");
                if (string.IsNullOrWhiteSpace(mid) || string.IsNullOrWhiteSpace(name)) continue;
                if (!mid.All(char.IsLetterOrDigit)) continue;

                var artist = "";
                if (item.TryArr("singer", out var singers)) artist = JoinNames(singers, "name");
                var album = item.TryObj("album", out var al) ? al.Str("name") : "";
                var durationMs = item.Long("interval") * 1000;

                output.Add(new LyricCandidate
                {
                    Source = "QQ音乐",
                    Id = mid,
                    Title = name,
                    Artist = artist,
                    Album = album,
                    DurationMs = durationMs,
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"QQ 音乐搜索失败: {ex.Message}");
        }

        return output;
    }

    private static string JoinNames(JsonElement array, string property)
    {
        var names = new List<string>();
        foreach (var item in array.EnumerateArray())
        {
            var n = item.Str(property);
            if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim());
        }

        return string.Join(" / ", names);
    }

    public async Task<LyricDocument?> FetchAsync(LyricCandidate candidate, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(candidate.Id)) return null;
        try
        {
            var url = "https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid=" +
                      Uri.EscapeDataString(candidate.Id) + "&format=json&nobase64=1&g_tk=5381";
            var text = await HttpUtil.GetAsync(url, Referer, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.Long("retcode") != 0 && root.Long("code") != 0) return null;
            var lrc = root.Str("lyric");
            var trans = root.Str("trans");

            LyricDocument Meta() => new()
            {
                MatchTitle = candidate.Title,
                MatchArtist = candidate.Artist,
                MatchedDurationMs = candidate.DurationMs,
            };

            return LrcParser.BuildDocument("QQ音乐", lrc, trans, Meta, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"QQ 音乐歌词获取失败 mid={candidate.Id}: {ex.Message}");
            return null;
        }
    }
}

/// <summary>LRCLIB 歌词源：开放接口，无需鉴权，作为最后的补充。</summary>
public sealed class LrclibSource : ILyricSource
{
    private const string UserAgent = "TaskbarLyricsLite/1.0 (Windows; taskbar lyrics client)";

    public string Name => "LRCLIB";

    public async Task<List<LyricCandidate>> SearchAsync(string query, CancellationToken ct)
    {
        var output = new List<LyricCandidate>();
        try
        {
            var url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query);
            var text = await HttpUtil.GetAsync(url, null, ct, userAgent: UserAgent).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return output;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var synced = item.Str("syncedLyrics");
                var instrumental = item.Bool("instrumental");
                if (string.IsNullOrWhiteSpace(synced) && !instrumental) continue;

                var id = item.Long("id");
                var name = item.Str("trackName");
                if (string.IsNullOrWhiteSpace(name)) continue;

                output.Add(new LyricCandidate
                {
                    Source = "LRCLIB",
                    Id = id.ToString(CultureInfo.InvariantCulture),
                    NumericId = id,
                    Title = name,
                    Artist = item.Str("artistName"),
                    Album = item.Str("albumName"),
                    DurationMs = (long)Math.Round(item.Dbl("duration") * 1000),
                    Extra = synced,
                    Instrumental = instrumental,
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"LRCLIB 搜索失败: {ex.Message}");
        }

        return output;
    }

    public Task<LyricDocument?> FetchAsync(LyricCandidate candidate, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(candidate.Extra) && !candidate.Instrumental)
            return Task.FromResult<LyricDocument?>(null);

        LyricDocument Meta() => new()
        {
            SongId = candidate.NumericId,
            MatchTitle = candidate.Title,
            MatchArtist = candidate.Artist,
            MatchedDurationMs = candidate.DurationMs,
        };

        var doc = LrcParser.BuildDocument("LRCLIB", candidate.Extra, null, Meta, candidate.Instrumental);
        return Task.FromResult(doc);
    }
}
