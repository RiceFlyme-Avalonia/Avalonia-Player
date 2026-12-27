namespace Player.Core;

/// <summary>
/// 在线歌曲音质档位：播放与下载各自可选。
/// 说明：免登公开音源多数仅稳定提供 128k MP3；高品质 / 无损 FLAC 受版权与 VIP 限制，
/// 若当前音源未返回更高音质，解析链路会自动向下回退到可用档位，不卡死播放/下载。
/// </summary>
public static class AudioQuality
{
    /// <summary>标准 MP3（128k，默认）。</summary>
    public const string Standard = "标准MP3";

    /// <summary>高品质（优先 320k / m4a 等更高码率，不可用回退 MP3）。</summary>
    public const string High = "高品质";

    /// <summary>无损 FLAC（音源提供时取无损，否则逐级回退）。</summary>
    public const string Lossless = "无损FLAC";

    /// <summary>全部合法音质档位。</summary>
    public static readonly string[] Known = { Standard, High, Lossless };

    /// <summary>归一化：非法/空值回退到标准 MP3。</summary>
    public static string Normalize(string? quality) =>
        Known.Contains(quality) ? quality! : Standard;

    /// <summary>
    /// 酷我转直链 format 候选（按优先级）：标准 MP3 → 高品质 m4a → 无损 flac。
    /// 实际返回以音源为准；被拒/未找到时由调用方尝试下一个候选。
    /// </summary>
    public static string[] KuwoFormats(string? quality) => Normalize(quality) switch
    {
        High => new[] { "aac", "mp3" },
        Lossless => new[] { "flac", "aac", "mp3" },
        _ => new[] { "mp3" },
    };
}
