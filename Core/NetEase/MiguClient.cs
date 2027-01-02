using System.Net.Http;
using System.Text;
using System.Text.Json;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 咪咕音乐音源客户端：免登录公开 H5 接口，搜索 / 取全曲直链 / 歌词均为 GET。
/// 搜索走 c.musicapp.migu.cn 的 search_all.do；取链走 strategy/listen-url/h5/v2.4，
/// 响应可能带 signature=1 或 AB CD 01 魔数（固定 key 的 XOR 变体），需解密后再解析。
/// 免费账号通常稳定提供 128k MP3（PQ/LQ），HQ 可能被服务端降级，SQ 无损多为 VIP；
/// 所有直链均经 <see cref="AudioSniffer"/> 内容校验，剔除试听片段、加密容器与错误页。
/// 复合 id：contentId|copyrightId|档位表(toneFlag:resourceType;…)|lyricUrl，
/// 随歌单/下载历史持久化，播放、下载、歌词都凭它回取，不依赖外部 id 体系。
/// </summary>
public static class MiguClient
{
    private const string SourceName = "咪咕";
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/148.0.0.0 Safari/537.36";

    /// <summary>取链响应加密固定密钥（来自咪咕 H5 前端，XOR 变体）。</summary>
    private const string DecryptKey = "Jk8qzuePiJ1qE3mDYhLQ3T73DtDoAhLP";

    /// <summary>完整全曲最小体积：128k 约 16KB/秒，300KB 约 18 秒，小于此视为试听片段/错误体。</summary>
    private const long MinFullBytes = 300_000;

    private static readonly HttpClient _client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        c.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Origin", "https://h5.nf.migu.cn");
        c.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://h5.nf.migu.cn/");
        // 咪咕 H5/Android 网关要求的固定标识头
        c.DefaultRequestHeaders.TryAddWithoutValidation("ua", "Android_migu");
        c.DefaultRequestHeaders.TryAddWithoutValidation("version", "6.8.8");
        c.DefaultRequestHeaders.TryAddWithoutValidation("channel", "014021I");
        c.DefaultRequestHeaders.TryAddWithoutValidation("subchannel", "014021I");
        return c;
    }

    /// <summary>搜索歌曲（默认 20 条），返回统一歌曲模型列表；任何失败返回空列表，不抛异常。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var list = new List<SongTrack>();
        if (string.IsNullOrWhiteSpace(keyword)) return list;

        try
        {
            // searchSwitch 为 JSON 字符串，需整体 URL 编码
            string searchSwitch =
                "{\"song\":1,\"album\":0,\"singer\":0,\"tagSong\":1,\"mvSong\":0,\"bestShow\":1}";
            string url = "https://c.musicapp.migu.cn/v1.0/content/search_all.do?"
                + "text=" + Uri.EscapeDataString(keyword.Trim())
                + "&pageNo=1&pageSize=20&isCopyright=1&sort=1"
                + "&searchSwitch=" + Uri.EscapeDataString(searchSwitch);

            string? text = await GetJsonTextAsync(url, listenHeaders: false).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return list;

            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("songResultData", out var srd) ||
                !srd.TryGetProperty("result", out var arr) ||
                arr.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var item in arr.EnumerateArray())
            {
                string cid = GetString(item, "contentId");
                string cpid = GetString(item, "copyrightId");
                string name = Clean(GetString(item, "name"));
                if (string.IsNullOrEmpty(name)) name = Clean(GetString(item, "songName"));
                if (string.IsNullOrEmpty(cid) || string.IsNullOrEmpty(cpid) || string.IsNullOrEmpty(name))
                    continue;

                var artists = new List<string>();
                CollectArtists(item, "singers", artists);
                if (artists.Count == 0) CollectArtists(item, "singerList", artists);

                string album = "";
                if (item.TryGetProperty("albums", out var albums) &&
                    albums.ValueKind == JsonValueKind.Array && albums.GetArrayLength() > 0)
                {
                    album = Clean(GetString(albums[0], "name"));
                }
                if (string.IsNullOrEmpty(album)) album = Clean(GetString(item, "album"));

                string cover = PickCover(item);
                string lyricUrl = NormalizeUrl(GetString(item, "lyricUrl"), "https://d.musicapp.migu.cn");

                string formatMap = BuildFormatMap(item);
                string composite = $"{cid}|{cpid}|{formatMap}|{lyricUrl}";
                var qualityMap = ParseQualityMap(item);
                var bestRate = BestFromQualityMap(qualityMap);

                list.Add(new SongTrack
                {
                    IsLocal = false,
                    Source = SourceName,
                    MiguId = composite,
                    Title = name,
                    Artist = string.Join("/", artists),
                    Album = album,
                    CoverUrl = cover,
                    // 初始占位取最高档（SQ 为 flac）；最终显示由播放音质选择；咪咕不返回时长，取链后补
                    QualityMap = qualityMap,
                    Format = bestRate?.Format ?? "mp3",
                    SizeBytes = bestRate?.SizeBytes,
                });
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("咪咕搜索解析失败", ex);
        }
        return list;
    }

    /// <summary>把复合 id 拆为 (contentId, copyrightId, 档位表, lyricUrl)；段数不足时尾部补空串。</summary>
    public static (string ContentId, string CopyrightId, string FormatMap, string LyricUrl) ParseComposite(string? miguId)
    {
        var p = (miguId ?? "").Split('|');
        string At(int i) => i < p.Length ? p[i] : "";
        return (At(0), At(1), At(2), At(3));
    }

    /// <summary>
    /// 从 rateFormats/newRateFormats 解析三档元数据：SQ=无损（androidFileType=flac、androidSize），
    /// HQ=高品质，PQ/LQ=普通（PQ 优先于 LQ）；同档取体积最大。体积字段实测为字符串数字，ReadLong 兼容。
    /// </summary>
    private static Dictionary<string, QualityTier> ParseQualityMap(JsonElement item)
    {
        var map = new Dictionary<string, QualityTier>();

        JsonElement arr = default;
        if (item.TryGetProperty("newRateFormats", out var nf) &&
            nf.ValueKind == JsonValueKind.Array && nf.GetArrayLength() > 0)
        {
            arr = nf;
        }
        else if (item.TryGetProperty("rateFormats", out var rf) &&
                 rf.ValueKind == JsonValueKind.Array)
        {
            arr = rf;
        }
        if (arr.ValueKind != JsonValueKind.Array) return map;

        // 每档当前最优：格式 / 体积 / 普通档内优先级（PQ=2、LQ=1，其余=0）
        var best = new Dictionary<string, (string Format, long Size, int Order)>();

        foreach (var f in arr.EnumerateArray())
        {
            string type = (GetString(f, "formatType") ?? "").Trim().ToUpperInvariant();
            string tier = type switch
            {
                "SQ" => AudioQuality.Lossless,
                "HQ" => AudioQuality.High,
                "PQ" or "LQ" => AudioQuality.Standard,
                _ => "",
            };
            if (tier.Length == 0) continue;

            string? fileType = GetString(f, "androidFileType");
            if (string.IsNullOrWhiteSpace(fileType)) fileType = GetString(f, "fileType");
            string format = string.IsNullOrWhiteSpace(fileType)
                ? "mp3" : fileType.Trim().ToLowerInvariant();

            long size = ReadLong(f, "androidSize");
            if (size <= 0) size = ReadLong(f, "size");

            int order = type == "PQ" ? 2 : type == "LQ" ? 1 : 0;
            if (best.TryGetValue(tier, out var cur))
            {
                if (order < cur.Order) continue;
                if (order == cur.Order && size <= cur.Size) continue;
            }
            best[tier] = (format, size, order);
        }

        foreach (var kv in best)
        {
            map[kv.Key] = new QualityTier
            {
                Format = kv.Value.Format,
                SizeBytes = kv.Value.Size > 0 ? kv.Value.Size : null,
            };
        }
        return map;
    }

    /// <summary>从分档字典取最高可用档（无损→高品质→普通）作为搜索初始占位；无则 null。</summary>
    private static (string Format, long? SizeBytes)? BestFromQualityMap(Dictionary<string, QualityTier> map)
    {
        foreach (string key in new[] { AudioQuality.Lossless, AudioQuality.High, AudioQuality.Standard })
        {
            if (map.TryGetValue(key, out var tier) && !string.IsNullOrWhiteSpace(tier.Format))
                return (tier.Format, tier.SizeBytes);
        }
        return null;
    }

    /// <summary>读取 JSON 中的长整数字段，兼容数字与字符串数字；缺失或非法返回 0。</summary>
    private static long ReadLong(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n)) return n;
        if (v.ValueKind == JsonValueKind.String &&
            long.TryParse(v.GetString(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out long s)) return s;
        return 0;
    }

    /// <summary>取播放/下载直链并做音频内容探测；按音质档位逐级回退，失败返回 null。</summary>
    public static async Task<ResolvedSource?> ResolveAsync(string? miguId, string? quality = null)
    {
        var (cid, cpid, fmtMap, _) = ParseComposite(miguId);
        if (string.IsNullOrEmpty(cid) || string.IsNullOrEmpty(cpid)) return null;

        var q = AudioQuality.Normalize(quality);

        // (toneFlag, 缺省 resourceType)：resourceType 以搜索结果档位表为准，缺省用公开接口常见值
        var attempts = new List<(string Flag, string DefaultRt)>();
        if (q == AudioQuality.Lossless)
        {
            attempts.Add(("SQ", "E"));
            attempts.Add(("ZQ", "E"));
            attempts.Add(("HQ", "2"));
            attempts.Add(("PQ", "2"));
            attempts.Add(("LQ", "3"));
        }
        else if (q == AudioQuality.High)
        {
            attempts.Add(("HQ", "2"));
            attempts.Add(("PQ", "2"));
            attempts.Add(("LQ", "3"));
        }
        else
        {
            attempts.Add(("PQ", "2"));
            attempts.Add(("LQ", "3"));
            attempts.Add(("HQ", "2"));
        }

        var rtMap = ParseFormatMap(fmtMap);
        foreach (var (flag, defaultRt) in attempts)
        {
            string rt = rtMap.TryGetValue(flag, out var r) && !string.IsNullOrWhiteSpace(r) ? r : defaultRt;

            string? url = await TryListenUrlAsync(cid, cpid, rt, flag).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(url)) continue;

            var probe = await AudioSniffer.ProbeAsync(url).ConfigureAwait(false);
            if (!probe.IsAudio || string.IsNullOrEmpty(probe.FinalUri)) continue;
            if (probe.TotalBytes is long size && size > 0 && size < MinFullBytes) continue; // 试听片段

            string final = probe.FinalUri ?? url;
            string format = MusicResolver.NormalizeFormat(
                string.IsNullOrWhiteSpace(probe.Format) ? MusicResolver.GuessExt(final) : probe.Format);
            return new ResolvedSource(final, format, probe.TotalBytes);
        }
        return null;
    }

    /// <summary>取歌词（原文 LRC）并解析为行；失败返回空列表与空原文。优先用搜索结果自带 lyricUrl。</summary>
    public static async Task<(List<LyricLine> Lines, string Original)> GetLyricWithRawAsync(string? miguId)
    {
        var (cid, cpid, _, lyricUrl) = ParseComposite(miguId);
        if (string.IsNullOrEmpty(cid) || string.IsNullOrEmpty(cpid))
            return (new List<LyricLine>(), "");

        try
        {
            string? raw = null;

            if (!string.IsNullOrWhiteSpace(lyricUrl))
                raw = await DownloadTextAsync(lyricUrl, "https://y.migu.cn/").ConfigureAwait(false);

            // 兜底：PC listen 接口换取 lrcUrl（部分歌曲可用；失败则留空，不影响播放）
            if (string.IsNullOrWhiteSpace(raw))
            {
                string api = "https://app.c.nf.migu.cn/MIGUM3.0/strategy/pc/listen/v1.0?scene=&netType=01"
                    + $"&resourceType=2&copyrightId={Uri.EscapeDataString(cpid)}"
                    + $"&contentId={Uri.EscapeDataString(cid)}&toneFlag=PQ";
                string? text = await GetJsonTextAsync(api, listenHeaders: false).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("data", out var d) &&
                        d.ValueKind == JsonValueKind.Object &&
                        d.TryGetProperty("lrcUrl", out var lu) &&
                        lu.ValueKind == JsonValueKind.String)
                    {
                        string? lrc = lu.GetString();
                        if (!string.IsNullOrWhiteSpace(lrc))
                            raw = await DownloadTextAsync(lrc, "https://y.migu.cn/").ConfigureAwait(false);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(raw)) return (new List<LyricLine>(), "");

            raw = raw.TrimStart('\uFEFF');
            var lines = LyricParser.Parse(raw, "");
            return (lines, raw);
        }
        catch (Exception ex)
        {
            AppLog.Warn("咪咕歌词解析失败", ex);
            return (new List<LyricLine>(), "");
        }
    }

    // ---------- 内部实现 ----------

    /// <summary>调用取链接口，返回 data.url；缺失时回退经典 listenSong.do 直链（交给探测跟随重定向）。</summary>
    private static async Task<string?> TryListenUrlAsync(string cid, string cpid, string resourceType, string toneFlag)
    {
        string query = "contentId=" + Uri.EscapeDataString(cid)
            + "&copyrightId=" + Uri.EscapeDataString(cpid)
            + "&resourceType=" + Uri.EscapeDataString(resourceType)
            + "&netType=01&toneFlag=" + Uri.EscapeDataString(toneFlag)
            + "&scene=&lowerQualityContentId=" + Uri.EscapeDataString(cid);
        string api = "https://c.musicapp.migu.cn/strategy/listen-url/h5/v2.4?" + query;

        string? text = await GetJsonTextAsync(api, listenHeaders: true).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("data", out var data) &&
                    data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("url", out var u) &&
                    u.ValueKind == JsonValueKind.String)
                {
                    string? url = u.GetString();
                    if (!string.IsNullOrWhiteSpace(url) &&
                        url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        return url;
                }
            }
            catch
            {
                // 响应非预期 JSON，继续走兜底
            }
        }

        // 经典播放地址：无需签名接口，302 到 CDN 真实音频
        return "https://app.pd.nf.migu.cn/MIGUM3.0/v1.0/content/sub/listenSong.do?"
            + "channel=mx&copyrightId=" + Uri.EscapeDataString(cpid)
            + "&contentId=" + Uri.EscapeDataString(cid)
            + "&toneFlag=" + Uri.EscapeDataString(toneFlag)
            + "&resourceType=" + Uri.EscapeDataString(resourceType)
            + "&userId=15548614588710179085069&netType=00";
    }

    /// <summary>
    /// GET 并按 UTF-8 取文本；取链接口带 birth/signature 头。
    /// 响应头 signature=1 或正文以 AB CD 01 开头时，按固定 key 解密。
    /// 任何失败返回 null，不抛异常。
    /// </summary>
    private static async Task<string?> GetJsonTextAsync(string url, bool listenHeaders)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (listenHeaders)
            {
                // birth/signature 为咪咕网关自定义头；GET 无需 Content-Type（加密与否由响应头/魔数决定）
                req.Headers.TryAddWithoutValidation("birth", "h5page");
                req.Headers.TryAddWithoutValidation("signature", "1");
            }

            using var resp = await _client
                .SendAsync(req, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0) return null;

            string? sig = null;
            if (resp.Headers.TryGetValues("signature", out var sigValues))
                sig = sigValues.FirstOrDefault();

            bool encrypted = string.Equals(sig, "1", StringComparison.Ordinal)
                || (bytes.Length >= 4 && bytes[0] == 0xAB && bytes[1] == 0xCD && bytes[2] == 0x01);
            if (encrypted) return Decrypt(bytes);

            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>咪咕取链响应解密：seed=第 4 字节，明文从第 5 字节起，逐字节 (c+seed-key[i%32]) &amp; 0xFF。</summary>
    private static string Decrypt(byte[] raw)
    {
        if (raw.Length < 5) return Encoding.UTF8.GetString(raw);
        byte[] key = Encoding.ASCII.GetBytes(DecryptKey);
        byte seed = raw[3];
        var plain = new byte[raw.Length - 4];
        for (int i = 0; i < plain.Length; i++)
        {
            plain[i] = (byte)((raw[i + 4] + seed - key[i % key.Length]) & 0xFF);
        }
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>下载文本（歌词等），UTF-8 解码；失败返回 null。</summary>
    private static async Task<string?> DownloadTextAsync(string url, string referer)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Referrer = new Uri(referer);
            using var resp = await _client
                .SendAsync(req, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            return bytes is null ? null : Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>收集 singers/singerList 数组中的歌手名。</summary>
    private static void CollectArtists(JsonElement item, string prop, List<string> artists)
    {
        if (!item.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return;
        foreach (var s in arr.EnumerateArray())
        {
            string n = Clean(GetString(s, "name"));
            if (!string.IsNullOrWhiteSpace(n)) artists.Add(n);
        }
    }

    /// <summary>封面：优先 imgItems 最后一张（通常尺寸最大），兜底 img3/img2/img1。</summary>
    private static string PickCover(JsonElement item)
    {
        string cover = "";
        if (item.TryGetProperty("imgItems", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
        {
            foreach (var im in imgs.EnumerateArray())
            {
                string u = GetString(im, "img");
                if (!string.IsNullOrWhiteSpace(u)) cover = u;
            }
        }
        if (string.IsNullOrEmpty(cover))
        {
            cover = GetString(item, "img3");
            if (string.IsNullOrEmpty(cover)) cover = GetString(item, "img2");
            if (string.IsNullOrEmpty(cover)) cover = GetString(item, "img1");
        }
        return NormalizeUrl(cover, "https://d.musicapp.migu.cn");
    }

    /// <summary>把搜索结果中的多档格式整理为 toneFlag:resourceType;…（去重、排除加密 Z3D 与空值）。</summary>
    private static string BuildFormatMap(JsonElement item)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string prop in new[] { "rateFormats", "newRateFormats", "audioFormats" })
        {
            if (!item.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            foreach (var f in arr.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object) continue;
                string ft = GetString(f, "formatType");
                string rt = GetString(f, "resourceType");
                if (string.IsNullOrWhiteSpace(ft) || string.IsNullOrWhiteSpace(rt)) continue;
                if (ft.Equals("Z3D", StringComparison.OrdinalIgnoreCase)) continue; // 加密音频，无法解码
                if (!map.ContainsKey(ft)) map[ft] = rt;
            }
        }

        var order = new[] { "LQ", "PQ", "HQ", "SQ", "ZQ", "ZQ24", "ZQ32" };
        var parts = new List<string>();
        foreach (string k in order)
            if (map.TryGetValue(k, out var v)) parts.Add($"{k}:{v}");
        foreach (var kv in map)
            if (Array.IndexOf(order, kv.Key) < 0) parts.Add($"{kv.Key}:{kv.Value}");
        return string.Join(";", parts);
    }

    /// <summary>解析档位表为 toneFlag → resourceType。</summary>
    private static Dictionary<string, string> ParseFormatMap(string? map)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(map)) return d;
        foreach (string seg in map.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = seg.Split(':');
            if (kv.Length == 2 && kv[0].Trim().Length > 0 && kv[1].Trim().Length > 0)
                d[kv[0].Trim()] = kv[1].Trim();
        }
        return d;
    }

    /// <summary>补全协议相对/根相对 URL；空串原样返回。</summary>
    private static string NormalizeUrl(string? url, string host)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        url = url.Trim();
        if (url.StartsWith("//")) return "https:" + url;
        if (url.StartsWith("/")) return host + url;
        return url;
    }

    /// <summary>安全读取字段：字符串原样，数字取原始文本（避免 18 位 id 经 double 丢精度），其余为空。</summary>
    private static string GetString(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p)) return "";
        return p.ValueKind switch
        {
            JsonValueKind.String => p.GetString() ?? "",
            JsonValueKind.Number => p.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    /// <summary>去 HTML 标签/实体与首尾空白。</summary>
    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return System.Text.RegularExpressions.Regex
            .Replace(System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", ""), "&nbsp;", " ")
            .Trim();
    }
}
