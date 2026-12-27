using System.Text;
using System.Text.Json;
using Player.Core.Models;

namespace Player.Core.Video;

/// <summary>
/// 视频列表持久化：config\videos.json。
/// 本地视频存文件路径与断点；在线视频存标题、网址与断点（网址不进列表 UI，仅落盘配置）。
/// </summary>
public static class VideoStore
{
    private static string StorePath => Path.Combine(Paths.ConfigDir, "videos.json");

    /// <summary>读取已保存的视频列表；本地文件缺失则剔除，解析失败返回空列表。</summary>
    public static List<VideoTrack> Load()
    {
        var list = new List<VideoTrack>();
        if (!File.Exists(StorePath)) return list;
        try
        {
            string json = File.ReadAllText(StorePath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("local", out var local))
            {
                foreach (var f in local.EnumerateArray())
                {
                    // 兼容旧版纯路径字符串数组；新版为 { path, positionMs } 对象
                    string? path;
                    double positionMs = 0;
                    double durationMs = 0;
                    if (f.ValueKind == JsonValueKind.String)
                    {
                        path = f.GetString();
                    }
                    else
                    {
                        path = f.TryGetProperty("path", out var p) ? p.GetString() : null;
                        if (f.TryGetProperty("positionMs", out var pos)) positionMs = pos.GetDouble();
                        if (f.TryGetProperty("durationMs", out var dur)) durationMs = dur.GetDouble();
                    }
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                    var info = new FileInfo(path);
                    list.Add(new VideoTrack
                    {
                        IsLocal = true,
                        FilePath = path,
                        Title = Path.GetFileNameWithoutExtension(path),
                        Format = info.Extension.TrimStart('.').ToLowerInvariant(),
                        SizeBytes = info.Exists ? info.Length : null,
                        PositionMs = positionMs,
                        Duration = durationMs > 0 ? TimeSpan.FromMilliseconds(durationMs) : TimeSpan.Zero,
                    });
                }
            }

            if (doc.RootElement.TryGetProperty("online", out var online))
            {
                foreach (var o in online.EnumerateArray())
                {
                    var title = o.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                    var url = o.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                    var positionMs = o.TryGetProperty("positionMs", out var pos) ? pos.GetDouble() : 0;
                    var durationMs = o.TryGetProperty("durationMs", out var dur) ? dur.GetDouble() : 0;
                    if (string.IsNullOrEmpty(url)) continue;
                    list.Add(new VideoTrack
                    {
                        IsLocal = false,
                        Title = title,
                        Url = url,
                        PositionMs = positionMs,
                        Duration = durationMs > 0 ? TimeSpan.FromMilliseconds(durationMs) : TimeSpan.Zero,
                    });
                }
            }
        }
        catch { /* 配置损坏时回退空列表，不阻断启动 */ }
        return list;
    }

    /// <summary>写回视频列表（本地路径+断点，在线标题/网址+断点），UTF-8 无 BOM。</summary>
    public static void Save(IEnumerable<VideoTrack> tracks)
    {
        try
        {
            using var ms = new MemoryStream();
            using var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();

            w.WriteStartArray("local");
            foreach (var t in tracks)
            {
                if (!t.IsLocal || string.IsNullOrEmpty(t.FilePath)) continue;
                w.WriteStartObject();
                w.WriteString("path", t.FilePath!);
                w.WriteNumber("positionMs", t.PositionMs);
                w.WriteNumber("durationMs", t.Duration.TotalMilliseconds);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("online");
            foreach (var t in tracks)
            {
                if (t.IsLocal || string.IsNullOrEmpty(t.Url)) continue;
                w.WriteStartObject();
                w.WriteString("title", t.Title);
                w.WriteString("url", t.Url!);
                w.WriteNumber("positionMs", t.PositionMs);
                w.WriteNumber("durationMs", t.Duration.TotalMilliseconds);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteEndObject();
            // 必须先 Flush：Utf8JsonWriter 默认缓冲在内部，未 Flush/Dispose 前 MemoryStream 为空，会写出 0 字节文件
            w.Flush();
            Directory.CreateDirectory(Paths.ConfigDir);
            File.WriteAllText(StorePath, Encoding.UTF8.GetString(ms.ToArray()), new UTF8Encoding(false));
        }
        catch { /* 保存失败静默，下次启动仍读旧值 */ }
    }
}
