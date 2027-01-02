using System.Text.Json;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 网易云音源客户端：移植自 AU3 uMedia.au3 的网易云搜索与全曲兜底逻辑。
/// 模块：① 搜索（公开 web 接口）② 全曲直链多级兜底（GDStudio/官方外链/酷我跨源/Meting）
/// ③ 歌词（标准 lrc 接口，含翻译）④ 封面与歌手图片。
/// </summary>
public static class NetEaseClient
{
    // 1MB 阈值：官方外链 VIP 歌会被截成约 480KB 的 30 秒试听，正常全曲 128k 两分钟约 1.9MB+
    private const long TrialThreshold = 1_000_000;

    /// <summary>搜索歌曲（默认 15 条），返回统一歌曲模型列表。</summary>
    public static async Task<List<SongTrack>> SearchAsync(string keyword)
    {
        var list = new List<SongTrack>();
        if (string.IsNullOrWhiteSpace(keyword)) return list;

        string url = "https://music.163.com/api/search/get/web?s="
                     + Uri.EscapeDataString(keyword) + "&type=1&limit=15&offset=0";
        string json = await Http.GetStringAsync(url, "https://music.163.com/").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return list;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result)) return list;
            if (!result.TryGetProperty("songs", out var songs)) return list;

            foreach (var s in songs.EnumerateArray())
            {
                var track = new SongTrack { IsLocal = false };
                track.NetEaseId = s.TryGetProperty("id", out var id) ? id.GetInt64().ToString() : null;
                track.Title = GetString(s, "name");
                track.Artist = ReadArtists(s, "artists");
                if (s.TryGetProperty("album", out var album))
                {
                    track.Album = GetString(album, "name");
                    track.CoverUrl = GetString(album, "picUrl");
                }
                if (s.TryGetProperty("duration", out var dur))
                    track.Duration = TimeSpan.FromMilliseconds(dur.GetInt64());
                // 格式/大小不在搜索接口硬编码：由 FillCoversAsync 读详情音质档回填，取链探测后再校正。
                if (!string.IsNullOrEmpty(track.NetEaseId) && track.Title.Length > 0)
                    list.Add(track);
            }
        }
        catch { /* 解析失败返回已收集部分 */ }

        // web 搜索接口不返回封面，批量调用一次详情接口补全封面/歌手图（按 id 配对）
        await FillCoversAsync(list).ConfigureAwait(false);
        return list;
    }

    /// <summary>批量详情接口补全封面（al.picUrl）与歌手图（ar.img1v1Url），一次请求覆盖整页结果。</summary>
    private static async Task FillCoversAsync(List<SongTrack> tracks)
    {
        var ids = tracks.Where(t => !string.IsNullOrEmpty(t.NetEaseId))
                        .Select(t => t.NetEaseId!).ToList();
        if (ids.Count == 0) return;

        string json = await Http.GetStringAsync(
            $"https://music.163.com/api/v1/song/detail?ids=[{string.Join(",", ids)}]").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("songs", out var songs)) return;

            // 建立 id -> 详情元素 映射，避免依赖返回顺序
            var map = new Dictionary<string, JsonElement>();
            foreach (var el in songs.EnumerateArray())
            {
                if (el.TryGetProperty("id", out var idp))
                    map[idp.GetInt64().ToString()] = el;
            }

            foreach (var t in tracks)
            {
                if (t.NetEaseId is null || !map.TryGetValue(t.NetEaseId, out var el)) continue;
                if (el.TryGetProperty("al", out var al))
                {
                    if (string.IsNullOrEmpty(t.CoverUrl)) t.CoverUrl = GetString(al, "picUrl");
                    if (string.IsNullOrEmpty(t.Album)) t.Album = GetString(al, "name");
                }
                if (el.TryGetProperty("ar", out var ar))
                {
                    var first = ar.EnumerateArray().FirstOrDefault();
                    if (first.ValueKind != JsonValueKind.Undefined && string.IsNullOrEmpty(t.ArtistImageUrl))
                        t.ArtistImageUrl = GetString(first, "img1v1Url");
                }
                // 搜索接口缺 duration 时，用详情 dt（毫秒）回填时长，避免列表时长列显示 “—”
                if (el.TryGetProperty("dt", out var dt) && t.Duration == TimeSpan.Zero)
                    t.Duration = TimeSpan.FromMilliseconds(dt.GetInt64());

                ApplyQualityMeta(t, el);
            }
        }
        catch { /* 详情补全失败不影响搜索结果 */ }
    }

    /// <summary>
    /// 从歌曲详情的音质档位填充三档元数据（供列表按播放音质切换显示）：
    /// sq/hr 为无损 flac；h 为 320k mp3（高品质）；l/m 为 128/192k mp3（普通，优先 l）。
    /// 同时在 Format 缺失时给一个最高可用占位；最终显示由 MusicSearch 按当前播放音质统一选择。
    /// </summary>
    private static void ApplyQualityMeta(SongTrack t, JsonElement el)
    {
        var map = t.QualityMap;

        // 无损：sq（标准无损）优先，hr（Hi-Res）兜底，均为 flac
        if (TryGetQuality(el, "sq", out var sq) && sq.Size > 0)
            map[AudioQuality.Lossless] = new QualityTier { Format = "flac", SizeBytes = sq.Size };
        else if (TryGetQuality(el, "hr", out var hr) && hr.Size > 0)
            map[AudioQuality.Lossless] = new QualityTier { Format = "flac", SizeBytes = hr.Size };

        // 高品质：h=320k mp3
        if (TryGetQuality(el, "h", out var h) && h.Size > 0)
            map[AudioQuality.High] = new QualityTier { Format = "mp3", SizeBytes = h.Size };

        // 普通：l=128k 优先（标准档口径），缺失时用 m=192k
        long? standardSize = null;
        if (TryGetQuality(el, "l", out var l) && l.Size > 0) standardSize = l.Size;
        else if (TryGetQuality(el, "m", out var m) && m.Size > 0) standardSize = m.Size;
        if (standardSize is long ss)
            map[AudioQuality.Standard] = new QualityTier { Format = "mp3", SizeBytes = ss };

        if (map.Count == 0) return;

        // 搜索阶段的初始占位取最高可用档（无损→高→普通），随后会被播放音质选择覆盖
        if (string.IsNullOrWhiteSpace(t.Format))
        {
            var fallback = map.TryGetValue(AudioQuality.Lossless, out var fl) ? fl
                : map.TryGetValue(AudioQuality.High, out var hi) ? hi
                : map[AudioQuality.Standard];
            t.Format = fallback.Format;
            if (t.SizeBytes is null || t.SizeBytes <= 0) t.SizeBytes = fallback.SizeBytes;
        }
    }

    /// <summary>读取详情中某音质档（h/m/l/sq/hr）的 size 与 br；对象缺失或 size 非正数返回 false。</summary>
    private static bool TryGetQuality(JsonElement el, string key, out (long Size, int Bitrate) quality)
    {
        quality = default;
        if (!el.TryGetProperty(key, out var o) || o.ValueKind != JsonValueKind.Object) return false;

        long size = o.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number
            ? s.GetInt64() : 0;
        int bitrate = o.TryGetProperty("br", out var br) && br.ValueKind == JsonValueKind.Number
            ? br.GetInt32() : 0;
        quality = (size, bitrate);
        return size > 0;
    }

    /// <summary>解析可播放全曲直链（最优候选）；全部候选与内容校验细节见
    /// <see cref="ResolveCandidatesAsync"/>。失败返回 null。</summary>
    public static async Task<string?> ResolvePlayUrlAsync(SongTrack track, string? quality = null)
        => (await ResolveCandidatesAsync(track, quality).ConfigureAwait(false)).FirstOrDefault()?.Url;

    /// <summary>
    /// 并行采集 GDStudio / 官方外链 / 酷我跨源 / Meting 多实例 / oiapi 全部候选，
    /// 每个候选做内容级探测（文件头魔数 + Content-Type + 大小），剔除 HTML/JSON 错误页、
    /// 试听片段与无法识别的非音频；按 flac &gt; aac(m4a) &gt; mp3、同格式体积大者优先排序返回。
    /// 播放时首个候选解码失败可轮换下一个，避免单一失效链接导致整曲置灰。
    /// </summary>
    public static async Task<List<ResolvedSource>> ResolveCandidatesAsync(SongTrack track, string? quality = null)
    {
        var result = new List<ResolvedSource>();
        if (string.IsNullOrEmpty(track.NetEaseId)) return result;

        string id = track.NetEaseId;
        string q = AudioQuality.Normalize(quality);
        bool wantLossless = q == AudioQuality.Lossless;

        var tasks = new List<Task<ResolvedSource?>>
        {
            ProbeJfjtAsync(id),
            ProbeGdStudioAsync(id, wantLossless),
            ProbeKuwoCrossAsync(id, quality),
            ProbeOiapiAsync(id),
        };

        // 官方外链（128k mp3）
        string outer = $"http://music.163.com/song/media/outer/url?id={id}.mp3";
        tasks.Add(ProbeCandidateAsync(outer));

        // Meting 多实例轮询
        foreach (string metingBase in MetingBases)
            tasks.Add(ProbeCandidateAsync(metingBase + id));

        var probed = await Task.WhenAll(tasks).ConfigureAwait(false);
        var all = probed.Where(c => c != null).Cast<ResolvedSource>().ToList();

        // 全部聚合源失败时，outer 也做内容探测（不再无条件跟随 302 把错误页当音频）
        if (all.Count == 0)
        {
            var outerProbe = await ProbeCandidateAsync(outer).ConfigureAwait(false);
            if (outerProbe is not null) all.Add(outerProbe);
        }

        // 无损档 flac 候选排序在前（仍保留其他格式作为解码失败时的回退，排序已保证 flac 优先）
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in all)
            if (seen.Add(c.Url)) result.Add(c);

        result.Sort((a, b) =>
        {
            int rank = MusicResolver.FormatRank(b.Format).CompareTo(MusicResolver.FormatRank(a.Format));
            if (rank != 0) return rank;
            return (b.SizeBytes ?? 0).CompareTo(a.SizeBytes ?? 0);
        });
        return result;
    }

    /// <summary>
    /// 内容级探测候选：Range 取前 4KB 魔数 + Content-Type 识别真实音频，跟随 302 取最终地址；
    /// 声明总大小且 ≤1MB 视为 30 秒试听片段丢弃；大小未知（chunked/不支持 Range）但内容确为
    /// 音频时保留，避免误杀大体积流式响应。
    /// </summary>
    private static async Task<ResolvedSource?> ProbeCandidateAsync(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        try
        {
            var p = await AudioSniffer.ProbeAsync(rawUrl).ConfigureAwait(false);
            if (!p.IsAudio || string.IsNullOrEmpty(p.FinalUri)) return null;
            if (p.TotalBytes is long size && size > 0 && size <= TrialThreshold) return null;
            string format = string.IsNullOrWhiteSpace(p.Format) ? FormatOf(p.FinalUri) : p.Format;
            return new ResolvedSource(p.FinalUri, format, p.TotalBytes);
        }
        catch { return null; }
    }

    /// <summary>GDStudio 聚合候选：无损档允许 flac，其余跳过 flac。</summary>
    private static async Task<ResolvedSource?> ProbeGdStudioAsync(string id, bool wantLossless)
    {
        string gd = await Http.GetStringAsync(
            $"https://music-api.gdstudio.xyz/api.php?types=url&source=netease&id={id}").ConfigureAwait(false);
        if (string.IsNullOrEmpty(gd)) return null;
        try
        {
            using var gdDoc = JsonDocument.Parse(gd);
            string u = GetString(gdDoc.RootElement, "url");
            bool isFlac = u.Contains(".flac", StringComparison.OrdinalIgnoreCase);
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
            if (isFlac && !wantLossless) return null;
            return await ProbeCandidateAsync(u).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>
    /// jfjt 聚合解析（2026-12 实测免登录、免密钥，返回真 FLAC/MP3 直链，响应自带歌词/封面/时长）。
    /// POST 表单 url=网易id&amp;level=jymaster&amp;type=json，必须带同源 Referer，否则 401。
    /// level=jymaster 会自动降到该曲最高可用档（常见 jyeffect 真 FLAC，部分为 exhigh MP3）。
    /// 经典版权曲（如原版周杰伦）可能返回空 url，交由酷我跨源等其他候选兜底。
    /// </summary>
    private static async Task<ResolvedSource?> ProbeJfjtAsync(string id)
    {
        string body = await Http.PostFormStringAsync(
            "https://dm.jfjt.cc/Song_V1",
            $"url={Uri.EscapeDataString(id)}&level=jymaster&type=json",
            "https://dm.jfjt.cc/").ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("status", out var st) || st.ValueKind != JsonValueKind.Number
                || st.GetInt32() != 200) return null;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;

            string u = GetString(data, "url");
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
            return await ProbeCandidateAsync(u).ConfigureAwait(false);
        }
        catch { return null; }
    }

    /// <summary>酷我跨源候选：网易云 VIP 歌 → 酷我同名全曲。</summary>
    private static async Task<ResolvedSource?> ProbeKuwoCrossAsync(string id, string? quality)
    {
        string? conv = await ResolveViaKuwoAsync(id, quality).ConfigureAwait(false);
        if (string.IsNullOrEmpty(conv)) return null;
        return await ProbeCandidateAsync(conv).ConfigureAwait(false);
    }

    /// <summary>oiapi 网易解析兜底候选：JSON 取 items[0].url。</summary>
    private static async Task<ResolvedSource?> ProbeOiapiAsync(string id)
    {
        string body = await Http.GetStringAsync(
            $"https://oiapi.net/api/Music_163?id={id}&type=json").ConfigureAwait(false);
        if (string.IsNullOrEmpty(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data)) return null;
            if (!data.TryGetProperty("items", out var items)) return null;
            foreach (var item in items.EnumerateArray())
            {
                string u = GetString(item, "url");
                if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    return await ProbeCandidateAsync(u).ConfigureAwait(false);
            }
        }
        catch { }
        return null;
    }

    /// <summary>从直链路径扩展名识别音频格式（flac / aac / mp3 / ogg）。</summary>
    private static string FormatOf(string url)
    {
        try
        {
            string path = new Uri(url).AbsolutePath;
            string ext = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            return ext switch
            {
                "flac" => "flac",
                "m4a" or "aac" or "mp4" => "aac",
                "ogg" or "oga" => "ogg",
                "mp3" => "mp3",
                _ => "mp3",
            };
        }
        catch { return "mp3"; }
    }

    /// <summary>Meting 公共聚合实例列表（server=netease&amp;type=url&amp;id=）；顺序轮询，返回首个有效直链。</summary>
    private static readonly string[] MetingBases =
    {
        "https://api.injahow.cn/meting/?server=netease&type=url&id=",
        "https://meting.api.418121.xyz/api?server=netease&type=url&id=",
        "https://metingapi.long0617.cn/api?server=netease&type=url&id=",
        "https://meting.noome.cn/api?server=netease&type=url&id=",
    };

    /// <summary>
    /// 下载在线歌曲到本地：文件名统一为「歌曲名-歌手.格式」，保存到系统下载目录。
    /// 成功返回完整路径；失败返回 null；feedback 用于回传进度文本。
    /// </summary>
    public static async Task<string?> DownloadAsync(SongTrack track, Action<string>? feedback = null)
    {
        if (string.IsNullOrEmpty(track.NetEaseId)) return null;

        // 1. 解析直链（已解析则复用）
        string? url = track.PlayUrl;
        if (string.IsNullOrEmpty(url))
        {
            feedback?.Invoke("正在解析下载地址…");
            url = await ResolvePlayUrlAsync(track).ConfigureAwait(false);
        }
        if (string.IsNullOrEmpty(url)) return null;

        // 2. 推断格式（取 URL 路径扩展名，忽略查询串）
        string ext = "mp3";
        try
        {
            string pathPart = new Uri(url).AbsolutePath;
            string got = System.IO.Path.GetExtension(pathPart).TrimStart('.').ToLowerInvariant();
            if (!string.IsNullOrEmpty(got) && got.Length <= 5) ext = got;
        }
        catch { }

        // 3. 文件名：歌曲名-歌手，清洗非法字符
        string baseName = SanitizeFileName($"{track.Title}-{track.Artist}");
        if (string.IsNullOrEmpty(baseName)) baseName = track.NetEaseId;
        string dir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(dir);

        // 重名追加序号
        string file = System.IO.Path.Combine(dir, baseName + "." + ext);
        int n = 1;
        while (File.Exists(file))
        {
            file = System.IO.Path.Combine(dir, baseName + " (" + n + ")." + ext);
            n++;
        }

        // 4. 独立长超时 HttpClient 流式下载（自动跟随重定向），避免 12 秒短超时
        feedback?.Invoke("正在下载…");
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 8 };
        using var dl = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        dl.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/120.0 Safari/537.36");
        using var src = await dl.GetStreamAsync(url).ConfigureAwait(false);
        await using var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        await src.CopyToAsync(fs).ConfigureAwait(false);

        return file;
    }

    /// <summary>清洗文件名非法字符为下划线，并去除首尾空白与结尾点。</summary>
    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        foreach (char c in System.IO.Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    /// <summary>获取歌词（含翻译），返回按时间排序的行；无歌词返回空列表。</summary>
    public static async Task<List<LyricLine>> GetLyricAsync(string netEaseId)
    {
        var (lines, _, _) = await GetLyricWithRawAsync(netEaseId).ConfigureAwait(false);
        return lines;
    }

    /// <summary>获取歌词并保留原始 lrc 文本（供本地落盘）。返回：解析行 / 原文 lrc / 译文 lrc。</summary>
    public static async Task<(List<LyricLine> Lines, string? Original, string? Translation)> GetLyricWithRawAsync(string netEaseId)
    {
        string json = await Http.GetStringAsync(
            $"https://music.163.com/api/song/lyric?id={netEaseId}&lv=1&kv=1&tv=-1").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return (new List<LyricLine>(), null, null);

        string? original = null, translation = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("lrc", out var lrc))
                original = GetString(lrc, "lyric");
            if (doc.RootElement.TryGetProperty("tlyric", out var tlyric))
                translation = GetString(tlyric, "lyric");
        }
        catch { }
        return (LyricParser.Parse(original, translation), original, translation);
    }

    /// <summary>
    /// 补充歌曲详情：歌手图片（ar.img1v1Url）与封面（al.picUrl），并在缺失时回填歌名/歌手。
    /// 用于播放页展示歌手写真。
    /// </summary>
    public static async Task FillDetailAsync(SongTrack track)
    {
        if (string.IsNullOrEmpty(track.NetEaseId)) return;
        string json = await Http.GetStringAsync(
            $"https://music.163.com/api/v1/song/detail?ids=[{track.NetEaseId}]").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("songs", out var songs)) return;
            var s = songs.EnumerateArray().FirstOrDefault();
            if (s.ValueKind == JsonValueKind.Undefined) return;

            if (s.TryGetProperty("ar", out var ar))
            {
                var first = ar.EnumerateArray().FirstOrDefault();
                if (first.ValueKind != JsonValueKind.Undefined)
                    track.ArtistImageUrl = GetString(first, "img1v1Url");
            }
            if (s.TryGetProperty("al", out var al))
            {
                track.CoverUrl ??= GetString(al, "picUrl");
                if (string.IsNullOrEmpty(track.Album)) track.Album = GetString(al, "name");
            }
            if (s.TryGetProperty("dt", out var dt) && track.Duration == TimeSpan.Zero)
                track.Duration = TimeSpan.FromMilliseconds(dt.GetInt64());
        }
        catch { }
    }

    /// <summary>
    /// 本地歌曲在线匹配：按「歌名 歌手」搜索网易云，命中最接近的一首后回填
    /// NetEaseId / 歌手写真；封面仅在本地无内嵌封面时回填。匹配失败不改动原曲。
    /// </summary>
    public static async Task MatchLocalAsync(SongTrack local)
    {
        if (local is null || !string.IsNullOrEmpty(local.NetEaseId)) return;
        if (string.IsNullOrWhiteSpace(local.Title)) return;

        string keyword = string.IsNullOrWhiteSpace(local.Artist)
            ? local.Title : $"{local.Title} {local.Artist}";
        var candidates = await SearchAsync(keyword).ConfigureAwait(false);
        if (candidates.Count == 0) return;

        SongTrack? best = null;
        int bestScore = 0;
        foreach (var cand in candidates)
        {
            int score = MatchScore(local, cand);
            if (score > bestScore) { bestScore = score; best = cand; }
        }

        if (best is not null && bestScore >= 50) // 标题都不沾边则不回填曲目信息
        {
            local.NetEaseId = best.NetEaseId;
            if (string.IsNullOrEmpty(local.ArtistImageUrl)) local.ArtistImageUrl = best.ArtistImageUrl;
            if (string.IsNullOrEmpty(local.CoverUrl)) local.CoverUrl = best.CoverUrl;
            if (string.IsNullOrEmpty(local.Album)) local.Album = best.Album;
        }

        // 写真兜底：歌曲匹配仍缺歌手写真时，按歌手名单独检索网易云歌手头像
        if (string.IsNullOrEmpty(local.ArtistImageUrl) && !string.IsNullOrWhiteSpace(local.Artist))
        {
            var photo = await SearchArtistPhotoAsync(local.Artist).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(photo)) local.ArtistImageUrl = photo;
        }
    }

    /// <summary>
    /// 按歌手名检索网易云歌手，返回首位匹配的写真地址（img1v1Url 优先，picUrl 兜底）；
    /// 无结果返回 null。用于本地曲歌曲匹配失败/缺写真时的跨源兜底。
    /// </summary>
    public static async Task<string?> SearchArtistPhotoAsync(string artistName)
    {
        if (string.IsNullOrWhiteSpace(artistName)) return null;
        string json = await Http.GetStringAsync(
            "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(artistName)
            + "&type=100&limit=3", "https://music.163.com/").ConfigureAwait(false);
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var result)) return null;
            if (!result.TryGetProperty("artists", out var artists)) return null;
            var first = artists.EnumerateArray().FirstOrDefault();
            if (first.ValueKind == JsonValueKind.Undefined) return null;
            return GetString(first, "img1v1Url") is { Length: > 0 } a ? a : GetString(first, "picUrl");
        }
        catch { return null; }
    }

    /// <summary>本地曲与候选曲的匹配打分：标题一致/包含 + 歌手包含。</summary>
    private static int MatchScore(SongTrack local, SongTrack cand)
    {
        int score = 0;
        if (string.Equals(local.Title, cand.Title, StringComparison.OrdinalIgnoreCase)) score += 100;
        else if (cand.Title.Contains(local.Title, StringComparison.OrdinalIgnoreCase) ||
                 local.Title.Contains(cand.Title, StringComparison.OrdinalIgnoreCase)) score += 50;

        if (!string.IsNullOrWhiteSpace(local.Artist) && !string.IsNullOrWhiteSpace(cand.Artist))
        {
            if (cand.Artist.Contains(local.Artist, StringComparison.OrdinalIgnoreCase) ||
                local.Artist.Contains(cand.Artist, StringComparison.OrdinalIgnoreCase)) score += 30;
        }
        return score;
    }

    // ---------- 酷我跨源（兜底③） ----------

    /// <summary>网易云 id → 酷我同名全曲直链；按所选音质档位尝试对应格式，失败返回 null。</summary>
    private static async Task<string?> ResolveViaKuwoAsync(string netEaseId, string? quality = null)
    {
        // 先取网易云歌名+歌手
        string detail = await Http.GetStringAsync(
            $"https://music.163.com/api/v1/song/detail?ids=[{netEaseId}]").ConfigureAwait(false);
        string? songName = null, songArtist = null;
        if (!string.IsNullOrEmpty(detail))
        {
            try
            {
                using var d = JsonDocument.Parse(detail);
                var s = d.RootElement.GetProperty("songs").EnumerateArray().FirstOrDefault();
                if (s.ValueKind != JsonValueKind.Undefined)
                {
                    songName = GetString(s, "name");
                    songArtist = ReadArtists(s, "ar");
                }
            }
            catch { }
        }
        if (string.IsNullOrEmpty(songName)) return null;

        // 酷我搜索同名
        string kuwoSearch = "https://search.kuwo.cn/r.s?all=" + Uri.EscapeDataString(songName)
                            + "&ft=music&itemset=web_2013&pn=0&rn=20&rformat=json&encoding=utf8";
        string ks = await Http.GetStringAsync(kuwoSearch).ConfigureAwait(false);
        if (string.IsNullOrEmpty(ks)) return null;

        // 老接口为非标准 JSON（单引号、无引号键），用正则提取三个数组后按索引配对
        var artists = RegexValues(ks, "'ARTIST':'([^']*)'");
        var rids = RegexValues(ks, "'MUSICRID':'([^']*)'");
        var names = RegexValues(ks, "'SONGNAME':'([^']*)'");
        int count = Math.Min(rids.Count, Math.Min(artists.Count, names.Count));

        for (int i = 0; i < count; i++)
        {
            string rid = rids[i];
            if (CleanText(names[i]) != songName) continue;
            string a2 = CleanText(artists[i]);
            bool artistOk = string.IsNullOrEmpty(songArtist)
                            || a2.Contains(songArtist, StringComparison.OrdinalIgnoreCase)
                            || songArtist.Contains(a2, StringComparison.OrdinalIgnoreCase);
            if (!artistOk) continue;

            // 酷我转直链：统一走 KuwoClient（convert_url_with_sign 多通道 + 内容校验；
            // 旧 antiserver 对 VIP 曲只回 6 秒试听提示音），内部已按音质档位与 source 轮换。
            string? conv = await KuwoClient.ResolvePlayUrlAsync(rid, quality).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(conv)) return conv;
        }
        return null;
    }

    // ---------- JSON / 文本辅助 ----------

    /// <summary>安全读取字符串属性；缺失返回空串。</summary>
    private static string GetString(JsonElement el, string name)
        => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    /// <summary>读取歌手数组并以 / 连接（兼容 web 接口 artists 与 v1 接口 ar）。</summary>
    private static string ReadArtists(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return "";
        var names = new List<string>();
        foreach (var a in arr.EnumerateArray())
        {
            string n = GetString(a, "name");
            if (n.Length > 0) names.Add(n);
        }
        return string.Join("/", names);
    }

    /// <summary>正则提取全部匹配的第一个捕获组。</summary>
    private static List<string> RegexValues(string input, string pattern)
    {
        var result = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(input, pattern))
            result.Add(m.Groups[1].Value);
        return result;
    }

    /// <summary>清理酷我文本：去 HTML 标签/实体与首尾空白。</summary>
    private static string CleanText(string s)
        => System.Text.RegularExpressions.Regex.Replace(s, "<[^>]*>", "").Replace("&nbsp;", " ").Trim();
}
