using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 多音源直链分流：按 <see cref="SongTrack.Source"/> 选择对应音源客户端解析全曲直链。
/// 新增音源时在此登记路由，播放/下载/队列解析统一走此入口。
/// </summary>
public static class MusicResolver
{
    /// <summary>解析可播放/可下载全曲直链；失败返回 null。quality 见 <see cref="AudioQuality"/>。</summary>
    public static Task<string?> ResolveAsync(SongTrack track, string? quality = null)
    {
        return track.Source switch
        {
            "酷我" => KuwoClient.ResolvePlayUrlAsync(track.KuwoRid ?? "", quality),
            "酷狗" => KugouClient.ResolvePlayUrlAsync(track.KugouHash ?? ""),
            _ => NetEaseClient.ResolvePlayUrlAsync(track, quality),
        };
    }
}
