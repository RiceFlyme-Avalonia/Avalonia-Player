using System.Text.Json;
using System.Text.RegularExpressions;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 酷我音源客户端：公开 web 搜索 + 多通道取全曲直链。
/// 搜索走 search.kuwo.cn 老接口（非标准 JSON，按正则逐条目提取字段）。
/// 取链优先 nmobi.kuwo.cn 的 convert_url_with_sign 签名接口：2026-12 起旧 antiserver
/// 对 VIP/付费曲只回约 6 秒的通用试听提示音（固定字节 252992/208879、bitrate=1），
/// 签名接口配合多条 client source 通道可拿到整首（flac/320k mp3）；旧 antiserver 保留作
/// 免费老歌兜底。所有直链均经 <see cref="AudioSniffer"/> 内容校验，剔除试听片段、
/// 加密容器（mflac/mgg 等无法解码的块）与 HTML/JSON 错误页。
/// </summary>
public static class KuwoClient
{
    private const string SourceName = "酷我";

    /// <summary>试听/提示音体积阈值：正常全曲 128k 两分钟约 1.9MB 以上；小于 1MB 视为片段。</summary>
    private const long TrialThreshold = 1_000_000;

    /// <summary>酷我已知的固定提示音文件大小（不同 VIP 歌拿到的 6 秒提示音字节完全相同）。</summary>
    private static readonly long[] KnownTrialSizes = { 252992, 208879 };

    /// <summary>
    /// convert_url_with_sign 的 client source 通道（按实测成功率排序）。
    /// 前几条对部分 VIP 曲仍回 6 秒试听，tianbao 通道可给整首；逐条轮换并做内容校验。
    /// </summary>
    private static readonly string[] SignedSources =
    {
        "kwplayerhd_ar_4.3.0.8_tianbao_T1A_qirui.apk",
        "kwplayercar_ar_6.0.0.9_B_jiakong_vh.apk",
        "kwplayercar_ar_6.0.1.0_apk_keluze.apk",
        "kwplayer_ar_4.4.2.7_B_nuoweida_vh.apk",
    };

    /// <summary>仅这些明文容器可直接落盘播放；mflac/mgg 等为加密块，播放器解不开，直接跳过。</summary>
    private static readonly HashSet<string> PlayableFormats =
        new(StringComparer.OrdinalIgnoreCase) { "mp3", "flac", "m4a", "ogg", "wav", "ape" };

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

    /// <summary>
    /// 酷我 rid → 全曲直链：先按音质档位走签名接口（每档轮换 4 条 source），
    /// 再用旧 antiserver 接口兜底；每个候选都做内容校验。失败返回 null。
    /// </summary>
    public static async Task<string?> ResolvePlayUrlAsync(string kuwoRid, string? quality = null)
    {
        if (string.IsNullOrWhiteSpace(kuwoRid)) return null;

        string numRid = NormalizeRid(kuwoRid);
        string q = AudioQuality.Normalize(quality);

        // 签名接口 br 档位：无损先试 2000kflac，再逐级回落 320/128k mp3
        string[] brs = q switch
        {
            AudioQuality.Lossless => new[] { "2000kflac", "320kmp3", "128kmp3" },
            AudioQuality.High => new[] { "320kmp3", "128kmp3" },
            _ => new[] { "128kmp3", "320kmp3" },
        };

        foreach (string br in brs)
        {
            bool wantFlac = br.Contains("flac", StringComparison.OrdinalIgnoreCase);
            foreach (string source in SignedSources)
            {
                string? url = await TrySignedAsync(numRid, br, source, wantFlac).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(url)) return url;
            }
        }

        // 旧 antiserver 接口兜底（部分免费老歌仍可用；VIP 试听由内容校验剔除）。
        // 老接口 rid 历史上同时接受 MUSIC_ 前缀与纯数字，两种形态都试一次。
        foreach (string format in AudioQuality.KuwoFormats(quality))
        {
            foreach (string rid in new[] { numRid, kuwoRid.Trim() }.Distinct())
            {
                string conv = await Http.GetStringAsync(
                    $"https://antiserver.kuwo.cn/anti.s?type=convert_url&format={format}&rid={Uri.EscapeDataString(rid)}")
                    .ConfigureAwait(false);
                conv = (conv ?? "").Trim();
                if (!conv.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

                var probe = await AudioSniffer.ProbeAsync(conv).ConfigureAwait(false);
                if (IsUsable(probe)) return probe.FinalUri ?? conv;
            }
        }
        return null;
    }

    /// <summary>归一化酷我 rid：去掉 MUSIC_ 前缀（签名/新接口使用纯数字 id）。</summary>
    private static string NormalizeRid(string rid)
    {
        string r = rid.Trim();
        return r.StartsWith("MUSIC_", StringComparison.OrdinalIgnoreCase) ? r["MUSIC_".Length..] : r;
    }

    /// <summary>单条签名通道取链并校验；不满足（非 200/加密格式/试听/非音频/无损档被降档）返回 null。</summary>
    private static async Task<string?> TrySignedAsync(string numRid, string br, string source, bool wantFlac)
    {
        try
        {
            string api = "http://nmobi.kuwo.cn/mobi.s?f=web&type=convert_url_with_sign"
                + $"&br={br}&rid={Uri.EscapeDataString(numRid)}"
                + $"&source={Uri.EscapeDataString(source)}&user=0";
            string body = await Http.GetStringAsync(api).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body)) return null;

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("code", out var codeEl) || codeEl.ValueKind != JsonValueKind.Number
                || codeEl.GetInt32() != 200) return null;
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;

            string link = GetString(data, "url");
            if (!link.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;

            string fmt = GetString(data, "format");
            // 加密容器（mflac/mgg…）或未知格式直接放弃，避免下到无法解码的块
            if (!PlayableFormats.Contains(fmt)) return null;

            long bitrate = 0;
            if (data.TryGetProperty("bitrate", out var brEl))
            {
                if (brEl.ValueKind == JsonValueKind.Number) bitrate = brEl.GetInt64();
                else if (brEl.ValueKind == JsonValueKind.String) long.TryParse(brEl.GetString(), out bitrate);
            }
            if (bitrate <= 1) return null; // 试听/提示音态（bitrate=1），不是整首

            // 链接后缀必须是可播明文格式（.mflac/.mgg 等在此被挡）
            string ext = MusicResolver.GuessExt(link);
            if (!PlayableFormats.Contains(ext)) return null;

            // 无损档：服务端降成 mp3/aac 时不在该档接受，交给后续 mp3 档重新取
            if (wantFlac &&
                (!string.Equals(fmt, "flac", StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(ext, "flac", StringComparison.OrdinalIgnoreCase)))
                return null;

            var probe = await AudioSniffer.ProbeAsync(link).ConfigureAwait(false);
            if (!IsUsable(probe)) return null;
            if (wantFlac &&
                !string.Equals(probe.Format, "flac", StringComparison.OrdinalIgnoreCase))
                return null;

            return probe.FinalUri ?? link;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>内容探测是否为完整全曲：是音频，且体积未知或明显大于试听阈值、非已知提示音大小。</summary>
    private static bool IsUsable(AudioSniffer.ProbeResult probe)
    {
        if (!probe.IsAudio || string.IsNullOrEmpty(probe.FinalUri)) return false;
        if (probe.TotalBytes is long size && size > 0)
        {
            if (size <= TrialThreshold) return false;
            if (Array.IndexOf(KnownTrialSizes, size) >= 0) return false;
        }
        return true;
    }

    /// <summary>安全读取字符串属性；缺失返回空串。</summary>
    private static string GetString(JsonElement el, string name)
        => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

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
