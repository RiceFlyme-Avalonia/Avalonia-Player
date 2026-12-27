using IO = System.IO;
using System.Text.Json;
using Avalonia.Media.Imaging;
using Player.Core;
using Player.Core.Models;
using TagLib;

namespace Player.Core.NetEase;

/// <summary>
/// 图片归档与标签嵌入：
/// 封面 / 歌手写真下载后分类存到 config\images\cover、config\images\artist 独立文件夹；
/// 本地曲封面优先尝试写入音频文件内嵌标签（mp3/flac），容器不支持或写入失败时静默落本地文件夹兜底。
/// </summary>
public static class ImageStore
{
    /// <summary>可安全写入内嵌封面标签的音频容器（ape 等封装差异大，跳过以免损坏原文件）。</summary>
    private static readonly HashSet<string> EmbeddableExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".ogg"
    };

    /// <summary>加载专辑封面：先读本地归档，缺失则下载归档；本地曲可嵌入标签。</summary>
    public static async Task<Bitmap?> LoadCoverAsync(SongTrack track)
    {
        string? url = track.CoverUrl;
        if (string.IsNullOrWhiteSpace(url)) return null;

        // 内嵌封面 / 本地文件：直接读取，不再归档。
        if (url.StartsWith("embedded://", StringComparison.OrdinalIgnoreCase) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return LoadLocal(url);

        // 封面归档文件名：<歌曲名>-<歌手名>
        string baseName = SafeName($"{track.Title}-{track.Artist}");
        return await LoadArchivedAsync(url, Paths.CoverDir, baseName, track, embed: true).ConfigureAwait(false);
    }

    /// <summary>加载歌手写真多张：酷我写真源按歌手名取多图并归档（<歌手名>01、<歌手名>02…），供轮流播放。</summary>
    public static async Task<List<Bitmap>> LoadArtistPhotosAsync(SongTrack track)
    {
        var result = new List<Bitmap>();
        if (string.IsNullOrWhiteSpace(track.Artist)) return result;

        string dir = SettingsStore.Load().ResolveArtistDir();
        IO.Directory.CreateDirectory(dir);
        string artist = SafeName(track.Artist);

        // 1) 本地归档：按序号载入已有写真
        var local = new List<string>();
        for (int i = 1; i <= 20; i++)
        {
            var f = FindArchived(dir, $"{artist}{i:D2}");
            if (f is not null) local.Add(f);
        }
        if (local.Count > 0)
        {
            foreach (var f in local)
            {
                try { result.Add(new Bitmap(f)); } catch { }
            }
            return result;
        }

        // 2) 酷我歌手写真多图接口（big_artist_pic 列表）
        string api = "https://artistpicserver.kuwo.cn/pic.web?type=big_artist_pic&pictype=url&content=list&id=0&name="
            + Uri.EscapeDataString(track.Artist)
            + "&rid=&from=pc&json=1&version=1&width=1366&height=768";
        string body = await Http.GetStringAsync(api).ConfigureAwait(false);
        var urls = ExtractPhotoUrls(body);

        int idx = 0;
        foreach (string url in urls.Take(6))
        {
            byte[] bytes = await Http.GetBytesAsync(url).ConfigureAwait(false);
            if (bytes.Length == 0) continue;
            idx++;
            string file = IO.Path.Combine(dir, $"{artist}{idx:D2}.jpg");
            try { await IO.File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false); } catch { }
            try { result.Add(new Bitmap(new IO.MemoryStream(bytes))); } catch { }
        }
        return result;
    }

    /// <summary>从酷我写真接口 JSON 提取图片地址（bkurl / wpurl 两种键）。</summary>
    private static List<string> ExtractPhotoUrls(string body)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(body)) return list;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("array", out var arr)) return list;
            foreach (var el in arr.EnumerateArray())
            {
                string? u = null;
                if (el.TryGetProperty("bkurl", out var b) && b.ValueKind == JsonValueKind.String) u = b.GetString();
                else if (el.TryGetProperty("wpurl", out var w) && w.ValueKind == JsonValueKind.String) u = w.GetString();
                if (!string.IsNullOrWhiteSpace(u)) list.Add(u);
            }
        }
        catch { }
        return list;
    }

    /// <summary>读取本地路径或 embedded:// 内嵌封面；失败返回 null。</summary>
    private static Bitmap? LoadLocal(string url)
    {
        try
        {
            string path = url.StartsWith("embedded://", StringComparison.OrdinalIgnoreCase)
                ? url["embedded://".Length..]
                : url;
            return IO.File.Exists(path) ? new Bitmap(path) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>下载（或读归档）图片，写入归档目录；embed=true 时本地曲尝试嵌入封面标签。</summary>
    private static async Task<Bitmap?> LoadArchivedAsync(string url, string dir, string baseName, SongTrack track, bool embed)
    {
        try
        {
            IO.Directory.CreateDirectory(dir);

            // 先查归档目录是否已有该曲图片（jpg/png/webp 任一）。
            string? existing = FindArchived(dir, baseName);
            byte[] bytes;
            if (existing is not null)
            {
                bytes = await IO.File.ReadAllBytesAsync(existing).ConfigureAwait(false);
            }
            else
            {
                bytes = await Http.GetBytesAsync(url).ConfigureAwait(false);
                if (bytes.Length == 0) return null;
                string archiveFile = IO.Path.Combine(dir, baseName + ".jpg");
                try { await IO.File.WriteAllBytesAsync(archiveFile, bytes).ConfigureAwait(false); } catch { }
            }

            // 本地曲封面：尝试嵌入音频标签，失败静默兜底（图片已在归档目录）。
            if (embed && track.IsLocal && !string.IsNullOrEmpty(track.FilePath))
                TryEmbedCover(track.FilePath!, bytes);

            return new Bitmap(new IO.MemoryStream(bytes));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>在归档目录按基础名查找已有图片（jpg/png/webp）。</summary>
    private static string? FindArchived(string dir, string baseName)
    {
        foreach (string ext in new[] { ".jpg", ".png", ".webp" })
        {
            string f = IO.Path.Combine(dir, baseName + ext);
            if (IO.File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>尝试把封面字节写入本地音频文件内嵌标签；容器不支持或异常时静默返回。</summary>
    private static void TryEmbedCover(string path, byte[] bytes)
    {
        try
        {
            if (!IO.File.Exists(path)) return;
            string ext = IO.Path.GetExtension(path);
            if (!EmbeddableExt.Contains(ext)) return;

            using var tagFile = TagLib.File.Create(path);
            var picture = new Picture(bytes)
            {
                Type = PictureType.FrontCover,
                Description = "Cover"
            };
            tagFile.Tag.Pictures = new[] { picture };
            tagFile.Save();
        }
        catch
        {
            // 嵌入失败：保留归档图片，不影响播放与显示。
        }
    }

    /// <summary>文件名安全化：替换非法字符、截断长度。</summary>
    private static string SafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) name = "unknown";
        foreach (char c in IO.Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Replace('/', '_').Replace('\\', '_');
        return name.Length > 80 ? name[..80] : name;
    }
}
