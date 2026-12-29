using System.Net.Http.Headers;

namespace Player.Core.NetEase;

/// <summary>
/// HTTP 助手：统一 User-Agent、短超时、自动跟随重定向（网易云外链/聚合接口会 302）。
/// 复用 uMedia.au3 中 _INETREAD_STR「带 UA、短超时、失败返回空」的思路，改用 HttpClient。
/// </summary>
public static class Http
{
    private static readonly HttpClient _client;
    private static readonly HttpClient _longClient;

    static Http()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12),
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));

        _longClient = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(5) };
        _longClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        _longClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
    }

    /// <summary>GET 文本（UTF-8）；任何失败返回空字符串，不抛异常。</summary>
    public static async Task<string> GetStringAsync(string url, string? referer = null)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(referer))
                req.Headers.Referrer = new Uri(referer);
            using var resp = await _client.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch { return ""; }
    }

    /// <summary>POST 表单（application/x-www-form-urlencoded）读取文本；任何失败返回空字符串，不抛异常。</summary>
    public static async Task<string> PostFormStringAsync(string url, string formBody, string? referer = null)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrEmpty(referer))
                req.Headers.Referrer = new Uri(referer);
            req.Content = new StringContent(
                formBody, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
            using var resp = await _client.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return "";
            return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        }
        catch { return ""; }
    }

    /// <summary>GET 字节流（图片/音频探测）；任何失败返回空数组，不抛异常。</summary>
    public static async Task<byte[]> GetBytesAsync(string url)
    {
        try
        {
            using var resp = await _client.GetAsync(url, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return Array.Empty<byte>();
            return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        catch { return Array.Empty<byte>(); }
    }

    /// <summary>HEAD/GET 探测资源大小（字节）；失败返回 null。用于判断外链是否被截成试听。</summary>
    public static async Task<long?> GetContentLengthAsync(string url)
    {
        try
        {
            using var resp = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            long? len = resp.Content.Headers.ContentLength;
            return len is > 0 ? len : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 流式下载到本地文件（长超时、浏览器 UA、自动跟随重定向）；成功返回 true。
    /// 用于在线曲先落盘再交本地引擎播放，绕开在线直链 HTTP 访问层在本环境提前 EOF 的问题。
    /// 若响应声明了 Content-Length 而落盘不足，视为残缺，删除后重试一次；HTML 错误页同样剔除。
    /// </summary>
    public static async Task<bool> DownloadToFileAsync(string url, string destPath, CancellationToken ct = default)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                using var resp = await _longClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return false;
                long? contentLength = resp.Content.Headers.ContentLength;

                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await src.CopyToAsync(fs, 65536, ct).ConfigureAwait(false);
                fs.Flush();

                // 反爬/失效直链常返回 200 的 HTML 错误页：落盘后嗅探文件头，命中则删除并判失败
                if (IsHtmlErrorPage(resp.Content.Headers.ContentType?.ToString(), destPath))
                {
                    try { File.Delete(destPath); } catch { }
                    return false;
                }

                var info = new FileInfo(destPath);
                // 服务器声明了完整长度但落盘偏小：下载不完整，删除后重试一次
                if (contentLength is > 0 && info.Length < contentLength)
                {
                    try { File.Delete(destPath); } catch { }
                    if (attempt == 0) continue;
                    return false;
                }
                return info.Length > 0;
            }
            catch { return false; }
        }
        return false;
    }

    /// <summary>判断下载落盘文件是否为 HTML/文本错误页（而非真实音频）。</summary>
    public static bool IsHtmlErrorPage(string? contentType, string destPath)
    {
        try
        {
            if (!string.IsNullOrEmpty(contentType) &&
                contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                return true;

            var info = new FileInfo(destPath);
            if (info.Length <= 0) return false;
            int headLen = (int)Math.Min(1024, info.Length);
            var head = new byte[headLen];
            using var r = File.OpenRead(destPath);
            int read = r.Read(head, 0, headLen);
            if (read <= 0) return false;

            var text = System.Text.Encoding.UTF8.GetString(head, 0, read);
            int lt = text.IndexOf('<');
            if (lt < 0) return false;
            var tail = text.Substring(lt, Math.Min(48, text.Length - lt)).TrimStart().ToLowerInvariant();
            return tail.StartsWith("<!doctype html") || tail.StartsWith("<html") ||
                   tail.StartsWith("<head") || tail.StartsWith("<body");
        }
        catch { return false; }
    }

    /// <summary>
    /// 跟随 302 重定向链，返回最终落地的直链地址；失败返回原 url。
    /// 外链（网易云 outer / Meting）先在 .NET 侧解析到 CDN 最终签名地址，再交播放引擎，
    /// 避免引擎自身跟随重定向时 UA/链路不一致导致流提前中断。
    /// </summary>
    public static async Task<string> GetFinalUriAsync(string url)
    {
        try
        {
            using var resp = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            var final = resp.RequestMessage?.RequestUri;
            return final?.AbsoluteUri ?? url;
        }
        catch { return url; }
    }
}
