using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Player.Core.Local;
using Player.Core.Models;

namespace Player.Core.Player;

/// <summary>
/// 播放队列持久化（config\playback-state.json，UTF-8 无 BOM）：保存正在播放队列、
/// 当前索引与播放位置。本地项存文件路径（恢复时重新读取并校验存在），在线项存网易云 id
/// 与元数据。重启后由 VlcPlayer 恢复队列但不自动播放，避免打扰用户。
/// </summary>
public static class PlaybackStateStore
{
    private static string FilePath => Path.Combine(Paths.ConfigDir, "playback-state.json");

    // ---------- DTO ----------

    /// <summary>播放状态快照。</summary>
    public sealed class StateDto
    {
        [JsonPropertyName("currentIndex")] public int CurrentIndex { get; set; }
        [JsonPropertyName("positionMs")] public double PositionMs { get; set; }
        [JsonPropertyName("items")] public List<ItemDto> Items { get; set; } = new();
    }

    /// <summary>队列项快照：Kind=local/online。</summary>
    public sealed class ItemDto
    {
        [JsonPropertyName("kind")] public string Kind { get; set; } = "";

        // 本地项
        [JsonPropertyName("filePath")] public string? FilePath { get; set; }

        // 在线项
        [JsonPropertyName("netEaseId")] public string? NetEaseId { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("kuwoRid")] public string? KuwoRid { get; set; }
        [JsonPropertyName("kugouHash")] public string? KugouHash { get; set; }
        [JsonPropertyName("yinyuekuId")] public string? YinyuekuId { get; set; }
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("artist")] public string Artist { get; set; } = "";
        [JsonPropertyName("album")] public string Album { get; set; } = "";
        [JsonPropertyName("durationMs")] public double DurationMs { get; set; }
        [JsonPropertyName("format")] public string Format { get; set; } = "mp3";
        [JsonPropertyName("coverUrl")] public string? CoverUrl { get; set; }
        [JsonPropertyName("playUrl")] public string? PlayUrl { get; set; }
        [JsonPropertyName("artistImageUrl")] public string? ArtistImageUrl { get; set; }
    }

    // ---------- 保存 ----------

    /// <summary>序列化队列与当前状态。</summary>
    public static void Save(IEnumerable<SongTrack> queue, int currentIndex, double positionMs)
    {
        try
        {
            var dto = new StateDto
            {
                CurrentIndex = currentIndex,
                PositionMs = positionMs,
                Items = queue.Select(ToDto).ToList(),
            };
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(dto, AppJsonContext.Relaxed.StateDto), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("播放状态保存失败", ex);
        }
    }

    // ---------- 读取 ----------

    /// <summary>读取并重建队列（文件不存在/损坏返回空列表）；同时返回当前索引与位置。</summary>
    public static (List<SongTrack> Tracks, int CurrentIndex, double PositionMs) Load()
    {
        if (!File.Exists(FilePath)) return (new List<SongTrack>(), -1, 0);
        try
        {
            var dto = JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJsonContext.Relaxed.StateDto);
            if (dto is null) return (new List<SongTrack>(), -1, 0);

            var tracks = new List<SongTrack>();
            foreach (var item in dto.Items)
            {
                var t = ToTrack(item);
                if (t is not null) tracks.Add(t);
            }
            return (tracks, dto.CurrentIndex, dto.PositionMs);
        }
        catch (Exception ex)
        {
            AppLog.Warn("播放状态读取失败", ex);
            return (new List<SongTrack>(), -1, 0);
        }
    }

    // ---------- 映射 ----------

    private static ItemDto ToDto(SongTrack t)
    {
        if (t.IsLocal)
        {
            return new ItemDto { Kind = "local", FilePath = t.FilePath };
        }
        return new ItemDto
        {
            Kind = "online",
            NetEaseId = t.NetEaseId,
            Source = t.Source,
            KuwoRid = t.KuwoRid,
            KugouHash = t.KugouHash,
            YinyuekuId = t.YinyuekuId,
            Title = t.Title,
            Artist = t.Artist,
            Album = t.Album,
            DurationMs = t.Duration.TotalMilliseconds,
            Format = t.Format,
            CoverUrl = t.CoverUrl,
            PlayUrl = t.PlayUrl,
            ArtistImageUrl = t.ArtistImageUrl,
        };
    }

    private static SongTrack? ToTrack(ItemDto d)
    {
        if (d.Kind == "local")
        {
            // 本地文件：重新读取元数据，文件已删除则丢弃
            if (!string.IsNullOrEmpty(d.FilePath) && File.Exists(d.FilePath))
                return LocalLibrary.ReadOne(d.FilePath);
            return null;
        }

        if (string.IsNullOrEmpty(d.NetEaseId) && string.IsNullOrEmpty(d.KuwoRid) &&
            string.IsNullOrEmpty(d.KugouHash) && string.IsNullOrEmpty(d.YinyuekuId)) return null;
        return new SongTrack
        {
            IsLocal = false,
            NetEaseId = d.NetEaseId,
            Source = string.IsNullOrEmpty(d.Source) ? "网易云" : d.Source!,
            KuwoRid = d.KuwoRid,
            KugouHash = d.KugouHash,
            YinyuekuId = d.YinyuekuId,
            Title = d.Title,
            Artist = d.Artist,
            Album = d.Album,
            Duration = TimeSpan.FromMilliseconds(d.DurationMs),
            Format = string.IsNullOrEmpty(d.Format) ? "mp3" : d.Format,
            CoverUrl = d.CoverUrl,
            PlayUrl = d.PlayUrl,
            ArtistImageUrl = d.ArtistImageUrl,
        };
    }
}
