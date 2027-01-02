using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>一个可播放候选：最终直链、真实格式、探测体积（字节，未知为 null）。</summary>
public sealed record ResolvedSource(string Url, string Format, long? SizeBytes);

/// <summary>
/// 多音源直链分流：按 <see cref="SongTrack.Source"/> 选择对应音源客户端解析全曲直链。
/// 新增音源时在此登记路由，播放/下载/队列解析统一走此入口。
/// 播放链路使用 <see cref="ResolveCandidatesAsync"/> 拿到全部已做内容校验的候选，
/// 首个失败可自动轮换下一音源/实例；<see cref="ResolveAsync"/> 仅返回最优一个。
/// </summary>
public static class MusicResolver
{
    /// <summary>解析可播放/可下载全曲直链（最优候选）；失败返回 null。quality 见 <see cref="AudioQuality"/>。</summary>
    public static async Task<string?> ResolveAsync(SongTrack track, string? quality = null)
        => (await ResolveCandidatesAsync(track, quality).ConfigureAwait(false)).FirstOrDefault()?.Url;

    /// <summary>
    /// 解析并返回全部有效候选（已通过音频内容探测），按格式优先级与体积排序。
    /// <paramref name="qualityOrder"/> 为 true（下载子菜单）时按请求音质档位偏好排序首选格式；
    /// 默认 false（播放）沿用“无损&gt;m4a&gt;mp3、同格式体积大者优先”的全局最优顺序。
    /// </summary>
    public static async Task<List<ResolvedSource>> ResolveCandidatesAsync(
        SongTrack track, string? quality = null, bool qualityOrder = false)
    {
        var list = new List<ResolvedSource>();

        try
        {
            switch (track.Source)
            {
                case "酷我":
                {
                    string? u = await KuwoClient
                        .ResolvePlayUrlAsync(track.KuwoRid ?? "", quality).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(u))
                        list.Add(new ResolvedSource(u, NormalizeFormat(GuessExt(u)), null));
                    break;
                }
                case "酷狗":
                {
                    string? u = await KugouClient
                        .ResolvePlayUrlAsync(track.KugouHash ?? "").ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(u))
                        list.Add(new ResolvedSource(u, NormalizeFormat(GuessExt(u)), null));
                    break;
                }
                case "音乐库":
                {
                    // 音乐库为聚合源（上游多为网易/QQ 等），复合 id 内含取链/歌词/封面所需参数
                    var ys = await YinyuekuClient
                        .ResolveAsync(track.YinyuekuId ?? "").ConfigureAwait(false);
                    if (ys is not null) list.Add(ys);
                    break;
                }
                case "咪咕":
                {
                    // 咪咕为独立音源，复合 id 内含 contentId/copyrightId/档位表/歌词地址
                    var mg = await MiguClient
                        .ResolveAsync(track.MiguId ?? "", quality).ConfigureAwait(false);
                    if (mg is not null) list.Add(mg);
                    break;
                }
                default:
                    list.AddRange(await NetEaseClient
                        .ResolveCandidatesAsync(track, quality).ConfigureAwait(false));
                    break;
            }
        }
        catch
        {
            // 解析失败返回已收集部分（可能为空），由播放/下载流程走失败处理
        }

        // 按最终 URL 去重（同一 CDN 签名地址可能被多个聚合源重复返回）
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ResolvedSource>();
        foreach (var c in list)
        {
            if (string.IsNullOrWhiteSpace(c.Url) || !seen.Add(c.Url)) continue;
            result.Add(c);
        }

        string sortQuality = AudioQuality.Normalize(quality);
        result.Sort((a, b) =>
        {
            int rank = (qualityOrder
                ? QualityRankFor(b.Format, sortQuality).CompareTo(QualityRankFor(a.Format, sortQuality))
                : FormatRank(b.Format).CompareTo(FormatRank(a.Format)));
            if (rank != 0) return rank;
            return (b.SizeBytes ?? 0).CompareTo(a.SizeBytes ?? 0);
        });

        // 用最优候选的真实格式/体积回写曲目：播放/下载解析后列表即时校正（如第三方源实际为 flac）。
        // 格式仅在不降低音质优先级时更新，避免低码率 mp3 覆盖官方元数据标出的无损 flac；
        // 格式与体积成对更新，防止“flac 格式 + mp3 体积”错配；体积未知（null）时不覆盖已有值。
        if (result.Count > 0)
        {
            var best = result[0];
            int newRank = FormatRank(best.Format);
            int currentRank = FormatRank(track.Format);
            if (newRank >= currentRank && !string.IsNullOrWhiteSpace(best.Format))
            {
                track.Format = best.Format;
                if (best.SizeBytes is long bestSize && bestSize > 0)
                    track.SizeBytes = bestSize;
            }
        }

        return result;
    }

    /// <summary>格式择优优先级：flac &gt; aac/m4a &gt; mp3/ogg/wma/ape 等，数值越大越优。</summary>
    public static int FormatRank(string? format) =>
        NormalizeFormat(format) switch
        {
            "flac" => 3,
            "m4a" or "aac" or "mp4" => 2,
            _ => 1,
        };

    /// <summary>
    /// 下载按音质档位选择首选格式的打分（仅决定候选顺序，不删除候选，失败仍可轮换）：
    /// 无损优先 flac；高品质优先 m4a/aac（高码率有损），flac/mp3 次之（同分时体积大者优先）；
    /// 普通优先 mp3（标准档、兼容好、体积小），m4a/aac 次之，flac 最后（无 mp3 时仍兜底）。
    /// </summary>
    public static int QualityRankFor(string? format, string? quality)
    {
        string f = NormalizeFormat(format);
        return AudioQuality.Normalize(quality) switch
        {
            AudioQuality.Lossless => f == "flac" ? 3 : (f is "m4a" or "aac" or "mp4" ? 2 : 1),
            AudioQuality.High => f is "m4a" or "aac" or "mp4" ? 3 : (f is "flac" or "mp3" ? 2 : 1),
            _ => f == "mp3" ? 3 : (f is "m4a" or "aac" or "mp4" ? 2 : (f == "flac" ? 1 : 0)),
        };
    }

    /// <summary>从 URL 路径推断扩展名（忽略查询串），默认 mp3。</summary>
    public static string GuessExt(string? url)
    {
        try
        {
            if (!string.IsNullOrEmpty(url))
            {
                string path = new Uri(url).AbsolutePath;
                string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
                if (ext.Length is > 0 and <= 5) return ext;
            }
        }
        catch { }
        return "mp3";
    }

    /// <summary>清洗为合法的小写扩展名（不含点）；非法/空回退 mp3。</summary>
    public static string NormalizeFormat(string? format)
    {
        string f = (format ?? "mp3").Trim().TrimStart('.').ToLowerInvariant();
        if (f.Length is 0 or > 5 || f.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "mp3";
        return f;
    }
}
