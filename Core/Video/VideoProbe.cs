using TagLib;

namespace Player.Core.Video;

/// <summary>
/// 本地视频时长探测：纯托管 TagLib 读取容器元数据总时长。
/// 不另起 FFmpeg 解码实例；TagLib 不支持的容器（mkv/avi/flv/webm 等）返回 Zero，
/// 由播放时引擎回填兜底。
/// </summary>
public static class VideoProbe
{
    /// <summary>读取本地视频总时长；失败或容器不支持返回 Zero。</summary>
    public static TimeSpan ReadDuration(string path)
    {
        try
        {
            using var tag = TagLib.File.Create(path);
            var duration = tag.Properties.Duration;
            return duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }
}
