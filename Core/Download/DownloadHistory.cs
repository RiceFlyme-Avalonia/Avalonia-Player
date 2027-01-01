using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Player.Core.Models;

namespace Player.Core.Download;

/// <summary>
/// 下载历史持久化（config\downloads.json，UTF-8 无 BOM）：保存下载任务快照与关联歌曲元数据，
/// 重启后由 DownloadManager 重建任务。已完成项保留为历史，暂停/中断项恢复为可继续状态。
/// 用 DTO 隔离持久化结构与运行时对象，文件损坏时回退空列表而不崩溃。
/// </summary>
public static class DownloadHistory
{
    private static string FilePath => Path.Combine(Paths.ConfigDir, "downloads.json");

    // ---------- DTO ----------

    /// <summary>下载任务快照。</summary>
    public sealed class RecordDto
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("status")] public string Status { get; set; } = "";
        [JsonPropertyName("fileName")] public string FileName { get; set; } = "";
        [JsonPropertyName("filePath")] public string FilePath { get; set; } = "";
        [JsonPropertyName("totalBytes")] public long TotalBytes { get; set; }
        [JsonPropertyName("receivedBytes")] public long ReceivedBytes { get; set; }
        [JsonPropertyName("finishedAt")] public DateTime? FinishedAt { get; set; }
        [JsonPropertyName("track")] public TrackDto? Track { get; set; }
    }

    /// <summary>歌曲元数据快照。</summary>
    public sealed class TrackDto
    {
        [JsonPropertyName("netEaseId")] public string? NetEaseId { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("kuwoRid")] public string? KuwoRid { get; set; }
        [JsonPropertyName("kugouHash")] public string? KugouHash { get; set; }
        [JsonPropertyName("yinyuekuId")] public string? YinyuekuId { get; set; }
        [JsonPropertyName("miguId")] public string? MiguId { get; set; }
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

    /// <summary>把当前任务列表写入文件（取消项不保留）。</summary>
    public static void Save(IEnumerable<DownloadItem> items)
    {
        try
        {
            var records = items
                .Where(i => i.Status != DownloadStatus.Canceled)
                .Select(ToDto)
                .ToList();

            var json = JsonSerializer.Serialize(records, AppJsonContext.Relaxed.ListRecordDto);
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(FilePath, json, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载历史保存失败", ex);
        }
    }

    // ---------- 读取 ----------

    /// <summary>读取历史快照；文件不存在/损坏返回空列表。</summary>
    public static List<RecordDto> Load()
    {
        if (!File.Exists(FilePath)) return new List<RecordDto>();
        try
        {
            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize(json, AppJsonContext.Relaxed.ListRecordDto) ?? new List<RecordDto>();
        }
        catch (Exception ex)
        {
            AppLog.Warn("下载历史读取失败", ex);
            return new List<RecordDto>();
        }
    }

    // ---------- 映射 ----------

    /// <summary>音源+曲目唯一标识（下载去重/校验用）。</summary>
    public static string SourceKey(SongTrack track) => track.Source switch
    {
        "酷我" => "kuwo:" + (track.KuwoRid ?? ""),
        "酷狗" => "kg:" + (track.KugouHash ?? ""),
        "音乐库" => "yk:" + (track.YinyuekuId ?? ""),
        "咪咕" => "mg:" + (track.MiguId ?? ""),
        _ => "ne:" + (track.NetEaseId ?? ""),
    };

    private static RecordDto ToDto(DownloadItem item) => new()
    {
        Id = item.Id,
        Status = item.Status.ToString(),
        FileName = item.FileName,
        FilePath = item.FilePath,
        TotalBytes = item.TotalBytes,
        ReceivedBytes = item.ReceivedBytes,
        FinishedAt = item.FinishedAt,
        Track = new TrackDto
        {
            NetEaseId = item.Track.NetEaseId,
            Source = item.Track.Source,
            KuwoRid = item.Track.KuwoRid,
            KugouHash = item.Track.KugouHash,
            YinyuekuId = item.Track.YinyuekuId,
            MiguId = item.Track.MiguId,
            Title = item.Track.Title,
            Artist = item.Track.Artist,
            Album = item.Track.Album,
            DurationMs = item.Track.Duration.TotalMilliseconds,
            Format = item.Track.Format,
            CoverUrl = item.Track.CoverUrl,
            PlayUrl = item.Track.PlayUrl,
            ArtistImageUrl = item.Track.ArtistImageUrl,
        },
    };

    /// <summary>把快照重建为运行时歌曲模型。</summary>
    public static SongTrack ToTrack(TrackDto dto) => new()
    {
        IsLocal = false,
        NetEaseId = dto.NetEaseId,
        Source = string.IsNullOrEmpty(dto.Source) ? "网易云" : dto.Source!,
        KuwoRid = dto.KuwoRid,
        KugouHash = dto.KugouHash,
        YinyuekuId = dto.YinyuekuId,
        MiguId = dto.MiguId,
        Title = dto.Title,
        Artist = dto.Artist,
        Album = dto.Album,
        Duration = TimeSpan.FromMilliseconds(dto.DurationMs),
        Format = string.IsNullOrEmpty(dto.Format) ? "mp3" : dto.Format,
        CoverUrl = dto.CoverUrl,
        PlayUrl = dto.PlayUrl,
        ArtistImageUrl = dto.ArtistImageUrl,
    };
}
