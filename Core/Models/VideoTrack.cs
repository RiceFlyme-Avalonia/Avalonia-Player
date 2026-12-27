namespace Player.Core.Models;

/// <summary>
/// 视频数据模型：本地视频文件与在线视频地址统一使用，列表四列
/// （名字 / 格式 / 大小 / 时长）。在线视频网址仅写入配置文件，不在列表中显示。
/// </summary>
public sealed class VideoTrack
{
    /// <summary>视频名（第一列）。</summary>
    public string Title { get; set; } = "";

    /// <summary>格式（第二列）：mp4 / mkv / avi 等小写、不含点。</summary>
    public string Format { get; set; } = "";

    /// <summary>文件大小（第三列原始值，字节）；在线流无大小时为 null。</summary>
    public long? SizeBytes { get; set; }

    /// <summary>时长（第四列原始值）。</summary>
    public TimeSpan Duration { get; set; }

    /// <summary>是否为本地文件（true=本地视频；false=在线网址）。</summary>
    public bool IsLocal { get; set; }

    /// <summary>本地视频绝对路径（本地视频）；在线视频为 null。</summary>
    public string? FilePath { get; set; }

    /// <summary>在线视频网址；仅保存到配置文件，列表不展示。本地视频为 null。</summary>
    public string? Url { get; set; }

    /// <summary>上次保存的播放断点（毫秒）；0 表示从头播。仅在切去播歌曲时保存，直接关窗不记录。</summary>
    public double PositionMs { get; set; }

    // ---------- 列表显示用只读属性 ----------

    /// <summary>时长显示文本 mm:ss（超过 1 小时显示 h:mm:ss）。</summary>
    public string DurationText => SongTrack.FormatDuration(Duration);

    /// <summary>大小显示文本（自动 KB/MB）；未知显示 "—"。</summary>
    public string SizeText => SizeBytes is long b ? SongTrack.FormatSize(b) : "—";
}
