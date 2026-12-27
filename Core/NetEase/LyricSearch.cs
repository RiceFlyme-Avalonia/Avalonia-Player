using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 歌词搜索候选：一首可替换当前歌词的曲目，附带歌词行数 / 首句 / 专辑，供弹窗排序与展示。
/// </summary>
public sealed class LyricCandidate
{
    /// <summary>候选曲目（含 NetEaseId / 歌名 / 歌手 / 专辑）。</summary>
    public required SongTrack Track { get; init; }

    /// <summary>解析出的歌词行数（0 = 该曲无歌词）。</summary>
    public int LineCount { get; init; }

    /// <summary>歌词首句（展示辅助识别）。</summary>
    public string FirstLine { get; init; } = "";

    /// <summary>专辑名。</summary>
    public string Album { get; init; } = "";
}

/// <summary>
/// 歌词搜索：按关键词检索网易云候选，拉取各曲歌词后按与当前歌曲的匹配程度排序。
/// 匹配口径：歌名一致 &gt; 歌名包含 &gt; 歌手一致 &gt; 歌手包含；有歌词行加权。
/// </summary>
public static class LyricSearch
{
    /// <summary>单次最多拉取歌词的候选数量，避免逐首请求过多。</summary>
    private const int MaxFetch = 8;

    /// <summary>按关键词搜索候选并拉取歌词，返回按匹配度降序的列表；失败返回空列表。</summary>
    public static async Task<List<LyricCandidate>> SearchAsync(string keyword, SongTrack current)
    {
        var results = new List<LyricCandidate>();
        if (string.IsNullOrWhiteSpace(keyword)) return results;

        var songs = await NetEaseClient.SearchAsync(keyword).ConfigureAwait(false);
        int fetched = 0;
        foreach (var song in songs)
        {
            if (fetched >= MaxFetch) break;
            if (string.IsNullOrEmpty(song.NetEaseId)) continue;

            var (lines, original, _) = await NetEaseClient
                .GetLyricWithRawAsync(song.NetEaseId).ConfigureAwait(false);

            results.Add(new LyricCandidate
            {
                Track = song,
                LineCount = lines.Count,
                FirstLine = lines.Count > 0 ? lines[0].Text : "",
                Album = song.Album,
            });
            fetched++;
        }

        return results.OrderByDescending(c => Score(c, current)).ToList();
    }

    /// <summary>与当前歌曲的匹配分：分越高越可能是同一首。</summary>
    private static int Score(LyricCandidate c, SongTrack current)
    {
        string ct = Norm(current.Title), ca = Norm(current.Artist);
        string st = Norm(c.Track.Title), sa = Norm(c.Track.Artist);
        int score = 0;

        if (st == ct && ct.Length > 0) score += 100;
        else if (st.Length > 0 && (st.Contains(ct) || ct.Contains(st))) score += 50;

        if (sa == ca && ca.Length > 0) score += 30;
        else if (sa.Length > 0 && (sa.Contains(ca) || ca.Contains(sa))) score += 15;

        // 有完整歌词优先；行数差距不大时不拉开差距
        if (c.LineCount > 0) score += 10 + Math.Min(c.LineCount, 20) / 10;
        return score;
    }

    /// <summary>归一化：去空白并转小写，用于包含/相等比较。</summary>
    private static string Norm(string? s) =>
        new string((s ?? "").Where(ch => !char.IsWhiteSpace(ch)).ToArray()).ToLowerInvariant();
}
