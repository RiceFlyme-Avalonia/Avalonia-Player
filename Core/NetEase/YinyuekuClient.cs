using System.Net.Http;
using System.Text.Json;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 音乐库（yinyueku.cn）聚合音源：免登录公开接口，搜索/取链/歌词/封面均为 POST 表单。
/// 其上游多为网易云，也可能聚合 QQ/酷狗等（由返回的 source 字段决定），因此用复合 id 携带
/// source#id#sign#lyricId#picId，播放/下载/歌词/封面都凭该复合 id 回取，不依赖外部 id 体系。
/// 注意：站点仅支持 http（https 无法连通）；取链地址带时效签名，必须播放/下载时现取，不能缓存直链。
/// 接口本身不返回时长/体积/格式，列表阶段这些列留空，取链后由音频探测补真实格式与大小。
/// </summary>
public static class YinyuekuClient
{
    private const string BaseUrl = "http://yinyueku.cn/api.php";
    private const string SourceName = "音乐库";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

    private static readonly HttpClient _client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
    }

    /// <summary>搜索歌曲（默认 20 条），返回统一歌曲模型；任何失败返回空列表，不抛异常。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var list = new List<SongTrack>();
        if (string.IsNullOrWhiteSpace(keyword)) return list;

        string body = "types=search&count=20&pages=1&name=" + Uri.EscapeDataString(keyword.Trim());
        string json = await PostAsync(body).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return list;

        try
        {
            using var doc = JsonDocument.Parse(json);
            // 顶层就是裸数组（不是 {data:[...]} 壳）
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string id = GetRawId(item, "id");
                string name = Clean(GetString(item, "name"));
                string source = GetString(item, "source");
                string sign = GetString(item, "sign");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name) ||
                    string.IsNullOrEmpty(source) || string.IsNullOrEmpty(sign))
                    continue;

                string lyricId = GetRawId(item, "lyric_id");
                if (string.IsNullOrEmpty(lyricId)) lyricId = id;
                string picId = GetString(item, "pic_id");

                // 歌手为数组，按项目口径用 “/” 连接
                var artists = new List<string>();
                if (item.TryGetProperty("artist", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in arr.EnumerateArray())
                    {
                        string one = a.ValueKind == JsonValueKind.String
                            ? a.GetString() ?? ""
                            : GetString(a, "name");
                        one = Clean(one);
                        if (!string.IsNullOrWhiteSpace(one)) artists.Add(one);
                    }
                }
                if (artists.Count == 0)
                {
                    string ar = Clean(GetString(item, "artist"));
                    if (!string.IsNullOrWhiteSpace(ar)) artists.Add(ar);
                }

                // 复合 id：source#id#sign#lyricId[#picId]；各段均不含 “#”，picId 为空时保持 4 段
                string composite = string.IsNullOrEmpty(picId)
                    ? $"{source}#{id}#{sign}#{lyricId}"
                    : $"{source}#{id}#{sign}#{lyricId}#{picId}";

                list.Add(new SongTrack
                {
                    IsLocal = false,
                    Source = SourceName,
                    YinyuekuId = composite,
                    Title = name,
                    Artist = string.Join("/", artists),
                    Album = Clean(GetString(item, "album")),
                    // 该接口不返回格式/体积，留空由列表显示“—”；取链经 AudioSniffer 探测后回填真实值
                    Format = "",
                });
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("音乐库搜索解析失败", ex);
        }
        return list;
    }

    /// <summary>把复合 id 拆为 (source, id, sign, lyricId, picId)；段数不足时尾部补空串。</summary>
    public static (string Source, string Id, string Sign, string LyricId, string PicId) ParseComposite(string? composite)
    {
        var p = (composite ?? "").Split('#');
        string At(int i) => i < p.Length ? p[i] : "";
        return (At(0), At(1), At(2), At(3), At(4));
    }

    /// <summary>取播放/下载直链并做音频内容探测（剔除网页错误体）；失败返回 null。</summary>
    public static async Task<ResolvedSource?> ResolveAsync(string composite)
    {
        var (source, id, sign, _, _) = ParseComposite(composite);
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(sign)) return null;

        string body = $"types=url&id={Uri.EscapeDataString(id)}"
                    + $"&source={Uri.EscapeDataString(source)}&sign={Uri.EscapeDataString(sign)}";
        string json = await PostAsync(body).ConfigureAwait(false);
        string? url = ExtractUrl(json);
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return null;

        var probe = await AudioSniffer.ProbeAsync(url).ConfigureAwait(false);
        if (!probe.IsAudio) return null;

        string final = probe.FinalUri ?? url;
        string format = MusicResolver.NormalizeFormat(
            string.IsNullOrWhiteSpace(probe.Format) ? MusicResolver.GuessExt(final) : probe.Format);
        return new ResolvedSource(final, format, probe.TotalBytes);
    }

    /// <summary>取歌词（原文 + 译文）并解析为行；失败返回空列表与空原文。</summary>
    public static async Task<(List<LyricLine> Lines, string Original)> GetLyricWithRawAsync(string composite)
    {
        var (source, id, sign, lyricId, _) = ParseComposite(composite);
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(sign))
            return (new List<LyricLine>(), "");

        // 接口口径：id=lyric_id（缺失回退歌曲 id），song=歌曲 id
        string lyricQueryId = string.IsNullOrEmpty(lyricId) ? id : lyricId;
        string body = $"types=lyric&id={Uri.EscapeDataString(lyricQueryId)}"
                    + $"&source={Uri.EscapeDataString(source)}&song={Uri.EscapeDataString(id)}"
                    + $"&sign={Uri.EscapeDataString(sign)}";
        string json = await PostAsync(body).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return (new List<LyricLine>(), "");

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string lyric = GetString(root, "lyric");
            string tlyric = GetString(root, "tlyric");
            if (string.IsNullOrWhiteSpace(lyric)) return (new List<LyricLine>(), "");

            var lines = LyricParser.Parse(lyric, tlyric);
            return (lines, lyric);
        }
        catch (Exception ex)
        {
            AppLog.Warn("音乐库歌词解析失败", ex);
            return (new List<LyricLine>(), "");
        }
    }

    /// <summary>按复合 id 内 pic_id 取封面高清 URL（统一重写为 500x500）；失败返回 null。</summary>
    public static async Task<string?> GetCoverUrlAsync(string composite)
    {
        var (source, id, sign, _, picId) = ParseComposite(composite);
        if (string.IsNullOrEmpty(picId) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(sign))
            return null;

        string body = $"types=pic&id={Uri.EscapeDataString(picId)}"
                    + $"&source={Uri.EscapeDataString(source)}&song={Uri.EscapeDataString(id)}"
                    + $"&sign={Uri.EscapeDataString(sign)}";
        string json = await PostAsync(body).ConfigureAwait(false);
        string? url = ExtractUrl(json);
        if (string.IsNullOrEmpty(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return null;

        // 站点默认给 300x300；去掉原 query 后统一拼 500x500（网易 CDN 支持该参数）
        int q = url.IndexOf('?');
        if (q >= 0) url = url[..q];
        return url + "?param=500y500";
    }

    /// <summary>播放页按需回填封面：仅音乐库曲目且尚无封面时请求，避免搜索列表逐首请求被限流。</summary>
    public static async Task EnsureCoverAsync(SongTrack track)
    {
        if (track is null || track.Source != SourceName) return;
        if (!string.IsNullOrWhiteSpace(track.CoverUrl)) return;
        if (string.IsNullOrWhiteSpace(track.YinyuekuId)) return;
        try
        {
            string? url = await GetCoverUrlAsync(track.YinyuekuId).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(url)) track.CoverUrl = url;
        }
        catch
        {
            // 封面失败不影响播放与歌词
        }
    }

    /// <summary>
    /// 为无网易 id 的曲目（酷我/酷狗等）按“歌名+歌手”在音乐库做严格匹配并取歌词。
    /// 标题归一化后须完全一致或相互包含，且歌手相互包含，避免翻唱/错版本错词；无匹配返回空。
    /// </summary>
    public static async Task<(List<LyricLine> Lines, string Original)> SearchBestLyricAsync(string title, string artist)
    {
        if (string.IsNullOrWhiteSpace(title)) return (new List<LyricLine>(), "");

        string keyword = string.IsNullOrWhiteSpace(artist) ? title : $"{title} {artist}";
        var candidates = await SearchAsync(keyword).ConfigureAwait(false);
        if (candidates.Count == 0) return (new List<LyricLine>(), "");

        string nt = NormalizeTitle(title);
        string na = NormalizeTitle(artist);

        SongTrack? best = null;
        int bestScore = int.MinValue;
        foreach (var c in candidates)
        {
            string ct = NormalizeTitle(c.Title);
            if (ct.Length == 0) continue;

            bool titleExact = ct == nt;
            bool titleContains = ct.Contains(nt, StringComparison.Ordinal)
                              || nt.Contains(ct, StringComparison.Ordinal);
            if (!titleExact && !titleContains) continue;

            // 歌手校验：任一方包含另一方即可（兼容 “周杰伦/费玉清” 与 “周杰伦”）
            if (!string.IsNullOrWhiteSpace(na))
            {
                string ca = NormalizeTitle(c.Artist);
                bool artistOk = ca.Length > 0 &&
                    (ca.Contains(na, StringComparison.Ordinal) || na.Contains(ca, StringComparison.Ordinal));
                if (!artistOk) continue;
            }

            int score = (titleExact ? 100 : 60) + (string.IsNullOrWhiteSpace(na) ? 0 : 20);
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }

        if (best is null || string.IsNullOrEmpty(best.YinyuekuId))
            return (new List<LyricLine>(), "");
        return await GetLyricWithRawAsync(best.YinyuekuId).ConfigureAwait(false);
    }

    // ---------- 辅助 ----------

    private static async Task<string> PostAsync(string formBody)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl);
            req.Headers.UserAgent.ParseAdd(UserAgent);
            req.Content = new StringContent(
                formBody, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
            using var resp = await _client.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn("音乐库请求失败", ex);
            return "";
        }
    }

    /// <summary>解析 {url:"..."} 或裸链接 / JSON 字符串；失败返回 null。</summary>
    private static string? ExtractUrl(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        string text = json.Trim();
        if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return text;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
                return doc.RootElement.GetString();
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            return GetString(doc.RootElement, "url");
        }
        catch
        {
            return null;
        }
    }

    private static string GetString(JsonElement el, string name)
        => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? "" : "";

    /// <summary>数字或字符串类型的 id 都按原始文本读取（避免大整数精度丢失）。</summary>
    private static string GetRawId(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p)) return "";
        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString() ?? "",
            JsonValueKind.Number => p.GetRawText(),
            _ => "",
        };
    }

    private static string Clean(string? s)
        => string.IsNullOrWhiteSpace(s) ? ""
            : System.Text.RegularExpressions.Regex
                .Replace(s, "<[^>]*>", "").Replace("&nbsp;", " ").Trim();

    /// <summary>标题/歌手归一化：仅保留字母数字汉字并转小写，用于严格匹配。</summary>
    private static string NormalizeTitle(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
}
