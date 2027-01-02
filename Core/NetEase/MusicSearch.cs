using System.Text;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 多音源聚合搜索：并行检索网易云、酷我与酷狗，结果按音源分组（网易云在前、酷我、酷狗在后）；
/// 并对候选曲做歌词反查：命中歌词短语的曲目回填 <see cref="SongTrack.LyricSnippet"/>，
/// 仅在正确识别到对应歌词行时才展示上下文。
/// </summary>
public static class MusicSearch
{
    /// <summary>参与歌词反查的候选上限（避免逐首拉歌词过多请求）。</summary>
    private const int LyricCheckLimit = 10;

    /// <summary>聚合搜索：网易云 + 酷我 + 酷狗 + 音乐库 + 咪咕并行，返回带音源标识的统一列表（音乐库/咪咕为聚合或独立源，排在最后）。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var neTask = SafeSearch(NetEaseClient.SearchAsync(keyword));
        var kuwoTask = SafeSearch(KuwoClient.SearchAsync(keyword));
        var kugouTask = SafeSearch(KugouClient.SearchAsync(keyword));
        var ykTask = SafeSearch(YinyuekuClient.SearchAsync(keyword));
        var mgTask = SafeSearch(MiguClient.SearchAsync(keyword));
        await Task.WhenAll(neTask, kuwoTask, kugouTask, ykTask, mgTask).ConfigureAwait(false);

        var list = new List<SongTrack>();
        list.AddRange(neTask.Result);
        list.AddRange(kuwoTask.Result);
        list.AddRange(kugouTask.Result);
        list.AddRange(ykTask.Result);
        list.AddRange(mgTask.Result);

        // 按当前播放音质选择每首歌显示的格式/大小（无分档元数据的音乐库等音源保持搜索占位/空值）
        string playQuality = AudioQuality.Normalize(SettingsStore.Load().播放音质);
        foreach (var t in list) t.ApplyDisplayQuality(playQuality);

        return list;
    }

    /// <summary>单个音源搜索容错：任何异常都降级为空列表并记日志，避免一个源失败拖垮整个聚合结果。</summary>
    private static async Task<List<SongTrack>> SafeSearch(Task<List<SongTrack>> task)
    {
        try
        {
            return await task.ConfigureAwait(false) ?? new List<SongTrack>();
        }
        catch (Exception ex)
        {
            AppLog.Warn("音源搜索失败，已跳过该音源", ex);
            return new List<SongTrack>();
        }
    }

    /// <summary>
    /// 歌词反查：对前若干首网易云候选拉取歌词，短语命中某行则把该行写入 LyricSnippet；
    /// 未命中保持空（列表不显示上下文）。酷我曲目暂无公开歌词接口，跳过。
    /// </summary>
    public static async Task AttachLyricSnippetsAsync(string phrase, List<SongTrack> tracks)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return;
        string normPhrase = Normalize(phrase);
        if (normPhrase.Length < 2) return;

        var candidates = tracks.Where(t => !string.IsNullOrEmpty(t.NetEaseId)).Take(LyricCheckLimit).ToList();
        foreach (var track in candidates)
        {
            var lyrics = await NetEaseClient.GetLyricAsync(track.NetEaseId!).ConfigureAwait(false);
            foreach (var line in lyrics)
            {
                if (Normalize(line.Text).Contains(normPhrase))
                {
                    track.LyricSnippet = line.Text.Trim();
                    break;
                }
            }
        }
    }

    /// <summary>归一化：仅保留字母/数字/汉字并转小写，用于歌词短语包含匹配。</summary>
    private static string Normalize(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
