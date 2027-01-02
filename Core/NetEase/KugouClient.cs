using System.Net.Http.Headers;
using System.Text.Json;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 酷狗音源客户端：公开 web 搜索 + 移动端 getSongInfo 转全曲 mp3 直链。
/// 搜索走 songsearch.kugou.com 公开端点；直链走 m.kugou.com 移动端免登接口（已实测返回完整 mp3，非 30 秒试听）。
/// 免登渠道仅稳定提供默认 128k MP3；高品质 / 无损受版权与 VIP 限制，不做额外分流。
/// </summary>
public static class KugouClient
{
    private const string SourceName = "酷狗";

    /// <summary>移动端 UA（直链接口要求移动端身份）。</summary>
    private static readonly HttpClient _mobile = CreateMobileClient();

    private static HttpClient CreateMobileClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (iPhone; CPU iPhone OS 13_2_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/13.0.3 Mobile/15E148 Safari/604.1");
        client.DefaultRequestHeaders.Referrer = new Uri("http://m.kugou.com");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    /// <summary>搜索歌曲（默认 20 条），返回统一歌曲模型列表；失败返回空列表。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var list = new List<SongTrack>();
        if (string.IsNullOrWhiteSpace(keyword)) return list;

        string url = "https://songsearch.kugou.com/song_search_v2?keyword=" + Uri.EscapeDataString(keyword)
                    + "&page=1&pagesize=20&privilege_filter=0";
        string json = await Http.GetStringAsync(url, "https://www.kugou.com/").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return list;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return list;
            if (!data.TryGetProperty("lists", out var lists)) return list;

            foreach (var s in lists.EnumerateArray())
            {
                string hash = GetString(s, "FileHash");
                string name = Clean(GetString(s, "SongName"));
                if (string.IsNullOrEmpty(hash) || hash == new string('0', 32) || string.IsNullOrEmpty(name)) continue;

                string kgFormat = string.IsNullOrEmpty(GetString(s, "ExtName"))
                    ? "mp3" : GetString(s, "ExtName").ToLowerInvariant();
                long? kgSize = null;
                if (s.TryGetProperty("FileSize", out var size) && size.ValueKind == JsonValueKind.Number)
                    kgSize = size.GetInt64();

                var track = new SongTrack
                {
                    IsLocal = false,
                    Source = SourceName,
                    KugouHash = hash,
                    Title = name,
                    Artist = Clean(GetString(s, "SingerName")),
                    Album = Clean(GetString(s, "AlbumName")),
                    Format = kgFormat,
                    SizeBytes = kgSize,
                };
                // 酷狗免登通道仅稳定提供 128k mp3：只填普通档，选高/无损时由显示与取链降级落到该 mp3
                track.QualityMap[AudioQuality.Standard] = new QualityTier
                {
                    Format = kgFormat,
                    SizeBytes = kgSize,
                };
                if (s.TryGetProperty("Duration", out var dur) && dur.ValueKind == JsonValueKind.Number)
                    track.Duration = TimeSpan.FromSeconds(dur.GetInt32());
                string image = GetString(s, "Image");
                if (!string.IsNullOrEmpty(image))
                    track.CoverUrl = image.Replace("{size}", "240", StringComparison.OrdinalIgnoreCase);
                list.Add(track);
            }
        }
        catch { /* 解析失败返回已收集部分 */ }
        return list;
    }

    /// <summary>酷狗 hash → 全曲直链；失败返回 null。</summary>
    public static async Task<string?> ResolvePlayUrlAsync(string kugouHash)
    {
        if (string.IsNullOrWhiteSpace(kugouHash)) return null;

        string url = $"http://m.kugou.com/app/i/getSongInfo.php?cmd=playInfo&hash={Uri.EscapeDataString(kugouHash)}";
        string json;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp = await _mobile.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch { return null; }
        if (string.IsNullOrEmpty(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            int errcode = root.TryGetProperty("errcode", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
            string playUrl = GetString(root, "url").Replace("\\/", "/");
            if (errcode != 0 || string.IsNullOrEmpty(playUrl)) return null;
            if (!playUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
            string final = await Http.GetFinalUriAsync(playUrl).ConfigureAwait(false);
            // 内容级校验：错误页/非音频直链不放行
            var probe = await AudioSniffer.ProbeAsync(final).ConfigureAwait(false);
            return probe.IsAudio ? (probe.FinalUri ?? final) : null;
        }
        catch { return null; }
    }

    /// <summary>安全读取字符串属性；缺失返回空串。</summary>
    private static string GetString(JsonElement el, string name)
        => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    /// <summary>去 HTML 实体/标签与首尾空白。</summary>
    private static string Clean(string s)
        => System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", ""), "&nbsp;", " ").Trim();
}
