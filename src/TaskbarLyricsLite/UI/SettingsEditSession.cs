using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarLyricsLite.UI;

/// <summary>One settings window owns a reversible edit session. Persistence is explicit.</summary>
internal sealed class SettingsEditSession
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
    };

    private readonly Action<AppSettings> _live;
    private readonly Func<AppSettings, string?> _commit;
    public AppSettings Baseline { get; private set; }
    public AppSettings Draft { get; private set; }
    public bool Dirty => !Same(Baseline, Draft);

    public SettingsEditSession(AppSettings settings, Action<AppSettings> live, Func<AppSettings, string?> commit)
    {
        Baseline = settings.Clone();
        Draft = settings.Clone();
        _live = live;
        _commit = commit;
    }

    internal static bool Same(AppSettings a, AppSettings b) =>
        JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(b, Json);

    public void Preview(AppSettings settings)
    {
        var next = settings.Clone();
        next.Normalize();
        if (Same(Draft, next)) return;
        try { _live(next.Clone()); }
        catch
        {
            // Restore runtime if a partially applied setting raised an exception.
            try { _live(Draft.Clone()); } catch (Exception rollback) { Log.Warn("恢复预览设置失败: " + rollback.Message); }
            throw;
        }
        Draft = next;
    }

    public string? Commit(AppSettings settings)
    {
        Preview(settings);
        if (!Dirty) return null;
        var error = _commit(Draft.Clone());
        if (error == null) Baseline = Draft.Clone();
        return error;
    }

    public void Revert() => Preview(Baseline);

    public void Reset() => Preview(new AppSettings { AutoStart = Draft.AutoStart });

    /// <summary>Apply a tray action to both the committed baseline and draft without saving unrelated draft edits.</summary>
    public string? External(Action<AppSettings> edit)
    {
        var baseline = Baseline.Clone();
        var draft = Draft.Clone();
        edit(baseline);
        edit(draft);
        baseline.Normalize();
        draft.Normalize();
        var oldDraft = Draft.Clone();
        Preview(draft);
        var error = Same(baseline, Baseline) ? null : _commit(baseline.Clone());
        if (error != null)
        {
            Preview(oldDraft);
            return error;
        }
        Baseline = baseline;
        return null;
    }
}
