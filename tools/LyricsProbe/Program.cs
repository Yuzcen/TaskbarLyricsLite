using System.Text;
using TaskbarLyricsLite.Lyrics;

Console.OutputEncoding = Encoding.UTF8;
var service = new LyricsService();
string[] queries = args.Length > 0 ? args : new[]
{
    "晴天|周杰伦|270000",
    "夜曲|周杰伦|226000",
    "i want|氟西汀海|167000",
    "Yellow|Coldplay|267000",
    "生きていたんだよな|あいみょん|194000",
    "不存在的歌曲名xyz|不存在的歌手|200000",
};
foreach (var q in queries)
{
    var parts = q.Split('|');
    var query = new TrackQuery
    {
        Title = parts[0],
        Artist = parts.Length > 1 ? parts[1] : "",
        DurationMs = parts.Length > 2 && long.TryParse(parts[2], out var d) ? d : 0,
    };
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var doc = await service.ResolveAsync(query, CancellationToken.None);
    sw.Stop();
    Console.WriteLine($"==== {query.Describe()} ({query.DurationMs / 1000}s) -> {sw.ElapsedMilliseconds}ms");
    if (doc.Lines.Count == 0)
    {
        Console.WriteLine($"  lines=0 pure={doc.PureMusic} source={doc.Source}");
        continue;
    }
    Console.WriteLine($"  source={doc.Source} match={doc.MatchTitle} - {doc.MatchArtist} lines={doc.Lines.Count} translation={doc.HasTranslation}");
    foreach (var line in doc.Lines.Take(4))
        Console.WriteLine($"    [{line.Time,6:F2}] {line.Text}  ||  {line.Translation}");
}
