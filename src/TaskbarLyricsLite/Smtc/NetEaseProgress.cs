using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using TaskbarLyricsLite.Lyrics;
using TaskbarLyricsLite.UI;

namespace TaskbarLyricsLite.Smtc;

internal readonly record struct QueueTrack(long Id, long DurationMs);
internal readonly record struct BarSample(long Tick, long PositionMs, long ResolutionMs);

/// <summary>只匹配当前网易云曲目。没有时间轴时从标准桌面播放器进度条校时。</summary>
internal sealed class NetEaseProgress
{
    private Task<BarSample?>? _pending;
    private long _lastRead;
    private int _generation, _pendingGeneration;

    internal void Reset()
    {
        _generation++;
        _lastRead = 0;
    }

    internal async Task<BarSample?> PollAsync(long now, long duration, bool playing)
    {
        if (_pending == null)
        {
            if (duration < 5000) return null;
            var hwnd = Native.FindWindow("OrpheusBrowserHost", null);
            if (hwnd == 0 || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return null;
            var interval = Native.GetForegroundWindow() == hwnd ? 180 : playing ? 1000 : 1800;
            if (_lastRead > 0 && now - _lastRead < interval) return null;
            _lastRead = now;

            // 正常时在本轮返回，不额外等待一次 SMTC 轮询。慢窗口只保留一个后台请求。
            _pendingGeneration = _generation;
            _pending = Task.Run(() => ReadBar(hwnd, duration));
            if (await Task.WhenAny(_pending, Task.Delay(60)) != _pending) return null;
        }
        if (!_pending.IsCompleted) return null;
        var completed = _pending;
        _pending = null;
        if (completed.IsFaulted) Log.Warn("网易云进度条暂不可用 " + completed.Exception?.GetBaseException().Message);
        return _pendingGeneration == _generation && completed.IsCompletedSuccessfully &&
            completed.Result is { } value && Environment.TickCount64 - value.Tick <= 400 ? value : null;
    }

    internal static QueueTrack ReadQueue(string title, string artist, string album)
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NetEase", "CloudMusic", "webdata", "file", "playingList");
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length is <= 0 or > 16 * 1024 * 1024) return default;
            using var json = JsonDocument.Parse(fs);
            return MatchQueue(json.RootElement, title, artist, album);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return default;
        }
    }

    internal static QueueTrack MatchQueue(JsonElement root, string title, string artist, string album)
    {
        static string Name(JsonElement obj) => obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!.Trim() : "";
        if (!root.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array) return default;
        QueueTrack result = default;
        var wanted = TextNorm.Normalize(artist);
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("track", out var track) ||
                !Name(track).Equals(title, StringComparison.OrdinalIgnoreCase) ||
                !track.TryGetProperty("duration", out var d) || d.ValueKind != JsonValueKind.Number ||
                !d.TryGetInt64(out var duration) || duration is < 5000 or > 86400000 ||
                !track.TryGetProperty("id", out var id) || !long.TryParse(id.ToString(), out var songId) || songId <= 0 ||
                !track.TryGetProperty("artists", out var artists) || artists.ValueKind != JsonValueKind.Array) continue;
            if (album.Length > 0 && track.TryGetProperty("album", out var a) &&
                Name(a).Length > 0 && !Name(a).Equals(album, StringComparison.OrdinalIgnoreCase)) continue;
            var names = artists.EnumerateArray().Select(Name).Select(TextNorm.Normalize).ToArray();
            if (wanted.Length == 0 || (!names.Contains(wanted) && string.Concat(names) != wanted)) continue;
            if (result.Id != 0 && result.Id != songId) return default;
            result = new(songId, duration);
        }
        return result;
    }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Native.RECT rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] private static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);

    internal static BarSample? ReadBar(IntPtr hwnd, long duration)
    {
        try
        {
            Native.GetWindowThreadProcessId(hwnd, out var pid);
            using var process = Process.GetProcessById((int)pid);
            if (!process.ProcessName.Equals("cloudmusic", StringComparison.OrdinalIgnoreCase) ||
                Native.IsIconic(hwnd) || !Native.IsWindowVisible(hwnd) || !GetClientRect(hwnd, out var rect)) return null;
            var width = rect.Right;
            var height = rect.Bottom;
            var scale = Native.GetDpiForWindow(hwnd) / 96d;
            if (scale <= 0 || width < 600 || height < 320 || (long)width * height > 10_000_000) return null;
            // 网易云 3.x 的底栏高约 82 DIP。兼容播放器关闭系统缩放的情况。
            var top = height - (int)Math.Ceiling(82 * Math.Max(1, scale) + 4);
            var bottom = height - (int)Math.Floor(82 * Math.Min(1, scale) - 4);
            if (top < 0 || top >= bottom) return null;
            using var bitmap = new Bitmap(width, height);
            using var g = Graphics.FromImage(bitmap);
            var dc = g.GetHdc();
            try
            {
                // PrintWindow asks the player to repaint. Leave its live taskbar
                // thumbnail untouched while the shell is displaying it.
                if (TaskbarLayout.IsPreviewVisible(Native.FindWindow("Shell_TrayWnd", null)) ||
                    IntersectClipRect(dc, 0, top, width, bottom) <= 1 ||
                    !PrintWindow(hwnd, dc, 3 /* PW_CLIENTONLY | PW_RENDERFULLCONTENT */)) return null;
            }
            finally { g.ReleaseHdc(dc); }
            var tick = Environment.TickCount64;
            if (Native.IsIconic(hwnd) || !GetClientRect(hwnd, out var current) ||
                current.Right != width || current.Bottom != height) return null;
            var data = bitmap.LockBits(new Rectangle(0, top, width, bottom - top),
                System.Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
            try
            {
                var row = new int[width];
                foreach (var center in new[] { height - (int)Math.Round(82 * scale), height - 82 })
                {
                    // 从条带中间取相邻行，避开圆角、阴影和上下方的封面图案。
                    var previous = -1;
                    for (int y = center - 1; y <= center + 1; y++)
                    {
                        Marshal.Copy(data.Scan0 + (y - top) * data.Stride, row, 0, width);
                        var edge = FindEdge(row, center == height - 82 ? 1 : scale);
                        if (edge >= 0 && previous >= 0 && Math.Abs(edge - previous) <= 2)
                            return new(tick, duration * edge / width, Math.Max(1, duration / width));
                        previous = edge;
                    }
                    if (scale == 1) break;
                }
            }
            finally { bitmap.UnlockBits(data); }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ExternalException or
            System.ComponentModel.Win32Exception or OutOfMemoryException) { }
        return null;
    }

    // 详情页会随封面改变进度条和背景色。渐变相邻像素变化小，播放位置两侧有明显色阶。
    internal static int FindEdge(ReadOnlySpan<int> row, double scale = 1)
    {
        static int Contrast(int a, int b) => Math.Max(Math.Abs((a & 255) - (b & 255)),
            Math.Max(Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)), Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255))));
        static bool White(int p) => ((p >> 16) & 255) >= 215 && ((p >> 8) & 255) >= 215 && (p & 255) >= 215;
        if (row.Length < 60) return -1;

        int radius = (int)Math.Round(8 * Math.Max(1, scale));
        // 手柄压住浅色段落标记时，两者会连成一片。先定位不带透明度的白色圆心区域。
        for (int x = 0; x < row.Length; x++)
        {
            if ((row[x] & 0xffffff) != 0xffffff) continue;
            int from = x;
            while (x < row.Length && (row[x] & 0xffffff) == 0xffffff) x++;
            if (x - from >= 2 * radius - 3 && x - from <= 2 * radius + 1)
                return (from + x) / 2;
        }
        int edge = -1;
        for (int x = 2; x < row.Length - 2; x++)
        {
            if (Contrast(row[x - 1], row[x]) < 20) continue;
            int left = x - 1, right = x;
            // 将抗锯齿边缘、白色歌曲标记和手柄两侧视作同一处变化。
            while (right < row.Length - 3 && right - left <= 2 * radius + 4 &&
                (White(row[right]) || Contrast(row[right], row[right + 1]) >= 20 ||
                 Contrast(row[right + 1], row[right + 2]) >= 20))
                right++;
            int start = left + 1;
            while (start < right && !White(row[start])) start++;
            int end = start;
            while (end < right && White(row[end])) end++;
            // 悬停时白色手柄覆盖红色或渐变末端，取中心。到达端点时圆形手柄会被裁掉。
            if (White(row[left]) && left <= radius * 2 && White(row[1])) start = 0;
            if (White(row[right]) && right == row.Length - 3 && White(row[^2])) end = row.Length;
            bool clipped = start == 0 || end == row.Length;
            int span = end - start;
            if (span >= (clipped ? radius - 2 : radius + 2) && span <= 2 * radius + 2)
            {
                if (edge >= 0) return -1;
                edge = start == 0 ? Math.Max(0, end - radius) :
                    end == row.Length ? Math.Min(row.Length, start + radius) : (start + end + 1) / 2;
            }
            else if (Contrast(row[left], row[right]) >= 36)
            {
                if (edge >= 0) return -1;
                edge = (left + right + 1) / 2;
            }
            else if (span == 0 && right > left + 1) return -1;
            x = right;
        }
        return edge;
    }
}
