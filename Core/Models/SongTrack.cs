using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Player.Core.Models;

/// <summary>
/// 歌曲数据模型：在线搜索结果与本地歌曲统一使用，对应列表六列
/// （歌曲名 / 歌手 / 专辑 / 时长 / 大小 / 格式），并携带播放、封面、歌词等运行期信息。
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
public sealed class SongTrack : INotifyPropertyChanged
{
    /// <summary>歌曲名（第一列）。</summary>
    public string Title { get; set; } = "";

    /// <summary>歌手（第二列），多歌手用 / 连接。</summary>
    public string Artist { get; set; } = "";

    /// <summary>专辑（第三列）。</summary>
    public string Album { get; set; } = "";

    /// <summary>时长（第四列原始值）。</summary>
    public TimeSpan Duration { get; set; }

    /// <summary>文件大小（第五列原始值，字节）；在线流媒体无大小时为 null。</summary>
    public long? SizeBytes { get; set; }

    /// <summary>格式（第六列）：mp3 / flac / ape 等（小写、不含点）。</summary>
    public string Format { get; set; } = "";

    /// <summary>是否为本地文件（true=本地歌曲；false=在线流媒体）。</summary>
    public bool IsLocal { get; set; }

    /// <summary>本地文件绝对路径（本地歌曲）；在线歌曲为 null。</summary>
    public string? FilePath { get; set; }

    /// <summary>网易云歌曲 id（在线搜索结果）；本地歌曲为 null。</summary>
    public string? NetEaseId { get; set; }

    /// <summary>音源标识：网易云 / 酷我 / 酷狗（本地曲目为空）。</summary>
    public string Source { get; set; } = "网易云";

    /// <summary>酷我歌曲 rid（仅酷我音源使用）。</summary>
    public string? KuwoRid { get; set; }

    /// <summary>酷狗歌曲 FileHash（仅酷狗音源使用）。</summary>
    public string? KugouHash { get; set; }

    /// <summary>音乐库（yinyueku.cn）复合 id：source#id#sign#lyricId[#picId]，仅“音乐库”音源使用。</summary>
    public string? YinyuekuId { get; set; }

    /// <summary>咪咕音乐复合 id：contentId|copyrightId|档位表|lyricUrl，仅“咪咕”音源使用。</summary>
    public string? MiguId { get; set; }

    /// <summary>歌词反查命中的歌词上下文行（未命中为空，列表不显示）。</summary>
    public string? LyricSnippet { get; set; }

    /// <summary>是否存在歌词上下文（供列表控制第二行显隐）。</summary>
    public bool HasSnippet => !string.IsNullOrEmpty(LyricSnippet);

    /// <summary>解析后的可播放地址（在线直链或本地文件路径）。播放前按需解析。</summary>
    public string? PlayUrl { get; set; }

    /// <summary>专辑封面图片地址（http 链接或本地文件路径）。</summary>
    public string? CoverUrl { get; set; }

    /// <summary>歌手写真图片地址。</summary>
    public string? ArtistImageUrl { get; set; }

    /// <summary>批量模式下复选框是否勾选（运行期临时状态，不持久化）。</summary>
    [JsonIgnore]
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            OnPropertyChanged();
        }
    }
    private bool _isChecked;

    /// <summary>是否在歌名前显示复选框（批量模式为 true，运行期临时状态）。</summary>
    [JsonIgnore]
    public bool ShowCheckbox
    {
        get => _showCheckbox;
        set
        {
            if (_showCheckbox == value) return;
            _showCheckbox = value;
            OnPropertyChanged();
        }
    }
    private bool _showCheckbox;

    /// <summary>一键去重所在重复组号（-1 表示非重复项；运行期临时状态，不持久化）。</summary>
    [JsonIgnore] public int DupGroup { get; set; } = -1;

    /// <summary>一键去重中被判定为低音质、默认勾选待删（运行期临时状态，不持久化）。</summary>
    [JsonIgnore] public bool DupWorse { get; set; }

    /// <summary>去重筛选状态下专辑列临时显示的文件名（不含扩展名）；为空则用真实专辑名。</summary>
    [JsonIgnore] public string? AlbumOverride { get; set; }

    /// <summary>文件真实名（不含扩展名）；无本地路径时返回空。</summary>
    public string FileName =>
        string.IsNullOrEmpty(FilePath) ? "" : Path.GetFileNameWithoutExtension(FilePath);

    /// <summary>列表专辑列显示值：去重态优先文件名，否则真实专辑名。</summary>
    public string DisplayAlbum => !string.IsNullOrEmpty(AlbumOverride) ? AlbumOverride : Album;

    /// <summary>是否属于某个重复组（供列表行分组底色判断）。</summary>
    [JsonIgnore] public bool InDupGroup => DupGroup >= 0;

    /// <summary>本次会话内播放失败标记：置灰显示，后续选曲直接跳过（运行期临时状态，不持久化）。</summary>
    [JsonIgnore] public bool IsFailed
    {
        get => _isFailed;
        set
        {
            if (_isFailed == value) return;
            _isFailed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FailOpacity));
        }
    }
    private bool _isFailed;

    /// <summary>失败曲目的显示透明度（置灰）；正常曲目为 1。</summary>
    public double FailOpacity => IsFailed ? 0.45 : 1.0;

    /// <summary>属性变更通知（运行期置灰等状态刷新）。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    // ---------- 列表显示用只读属性 ----------

    /// <summary>时长显示文本 mm:ss（超过 1 小时显示 h:mm:ss）。</summary>
    public string DurationText => FormatDuration(Duration);

    /// <summary>大小显示文本（自动 KB/MB）；未知显示 "—"。</summary>
    public string SizeText => SizeBytes is long b ? FormatSize(b) : "—";

    /// <summary>时长格式化：mm:ss / h:mm:ss。</summary>
    public static string FormatDuration(TimeSpan d)
    {
        if (d <= TimeSpan.Zero) return "—";
        return d.TotalHours >= 1
            ? $"{(int)d.TotalHours}:{d.Minutes:D2}:{d.Seconds:D2}"
            : $"{d.Minutes:D2}:{d.Seconds:D2}";
    }

    /// <summary>字节大小格式化：保留 1 位小数，自动选 KB/MB。</summary>
    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 KB";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:F0} KB";
        return $"{kb / 1024.0:F1} MB";
    }
}
