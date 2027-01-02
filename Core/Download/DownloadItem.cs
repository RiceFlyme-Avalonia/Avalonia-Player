using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Player.Core.Models;

namespace Player.Core.Download;

/// <summary>下载任务状态。</summary>
public enum DownloadStatus
{
    /// <summary>排队等待。</summary>
    Queued,
    /// <summary>下载中。</summary>
    Downloading,
    /// <summary>已暂停（保留半成品，可断点续传）。</summary>
    Paused,
    /// <summary>已完成。</summary>
    Completed,
    /// <summary>失败（可重试）。</summary>
    Failed,
    /// <summary>已取消（删除半成品）。</summary>
    Canceled,
}

/// <summary>
/// 单个下载任务：关联歌曲、目标文件、进度与状态，实现属性变更通知供 UI 实时绑定。
/// 下载循环在后台线程更新这些属性，Avalonia 绑定引擎自动刷新界面。
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties)]
public sealed class DownloadItem : INotifyPropertyChanged
{
    /// <summary>任务唯一 id。</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>关联的歌曲（在线歌曲，含歌名/歌手/直链等）。</summary>
    public SongTrack Track { get; }

    /// <summary>目标文件名（含扩展名）。</summary>
    public string FileName { get; set; }

    /// <summary>完整目标路径。</summary>
    public string FilePath { get; set; }

    private long _totalBytes;
    /// <summary>文件总字节；未知为 0。</summary>
    public long TotalBytes
    {
        get => _totalBytes;
        set => SetField(ref _totalBytes, value);
    }

    private long _receivedBytes;
    /// <summary>已下载字节。</summary>
    public long ReceivedBytes
    {
        get => _receivedBytes;
        set => SetField(ref _receivedBytes, value);
    }

    private DownloadStatus _status = DownloadStatus.Queued;
    /// <summary>当前状态。</summary>
    public DownloadStatus Status
    {
        get => _status;
        set => SetField(ref _status, value);
    }

    private string? _errorMessage;
    /// <summary>失败原因（仅 Failed 时有值）。</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetField(ref _errorMessage, value);
    }

    private double _speedBytesPerSec;
    /// <summary>当前下载速度（字节/秒）。</summary>
    public double SpeedBytesPerSec
    {
        get => _speedBytesPerSec;
        set => SetField(ref _speedBytesPerSec, value);
    }

    /// <summary>完成时间（UTC，可空）。</summary>
    public DateTime? FinishedAt { get; set; }

    private bool _skippedExisting;
    /// <summary>是否因目标文件已存在且大小与远端一致而跳过下载（状态显示“已存在，跳过”）。</summary>
    public bool SkippedExisting
    {
        get => _skippedExisting;
        set
        {
            if (_skippedExisting == value) return;
            _skippedExisting = value;
            Raise(nameof(StatusText));
        }
    }

    /// <summary>本次下载用户选择的音质档位（运行期，不持久化；重试时作为降级链起点）。</summary>
    public string RequestedQuality { get; set; } = AudioQuality.Standard;

    /// <summary>音质降级链（如 无损→高品质→普通），运行期不持久化。</summary>
    public string[] QualityChain { get; set; } = { AudioQuality.Standard };

    /// <summary>当前降级到的音质档下标（运行期，暂停/继续时保持）。</summary>
    public int QualityIndex { get; set; }

    public DownloadItem(SongTrack track, string fileName, string filePath)
    {
        Track = track;
        FileName = fileName;
        FilePath = filePath;
    }

    // ---------- 显示用只读属性 ----------

    /// <summary>歌曲名。</summary>
    public string Title => Track.Title;

    /// <summary>歌手。</summary>
    public string Artist => Track.Artist;

    /// <summary>进度百分比（0-100）；总大小未知时返回 0（进度条改用不确定模式）。</summary>
    public double Progress => TotalBytes > 0 ? Math.Clamp(ReceivedBytes * 100.0 / TotalBytes, 0, 100) : 0;

    /// <summary>进度条值（0-100）。</summary>
    public double ProgressValue => Progress;

    /// <summary>是否为不确定进度（总大小未知）。</summary>
    public bool IsIndeterminate => TotalBytes <= 0 && Status == DownloadStatus.Downloading;

    /// <summary>中文状态文本。</summary>
    public string StatusText => Status switch
    {
        DownloadStatus.Queued => "排队中",
        DownloadStatus.Downloading => "下载中",
        DownloadStatus.Paused => "已暂停",
        DownloadStatus.Completed => SkippedExisting ? "已存在，跳过" : "已完成",
        DownloadStatus.Failed => "失败",
        DownloadStatus.Canceled => "已取消",
        _ => "",
    };

    /// <summary>速度文本（自动 B/KB/MB）。</summary>
    public string SpeedText => Status == DownloadStatus.Downloading
        ? FormatSpeed(SpeedBytesPerSec) : "";

    /// <summary>已下载大小文本。</summary>
    public string ReceivedText => SongTrack.FormatSize(Math.Max(0, ReceivedBytes));

    /// <summary>总大小文本。</summary>
    public string TotalText => TotalBytes > 0 ? SongTrack.FormatSize(TotalBytes) : "未知大小";

    /// <summary>是否处于活动状态（可暂停/取消）。</summary>
    public bool IsActive => Status is DownloadStatus.Downloading or DownloadStatus.Queued;

    /// <summary>是否可暂停。</summary>
    public bool CanPause => Status == DownloadStatus.Downloading;

    /// <summary>是否可继续（暂停/失败时）。</summary>
    public bool CanResume => Status is DownloadStatus.Paused or DownloadStatus.Failed;

    /// <summary>速度格式化。</summary>
    public static string FormatSpeed(double bytesPerSec)
    {
        if (bytesPerSec <= 0) return "0 B/s";
        if (bytesPerSec < 1024) return $"{bytesPerSec:F0} B/s";
        if (bytesPerSec < 1024 * 1024) return $"{bytesPerSec / 1024:F0} KB/s";
        return $"{bytesPerSec / (1024 * 1024):F1} MB/s";
    }

    // ---------- INotifyPropertyChanged ----------
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>设置字段并在变化时通知；进度相关联动字段一并广播。</summary>
    private void SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        // 联动刷新派生属性
        switch (name)
        {
            case nameof(ReceivedBytes):
                Raise(nameof(Progress));
                Raise(nameof(ProgressValue));
                Raise(nameof(ReceivedText));
                break;
            case nameof(TotalBytes):
                Raise(nameof(Progress));
                Raise(nameof(ProgressValue));
                Raise(nameof(TotalText));
                Raise(nameof(IsIndeterminate));
                break;
            case nameof(Status):
                Raise(nameof(StatusText));
                Raise(nameof(IsActive));
                Raise(nameof(CanPause));
                Raise(nameof(CanResume));
                Raise(nameof(IsIndeterminate));
                break;
        }
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
