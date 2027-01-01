using System.Text.Json;
using System.Text.Json.Serialization;
using Player.Core.Models;

namespace Player.Core.Player;

/// <summary>失败曲目持久化文件结构（config\failed-tracks.json）。</summary>
public sealed class FailedTrackFile
{
    [JsonPropertyName("items")]
    public List<FailedTrackEntry> Items { get; set; } = new();
}

/// <summary>单条失败曲目指纹：按稳定音源标识去重，记录失败原因与时间。</summary>
public sealed class FailedTrackEntry
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("artist")] public string Artist { get; set; } = "";
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("failedAt")] public DateTime FailedAt { get; set; }
}

/// <summary>
/// 播放失败曲目持久化（config\failed-tracks.json，UTF-8 无 BOM）。
/// 与播放队列/歌单 DTO 解耦：搜索结果、本地歌曲、歌单、播放队列等任意列表加载时
/// 统一调用 <see cref="ApplyAll"/> 恢复置灰；真正起播成功后 <see cref="Clear"/>。
/// 指纹口径与歌单 TrackKey / 下载 SourceKey 对齐：
/// 本地 local:&lt;完整路径&gt;，在线 ne:/kuwo:/kg:，缺 id 时用 歌名|歌手|时长 兜底。
/// </summary>
public static class FailedTrackStore
{
    private static readonly object _gate = new();
    private static Dictionary<string, FailedTrackEntry> _map = Load();

    private static string FilePath => Path.Combine(Paths.ConfigDir, "failed-tracks.json");

    /// <summary>计算曲目的稳定失败指纹。</summary>
    public static string KeyOf(SongTrack? t)
    {
        if (t is null) return "";

        if (t.IsLocal && !string.IsNullOrWhiteSpace(t.FilePath))
        {
            string full;
            try { full = Path.GetFullPath(t.FilePath); }
            catch { full = t.FilePath; }
            return "local:" + full.ToLowerInvariant();
        }

        return t.Source switch
        {
            "酷我" when !string.IsNullOrEmpty(t.KuwoRid) => "kuwo:" + t.KuwoRid,
            "酷狗" when !string.IsNullOrEmpty(t.KugouHash) => "kg:" + t.KugouHash,
            "音乐库" when !string.IsNullOrEmpty(t.YinyuekuId) => "yk:" + t.YinyuekuId,
            "咪咕" when !string.IsNullOrEmpty(t.MiguId) => "mg:" + t.MiguId,
            _ when !string.IsNullOrEmpty(t.NetEaseId) => "ne:" + t.NetEaseId,
            _ => "meta:" + Norm(t.Title) + "|" + Norm(t.Artist) + "|"
                 + (int)Math.Round(t.Duration.TotalSeconds),
        };
    }

    private static string Norm(string? s) => (s ?? "").Trim().ToLowerInvariant();

    /// <summary>标记失败并立即落盘（同指纹覆盖原因/时间）。</summary>
    public static void Mark(SongTrack? t, string reason)
    {
        if (t is null) return;
        string key = KeyOf(t);
        if (key.Length == 0) return;

        lock (_gate)
        {
            _map[key] = new FailedTrackEntry
            {
                Key = key,
                Title = t.Title ?? "",
                Artist = t.Artist ?? "",
                Reason = reason ?? "",
                FailedAt = DateTime.Now,
            };
            SaveLocked();
        }
    }

    /// <summary>清除失败标记并落盘（起播成功 / 用户手动重试时调用）。</summary>
    public static void Clear(SongTrack? t)
    {
        if (t is null) return;
        string key = KeyOf(t);
        if (key.Length == 0) return;

        lock (_gate)
        {
            if (_map.Remove(key)) SaveLocked();
        }
    }

    /// <summary>该曲目是否存在持久化失败记录。</summary>
    public static bool IsFailed(SongTrack? t)
    {
        if (t is null) return false;
        lock (_gate) return _map.ContainsKey(KeyOf(t));
    }

    /// <summary>若该曲目有失败记录，把运行期 IsFailed 置 true（驱动置灰 UI）。</summary>
    public static void Apply(SongTrack? t)
    {
        if (t is not null && IsFailed(t)) t.IsFailed = true;
    }

    /// <summary>批量恢复置灰状态。</summary>
    public static void ApplyAll(IEnumerable<SongTrack>? tracks)
    {
        if (tracks is null) return;
        foreach (var t in tracks) Apply(t);
    }

    private static Dictionary<string, FailedTrackEntry> Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return new Dictionary<string, FailedTrackEntry>(StringComparer.OrdinalIgnoreCase);

            string json = File.ReadAllText(FilePath);
            var data = JsonSerializer.Deserialize(json, AppJsonContext.Relaxed.FailedTrackFile);
            return data?.Items
                       .Where(i => !string.IsNullOrEmpty(i.Key))
                       .ToDictionary(i => i.Key, i => i, StringComparer.OrdinalIgnoreCase)
                   ?? new Dictionary<string, FailedTrackEntry>(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.Warn("失败曲目记录读取失败", ex);
            return new Dictionary<string, FailedTrackEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            var data = new FailedTrackFile
            {
                Items = _map.Values.OrderByDescending(i => i.FailedAt).ToList(),
            };
            string json = JsonSerializer.Serialize(data, AppJsonContext.Relaxed.FailedTrackFile);
            File.WriteAllText(FilePath, json, new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("失败曲目记录保存失败", ex);
        }
    }
}
