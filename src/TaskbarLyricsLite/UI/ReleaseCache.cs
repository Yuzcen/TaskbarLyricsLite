using System.Net;
using System.Text.Json;

namespace TaskbarLyricsLite.UI;

/// <summary>所有设置窗口共用。关闭窗口只取消等待，不打断已发出且可以复用的请求。</summary>
internal sealed class ReleaseCache
{
    internal sealed record Snapshot(PublishedRelease[] Items, DateTimeOffset FetchedAt,
        string? ETag = null, DateTimeOffset RetryAt = default, string? Error = null);
    internal static readonly ReleaseCache Shared = new(Path.Combine(AppPaths.CacheDir, "releases-v1.json"),
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
            DefaultRequestHeaders = { { "User-Agent", "TaskbarLyricsLite" } }
        });

    private readonly HttpClient _client;
    private readonly string _path;
    private readonly SemaphoreSlim _history = new(1);
    private readonly SemaphoreSlim _latest = new(1);
    private readonly TimeProvider _time;
    private volatile Snapshot _snapshot;
    private DateTimeOffset _nextVersionCheck;
    private Version? _newVersion;
    private bool _requestedNotes;
    private string? _checkError;

    internal ReleaseCache(string path, HttpClient client, TimeProvider? time = null)
    {
        _client = client;
        _path = path;
        _time = time ?? TimeProvider.System;
        _snapshot = new([], default);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 16 * 1024 * 1024 &&
                JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)) is { Items: not null } cached &&
                cached.Items.All(r => r?.Version != null && r.Notes != null &&
                    (r.Tag == "v" + r.Version || r.Tag == r.Version.ToString())))
                _snapshot = cached;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal Snapshot Cached => _snapshot;

    private void Save(Snapshot snapshot)
    {
        _snapshot = snapshot;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(snapshot));
            File.Move(_path + ".tmp", _path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("无法保存更新日志缓存 " + ex.Message);
        }
    }

    private DateTimeOffset RetryAfter(HttpResponseMessage response)
    {
        var now = _time.GetUtcNow();
        var until = now.AddMinutes(5);
        var retry = response.Headers.RetryAfter;
        var suggested = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.Zero);
        if (suggested > until) until = suggested;
        if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values) &&
            long.TryParse(values.FirstOrDefault(), out var seconds) && seconds is > 0 and < 253402300799 &&
            DateTimeOffset.FromUnixTimeSeconds(seconds) > until)
            until = DateTimeOffset.FromUnixTimeSeconds(seconds).AddSeconds(1);
        return until;
    }

    internal async Task<Snapshot> HistoryAsync(bool refresh = false, Version? required = null)
    {
        await _history.WaitAsync().ConfigureAwait(false);
        try
        {
            var old = _snapshot;
            var now = _time.GetUtcNow();
            var age = now - old.FetchedAt;
            var missing = required != null && !old.Items.Any(r => r.Version == required);
            if (now < old.RetryAt || (!missing && old.Error == null && age >= TimeSpan.Zero &&
                age < (refresh ? TimeSpan.FromMinutes(10) : TimeSpan.FromHours(24)))) return old;

            var retry = now.AddMinutes(5);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/Yuzcen/TaskbarLyricsLite/releases?per_page=100");
                if (old.ETag != null && System.Net.Http.Headers.EntityTagHeaderValue.TryParse(old.ETag, out var tag))
                    request.Headers.IfNoneMatch.Add(tag);
                using var response = await _client.SendAsync(request).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotModified)
                    Save(new(old.Items, now, old.ETag));
                else
                {
                    if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                        retry = RetryAfter(response);
                    response.EnsureSuccessStatusCode();
                    var items = PublishedRelease.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (items.Length == 0 && old.Items.Length > 0) throw new InvalidDataException();
                    Save(new(items, now, response.Headers.ETag?.ToString()));
                }
            }
            catch (Exception ex)
            {
                Save(old with { RetryAt = retry, Error = PublishedRelease.ErrorText(ex) });
            }
            return _snapshot;
        }
        finally { _history.Release(); }
    }

    // 最新正式版只查重定向目标。连续点击和自动检查共享五分钟结果。
    internal async Task<PublishedRelease?> CheckAsync()
    {
        await _latest.WaitAsync().ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (now >= _nextVersionCheck)
            {
                _nextVersionCheck = now.AddMinutes(5);
                _checkError = null;
                _requestedNotes = false;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Head, PublishedRelease.Page + "/latest");
                    using var response = await _client.SendAsync(request).ConfigureAwait(false);
                    if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                        _nextVersionCheck = RetryAfter(response);
                    if ((int)response.StatusCode is < 300 or >= 400) response.EnsureSuccessStatusCode();
                    _newVersion = PublishedRelease.NewerVersion(response.Headers.Location, PublishedRelease.Current);
                }
                catch (Exception ex) { _checkError = PublishedRelease.ErrorText(ex); }
            }
            if (_checkError != null) throw new UpdateCheckException(_checkError);
            if (_newVersion == null) return null;
            var item = Cached.Items.FirstOrDefault(r => r.Version == _newVersion);
            if (item != null) return item;
            if (!_requestedNotes)
            {
                _requestedNotes = true;
                await HistoryAsync(required: _newVersion).ConfigureAwait(false);
            }
            return Cached.Items.FirstOrDefault(r => r.Version == _newVersion) ??
                new(_newVersion, "v" + _newVersion, "", "暂时无法读取版本说明，请前往 GitHub 查看。");
        }
        finally { _latest.Release(); }
    }
}

internal sealed class UpdateCheckException(string message) : Exception(message);
