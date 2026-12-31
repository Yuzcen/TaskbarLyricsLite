using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace TaskbarLyricsLite.Smtc;

/// <summary>封面按曲目异步读取。切歌时先撤掉旧图，迟到的结果不能覆盖新曲目。</summary>
internal sealed class TrackCover(Func<string, CancellationToken, Task<byte[]?>> read, Action<Bitmap?> display) : IDisposable
{
    internal const int MaxBytes = 4 * 1024 * 1024;
    private CancellationTokenSource? _request;
    private string? _key;
    private long _nextRead;
    private int _attempts;
    private bool _disposed;

    // 在 WinForms 上下文调用，解码在后台，交给 display 后由显示层负责释放。
    internal async Task UpdateAsync(string? key, long now)
    {
        if (_disposed) return;
        if (_key != key)
        {
            _key = key;
            _request?.Cancel();
            _request = null;
            _attempts = 0;
            _nextRead = 0;
            display(null);
        }
        if (key == null || _request != null || now < _nextRead || _attempts >= 4) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _request = request;
        _attempts++;
        Bitmap? image = null;
        try
        {
            var data = await read(key, request.Token).WaitAsync(request.Token);
            if (data is { Length: > 0 and <= MaxBytes })
                image = await Task.Run(() => Decode(data), request.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (_attempts == 1 && _request == request) Log.Warn("读取歌曲封面失败: " + ex.Message);
        }
        if (_request != request || _disposed || request.IsCancellationRequested)
        {
            image?.Dispose();
            if (_request != request || _disposed) return;
            image = null;
        }
        _request = null;
        // 网易云可能先更新曲目，稍后才提供封面。
        _nextRead = image == null ? now + (400L << (_attempts - 1)) : long.MaxValue;
        if (image != null) display(image);
    }

    private static Bitmap? Decode(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
        if ((long)source.Width * source.Height > 16_777_216) return null;
        var side = Math.Min(source.Width, source.Height);
        var result = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
        try
        {
            using var g = Graphics.FromImage(result);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(source, new Rectangle(0, 0, result.Width, result.Height),
                (source.Width - side) / 2, (source.Height - side) / 2, side, side, GraphicsUnit.Pixel);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    public void Dispose()
    {
        _disposed = true;
        _request?.Cancel();
        _request = null;
    }
}
