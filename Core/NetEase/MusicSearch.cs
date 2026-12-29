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

    /// <summary>聚合搜索：网易云 + 酷我 + 酷狗 + 音乐库并行，返回带音源标识的统一列表（音乐库为聚合源，排在最后）。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var neTask = NetEaseClient.SearchAsync(keyword);
        var kuwoTask = KuwoClient.SearchAsync(keyword);
        var kugouTask = KugouClient.SearchAsync(keyword);
        var ykTask = YinyuekuClient.SearchAsync(keyword);
        await Task.WhenAll(neTask, kuwoTask, kugouTask, ykTask).ConfigureAwait(false);

        var list = new List<SongTrack>();
        list.AddRange(neTask.Result);
        list.AddRange(kuwoTask.Result);
        list.AddRange(kugouTask.Result);
        list.AddRange(ykTask.Result);
        return list;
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
