using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Player.Core.Models;

namespace Player.Core.Local;

/// <summary>
/// 本地歌曲库独立持久化：config\local-songs.json（UTF-8 无 BOM、缩进、中文不转义）。
/// 是“本地歌曲”页唯一的歌曲数据源：启动只读取本文件、不扫描磁盘目录；
/// 手动扫描 / 手动添加 / 资源管理器加入 / 下载完成均按文件路径“合并新增或更新”；
/// 清空列表、批量移除、单曲移除只改本文件，不删除音频文件；
/// 仅“删除文件”菜单（含批量勾选删盘）才会真正删除磁盘文件。
/// 所有读-改-写在同一把锁内完成，兼容下载线程与 UI 线程并发入库。
/// </summary>
public static class LocalSongStore
{
    private static string StorePath => Path.Combine(Paths.ConfigDir, "local-songs.json");
    private static readonly object Sync = new();

    /// <summary>歌曲库文件是否已生成（不存在时，首次启动做一次性目录扫描固化迁移）。</summary>
    public static bool Exists()
    {
        lock (Sync) return File.Exists(StorePath);
    }

    /// <summary>读取整个歌曲库；文件不存在或损坏时返回空列表，不阻断启动。</summary>
    public static List<SongTrack> LoadTracks()
    {
        lock (Sync) return LoadCore();
    }

    /// <summary>整体覆盖写回歌曲库（先写临时文件再原子替换，避免写一半损坏）。</summary>
    public static void SaveTracks(IEnumerable<SongTrack> tracks)
    {
        lock (Sync) SaveCore(tracks);
    }

    /// <summary>
    /// 原子“读取→合并→写回”：把 incoming 按本地绝对路径并入当前库，
    /// 新路径加入、已存在路径用最新标签更新；不删除库中其余条目（扫描是添加/更新，不是替换）。
    /// 返回合并后的完整列表与新增/更新数量；仅在确有变化时写盘。
    /// </summary>
    public static List<SongTrack> AddTracks(
        IEnumerable<SongTrack> incoming, out int added, out int updated)
    {
        lock (Sync)
        {
            var current = LoadCore();
            var merged = Merge(current, incoming, out added, out updated);
            if (added > 0 || updated > 0) SaveCore(merged);
            return merged;
        }
    }

    /// <summary>
    /// 首次升级迁移专用：在同一把锁内完成“判断库文件是否存在 → 合并初始扫描结果 → 落盘”。
    /// 库文件原本不存在时，即使未扫到任何歌曲也写入空数组 [] 作为“已迁移”标记，避免下次启动重复扫描；
    /// 库文件已存在（例如迁移期间下载线程已抢先入库）时仅做合并，不用调用方旧快照整体覆盖，防止并发新增丢失。
    /// </summary>
    public static List<SongTrack> InitializeAndMerge(
        IEnumerable<SongTrack> initial, out int added, out int updated)
    {
        lock (Sync)
        {
            bool existed = File.Exists(StorePath);
            var current = LoadCore();
            var merged = Merge(current, initial, out added, out updated);
            if (!existed || added > 0 || updated > 0) SaveCore(merged);
            return merged;
        }
    }

    /// <summary>
    /// 原子移除指定文件路径的曲目（锁内“读取→删除→写回”），返回移除后的完整列表。
    /// 与下载线程的 <see cref="AddTracks"/> 互斥，避免“读快照后全量覆盖”丢掉并发新增。
    /// </summary>
    public static List<SongTrack> RemovePaths(IEnumerable<string> paths)
    {
        lock (Sync)
        {
            var remove = new HashSet<string>(
                paths.Where(p => !string.IsNullOrWhiteSpace(p)), StringComparer.OrdinalIgnoreCase);
            var current = LoadCore();
            current.RemoveAll(t =>
                !string.IsNullOrWhiteSpace(t.FilePath) && remove.Contains(t.FilePath));
            SaveCore(current);
            return current;
        }
    }

    private static List<SongTrack> LoadCore()
    {
        if (!File.Exists(StorePath)) return new List<SongTrack>();
        try
        {
            var records = JsonSerializer.Deserialize(
                File.ReadAllText(StorePath, Encoding.UTF8),
                AppJsonContext.Relaxed.ListLocalSongRecord);
            if (records is null) return new List<SongTrack>();
            return records
                .Where(r => !string.IsNullOrWhiteSpace(r.FilePath))
                .Select(ToTrack)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLog.Warn("本地歌曲库读取失败", ex);
            return new List<SongTrack>();
        }
    }

    private static void SaveCore(IEnumerable<SongTrack> tracks)
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            var records = tracks
                .Where(t => !string.IsNullOrWhiteSpace(t.FilePath))
                .Select(ToRecord)
                .ToList();
            string json = JsonSerializer.Serialize(records, AppJsonContext.Relaxed.ListLocalSongRecord);
            string tmp = StorePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(StorePath)) File.Move(tmp, StorePath, overwrite: true);
            else File.Move(tmp, StorePath);
        }
        catch (Exception ex)
        {
            AppLog.Warn("本地歌曲库保存失败", ex);
        }
    }

    /// <summary>按文件路径（忽略大小写）合并；返回新列表与新增/更新计数。纯函数，不加锁。</summary>
    public static List<SongTrack> Merge(
        IEnumerable<SongTrack> current,
        IEnumerable<SongTrack> incoming,
        out int added,
        out int updated)
    {
        var map = new Dictionary<string, SongTrack>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in current)
        {
            if (!string.IsNullOrWhiteSpace(t.FilePath)) map[t.FilePath] = t;
        }

        added = 0;
        updated = 0;
        foreach (var t in incoming)
        {
            if (string.IsNullOrWhiteSpace(t.FilePath)) continue;
            if (map.TryGetValue(t.FilePath, out var old))
            {
                if (CopyChangedMetadata(old, t)) updated++;
            }
            else
            {
                map[t.FilePath] = t;
                added++;
            }
        }
        return map.Values.ToList();
    }

    /// <summary>把新扫描到的元数据同步到已有条目；任一字段变化返回 true。路径/音源等身份字段不变。</summary>
    private static bool CopyChangedMetadata(SongTrack old, SongTrack neu)
    {
        bool changed = false;
        if (!string.Equals(old.Title, neu.Title, StringComparison.Ordinal)) { old.Title = neu.Title; changed = true; }
        if (!string.Equals(old.Artist, neu.Artist, StringComparison.Ordinal)) { old.Artist = neu.Artist; changed = true; }
        if (!string.Equals(old.Album, neu.Album, StringComparison.Ordinal)) { old.Album = neu.Album; changed = true; }
        if (!string.Equals(old.Format, neu.Format, StringComparison.OrdinalIgnoreCase)) { old.Format = neu.Format; changed = true; }
        if (old.Duration != neu.Duration) { old.Duration = neu.Duration; changed = true; }
        if (old.SizeBytes != neu.SizeBytes) { old.SizeBytes = neu.SizeBytes; changed = true; }
        if (!string.Equals(old.CoverUrl, neu.CoverUrl, StringComparison.Ordinal)) { old.CoverUrl = neu.CoverUrl; changed = true; }
        return changed;
    }

    /// <summary>local-songs.json 持久化 DTO（仅保存展示/播放所需字段，运行期勾选/去重状态不入库）。</summary>
    public sealed class LocalSongRecord
    {
        [JsonPropertyName("filePath")] public string FilePath { get; set; } = "";
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("artist")] public string Artist { get; set; } = "";
        [JsonPropertyName("album")] public string Album { get; set; } = "";
        [JsonPropertyName("durationMs")] public double DurationMs { get; set; }
        [JsonPropertyName("sizeBytes")] public long? SizeBytes { get; set; }
        [JsonPropertyName("format")] public string Format { get; set; } = "";
        [JsonPropertyName("coverUrl")] public string? CoverUrl { get; set; }
    }

    private static LocalSongRecord ToRecord(SongTrack t) => new()
    {
        FilePath = t.FilePath ?? "",
        Title = t.Title,
        Artist = t.Artist,
        Album = t.Album,
        DurationMs = t.Duration.TotalMilliseconds,
        SizeBytes = t.SizeBytes,
        Format = t.Format,
        CoverUrl = t.CoverUrl,
    };

    private static SongTrack ToTrack(LocalSongRecord r) => new()
    {
        IsLocal = true,
        Source = "本地",
        FilePath = r.FilePath,
        Title = r.Title,
        Artist = r.Artist,
        Album = r.Album,
        Duration = TimeSpan.FromMilliseconds(r.DurationMs),
        SizeBytes = r.SizeBytes,
        Format = r.Format,
        CoverUrl = r.CoverUrl,
    };
}
