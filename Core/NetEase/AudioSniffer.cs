using System.Net;
using System.Net.Http.Headers;

namespace Player.Core.NetEase;

/// <summary>
/// 音频内容探测：不相信 URL 扩展名与 Content-Length，只认响应头魔数与 Content-Type。
/// 用于剔除“链接失效后 302 到 HTML/JSON 错误页却被当成 .mp3”的伪音频，
/// 以及下载/缓存落盘后的内容校验（网页伪装成 mp3、JSON 错误体等）。
/// </summary>
public static class AudioSniffer
{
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
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return c;
    }

    /// <summary>网络探测结果。Format 为真实容器/编码格式（小写、无点）；IsAudio=false 表示确定不是音频。</summary>
    public sealed record ProbeResult(
        bool IsAudio, string Format, long? TotalBytes, string? ContentType, string? FinalUri, string? Error)
    {
        public static ProbeResult Fail(string? error = null) =>
            new(false, "", null, null, null, error);
    }

    /// <summary>只取前 4KB 探测真实内容；支持 Range 的 CDN 用 206，不支持则读响应流前 4KB 后释放。</summary>
    public static async Task<ProbeResult> ProbeAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            return ProbeResult.Fail("地址无效");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Range = new RangeHeaderValue(0, 4095);

            using var resp = await _client
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return ProbeResult.Fail($"HTTP {(int)resp.StatusCode}");

            string? contentType = resp.Content.Headers.ContentType?.ToString();
            long? total = null;
            if (resp.Content.Headers.ContentRange?.Length is long cr && cr > 0)
                total = cr;
            else if (resp.StatusCode == HttpStatusCode.OK &&
                     resp.Content.Headers.ContentLength is long cl && cl > 0)
                total = cl;

            byte[] head = await ReadHeadAsync(resp, 4096, ct).ConfigureAwait(false);
            string? finalUri = resp.RequestMessage?.RequestUri?.AbsoluteUri;
            string? format = DetectFormat(head, contentType, resp.RequestMessage?.RequestUri?.AbsolutePath);

            if (format is not null)
                return new ProbeResult(true, format, total, contentType, finalUri, null);

            // 魔数未识别：明确是文本类错误页则判死；音频 MIME / 二进制流保守放行，交给 FFmpeg 最终判定
            if (IsTextContent(head, contentType))
                return new ProbeResult(false, "", total, contentType, finalUri, "返回的是网页/文本错误内容");

            if (IsAudioContentType(contentType) ||
                string.IsNullOrWhiteSpace(contentType) ||
                contentType.Contains("octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                string fallback = ExtFromPath(resp.RequestMessage?.RequestUri?.AbsolutePath) ?? "mp3";
                return new ProbeResult(true, fallback, total, contentType, finalUri, null);
            }

            return ProbeResult.Fail("无法识别的内容类型");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ProbeResult.Fail(ex.Message);
        }
    }

    /// <summary>读取响应流前 max 字节（读完即释放，不下载整曲）。</summary>
    private static async Task<byte[]> ReadHeadAsync(HttpResponseMessage resp, int max, CancellationToken ct)
    {
        var buffer = new byte[max];
        int read = 0;
        try
        {
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            while (read < max)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(read, max - read), ct).ConfigureAwait(false);
                if (n <= 0) break;
                read += n;
            }
        }
        catch
        {
            // 部分服务器在 Range 读取后提前断开，已读到的头部仍可用于识别
        }
        return read == max ? buffer : buffer[..read];
    }

    /// <summary>
    /// 校验已落盘文件：返回真实音频格式；确定是网页/JSON/XML 错误页返回 "text"；
    /// 未知二进制返回 null（不判死，避免误删冷门编码）。
    /// </summary>
    public static string? DetectFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            byte[] head = ReadFileHead(path, 4096);
            string? format = DetectFormat(head, null, path);
            if (format is not null) return format;
            return LooksLikeText(head) ? "text" : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>文件是否为明确的文本错误页（HTML/JSON/XML），用于删除伪装成 mp3 的网页缓存/下载。</summary>
    public static bool IsErrorFile(string path) => DetectFile(path) == "text";

    /// <summary>文件是否可由魔数确定为音频；未知二进制不算错误（交给解码器）。</summary>
    public static bool IsKnownAudioFile(string path)
    {
        string? f = DetectFile(path);
        return f is not null && f != "text";
    }

    private static byte[] ReadFileHead(string path, int max)
    {
        using var fs = File.OpenRead(path);
        int n = (int)Math.Min(max, fs.Length);
        var b = new byte[n];
        int read = 0;
        while (read < n)
        {
            int r = fs.Read(b, read, n - read);
            if (r <= 0) break;
            read += r;
        }
        return read == n ? b : b[..read];
    }

    /// <summary>按文件头魔数识别音频格式；识别不出返回 null。</summary>
    public static string? DetectFormat(byte[]? h, string? contentType = null, string? pathOrUrl = null)
    {
        if (h is null || h.Length == 0) return null;

        // ID3 标签开头（mp3）
        if (h.Length >= 3 && h[0] == 0x49 && h[1] == 0x44 && h[2] == 0x33) return "mp3";
        // fLaC
        if (h.Length >= 4 && h[0] == 0x66 && h[1] == 0x4C && h[2] == 0x61 && h[3] == 0x43) return "flac";
        // OggS（ogg/opus）
        if (h.Length >= 4 && h[0] == 0x4F && h[1] == 0x67 && h[2] == 0x67 && h[3] == 0x53) return "ogg";
        // RIFF....WAVE
        if (h.Length >= 12 && h[0] == 0x52 && h[1] == 0x49 && h[2] == 0x46 && h[3] == 0x46
            && h[8] == 0x57 && h[9] == 0x41 && h[10] == 0x56 && h[11] == 0x45) return "wav";
        // ....ftyp（m4a/aac/mp4 容器）
        if (h.Length >= 8 && h[4] == 0x66 && h[5] == 0x74 && h[6] == 0x79 && h[7] == 0x70) return "m4a";
        // MAC 猿猴
        if (h.Length >= 4 && h[0] == 0x4D && h[1] == 0x41 && h[2] == 0x43 && h[3] == 0x20) return "ape";
        // wvpk（WavPack）
        if (h.Length >= 4 && h[0] == 0x77 && h[1] == 0x76 && h[2] == 0x70 && h[3] == 0x6B) return "wavpack";
        // ASF/WMA 头 GUID：30 26 B2 75 8E 66 CF 11
        if (h.Length >= 8 && h[0] == 0x30 && h[1] == 0x26 && h[2] == 0xB2 && h[3] == 0x75
            && h[4] == 0x8E && h[5] == 0x66 && h[6] == 0xCF && h[7] == 0x11) return "wma";

        // MPEG 音频帧同步：11 位 1（0xFF + 高 3 位 111）
        if (h.Length >= 2 && h[0] == 0xFF && (h[1] & 0xE0) == 0xE0)
        {
            // ADTS AAC：layer 两位为 00（h[1] & 0x06 == 0），如 F0/F1/F8/F9
            if ((h[1] & 0x06) == 0x00) return "aac";
            return "mp3";
        }

        return null;
    }

    /// <summary>内容是否为文本类错误页（HTML/JSON/XML）：结合 Content-Type 与文件头。</summary>
    private static bool IsTextContent(byte[] head, string? contentType)
    {
        if (!string.IsNullOrWhiteSpace(contentType))
        {
            string ct = contentType.ToLowerInvariant();
            bool htmlOrXml = ct.Contains("text/html") || ct.Contains("application/xhtml")
                || ct.Contains("text/xml") || ct.Contains("application/xml");
            bool json = ct.Contains("application/json") || ct.Contains("text/json");
            bool plain = ct.Contains("text/plain");

            if (htmlOrXml || json) return true;
            if (plain) return LooksLikeText(head);
        }
        return LooksLikeText(head);
    }

    /// <summary>头部是否为可打印文本（HTML/JSON/XML 错误体）；跳过 BOM 与前导空白。</summary>
    public static bool LooksLikeText(byte[] head)
    {
        if (head is null || head.Length == 0) return false;

        int start = 0;
        if (head.Length >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) start = 3;
        else if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xFE) start = 2;

        int printable = 0;
        int checkedCount = 0;
        for (int i = start; i < head.Length && checkedCount < 512; i++)
        {
            byte b = head[i];
            checkedCount++;
            if (b == 0x09 || b == 0x0A || b == 0x0D) { printable++; continue; }
            if (b >= 0x20 && b < 0x7F) { printable++; continue; }
            // UTF-8 多字节序列（中文等）也算文本
            if (b >= 0x80) { printable++; continue; }
        }
        if (checkedCount == 0 || printable / (double)checkedCount < 0.92) return false;

        int first = start;
        while (first < head.Length &&
               (head[first] == (byte)' ' || head[first] == (byte)'\t' ||
                head[first] == (byte)'\r' || head[first] == (byte)'\n'))
            first++;

        if (first < head.Length)
        {
            byte c = head[first];
            if (c == (byte)'<' || c == (byte)'{' || c == (byte)'[') return true;
        }

        string text = System.Text.Encoding.UTF8
            .GetString(head, start, Math.Min(head.Length - start, 512)).ToLowerInvariant();
        return text.Contains("<!doctype html") || text.Contains("<html") || text.Contains("<?xml")
            || text.Contains("<head") || text.Contains("<body");
    }

    private static bool IsAudioContentType(string? ct)
    {
        if (string.IsNullOrWhiteSpace(ct)) return false;
        ct = ct.ToLowerInvariant();
        return ct.StartsWith("audio/") || ct.Contains("mpeg") || ct.Contains("mp3")
            || ct.Contains("aac") || ct.Contains("flac") || ct.Contains("ogg") || ct.Contains("m4a");
    }

    private static string? ExtFromPath(string? pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl)) return null;
        try
        {
            string path = pathOrUrl;
            if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                path = new Uri(path).AbsolutePath;
            string ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            return ext.Length is > 0 and <= 5 ? ext : null;
        }
        catch
        {
            return null;
        }
    }
}
