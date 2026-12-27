using Avalonia.Media.Imaging;
using Player.Core;
using Player.Core.NetEase;

namespace Player.Views;

/// <summary>
/// 图片加载器：从 http(s) 或本地路径异步加载 Avalonia Bitmap，
/// http 图片按 URL 哈希缓存到 config\cache，避免重复下载。
/// </summary>
public static class ImageLoader
{
    /// <summary>加载图片；任何失败返回 null。</summary>
    public static async Task<Bitmap?> LoadAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Paths.CacheDir);
                string cacheFile = Path.Combine(Paths.CacheDir, HashName(url) + ".img");
                byte[] bytes;
                if (File.Exists(cacheFile))
                {
                    bytes = await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false);
                }
                else
                {
                    bytes = await Http.GetBytesAsync(url).ConfigureAwait(false);
                    if (bytes.Length > 0)
                    {
                        try { await File.WriteAllBytesAsync(cacheFile, bytes).ConfigureAwait(false); } catch { }
                    }
                }
                if (bytes.Length == 0) return null;
                return new Bitmap(new MemoryStream(bytes));
            }
            if (File.Exists(url))
                return new Bitmap(url);
        }
        catch { /* 解码失败返回 null */ }
        return null;
    }

    /// <summary>URL 稳定哈希文件名（避免非法字符）。</summary>
    private static string HashName(string url)
    {
        unchecked
        {
            uint h = 2166136261;
            foreach (char c in url)
            {
                h ^= c;
                h *= 16777619;
            }
            return h.ToString("x8");
        }
    }
}
