using System.Text.Json;
using System.Text.RegularExpressions;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 酷我音源客户端：公开 web 搜索 + antiserver 转全曲 mp3 直链。
/// 搜索返回老接口非标准 JSON（单引号、无引号键），按正则逐条目提取字段；
/// 直链已实测返回完整 mp3（非 30 秒试听）。
/// </summary>
public static class KuwoClient
{
    private const string SourceName = "酷我";

    /// <summary>搜索歌曲（默认 20 条），返回统一歌曲模型列表；失败返回空列表。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var list = new List<SongTrack>();
        if (string.IsNullOrWhiteSpace(keyword)) return list;

        string url = "https://search.kuwo.cn/r.s?all=" + Uri.EscapeDataString(keyword)
                    + "&ft=music&itemset=web_2013&pn=0&rn=20&rformat=json&encoding=utf8";
        string body = await Http.GetStringAsync(url).ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return list;

        // 取出 abslist 数组正文，按条目切分
        var arrMatch = Regex.Match(body, @"'abslist':\[(.*)\]", RegexOptions.Singleline);
        if (!arrMatch.Success) return list;
        string arr = arrMatch.Groups[1].Value;
        string[] entries = arr.Split("},{", StringSplitOptions.RemoveEmptyEntries);

        foreach (var raw in entries)
        {
            string rid = Field(raw, "MUSICRID");
            string name = Clean(Field(raw, "NAME"));
            if (string.IsNullOrEmpty(rid) || string.IsNullOrEmpty(name)) continue;

            var track = new SongTrack
            {
                IsLocal = false,
                Source = SourceName,
                KuwoRid = rid,
                Title = name,
                Artist = Clean(Field(raw, "ARTIST")),
                Album = Clean(Field(raw, "ALBUM")),
                Format = "mp3",
            };
            if (int.TryParse(Field(raw, "DURATION"), out int sec) && sec > 0)
                track.Duration = TimeSpan.FromSeconds(sec);
            list.Add(track);
        }
        return list;
    }

    /// <summary>酷我 rid → 全曲直链；按音质档位优先尝试更高格式，被拒/未找到则回退下一候选。失败返回 null。</summary>
    public static async Task<string?> ResolvePlayUrlAsync(string kuwoRid, string? quality = null)
    {
        if (string.IsNullOrWhiteSpace(kuwoRid)) return null;
        foreach (string format in AudioQuality.KuwoFormats(quality))
        {
            string conv = await Http.GetStringAsync(
                $"https://antiserver.kuwo.cn/anti.s?type=convert_url&format={format}&rid={kuwoRid}").ConfigureAwait(false);
            conv = conv?.Trim() ?? "";
            if (conv.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return await Http.GetFinalUriAsync(conv).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>从单条文本提取单引号字段值。</summary>
    private static string Field(string entry, string key)
    {
        var m = Regex.Match(entry, $@"'{key}':'([^']*)'");
        return m.Success ? m.Groups[1].Value : "";
    }

    /// <summary>去 HTML 实体/标签与首尾空白。</summary>
    private static string Clean(string s)
        => Regex.Replace(Regex.Replace(s, "<[^>]*>", ""), "&nbsp;", " ").Trim();
}
