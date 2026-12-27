using System.Text;
using Player.Core;
using Player.Core.Models;

namespace Player.Core.NetEase;

/// <summary>
/// 歌词本地存取：
/// - 本地歌曲优先读取同目录同名 .lrc；在线歌曲读取 config\lyrics 下按「歌名 - 歌手」归档的 lrc。
/// - 联网拉取到的歌词落盘：本地曲写回歌曲同目录，在线曲写入 config\lyrics 独立文件夹。
/// 读取兼容 UTF-8（含/不含 BOM）与 GBK(936)；写入统一 UTF-8 无 BOM。
/// </summary>
public static class LyricStore
{
    private static readonly Encoding Gbk = Encoding.GetEncoding(936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    /// <summary>尝试从本地读取歌词；无本地文件或解析为空返回 null。</summary>
    public static List<LyricLine>? TryLoad(SongTrack track)
    {
        string? path = ResolveLocalPath(track);
        if (path is null || !File.Exists(path)) return null;

        try
        {
            string text = ReadTextDetect(path);
            var lines = LyricParser.Parse(text, null);
            return lines.Count > 0 ? lines : null;
        }
        catch { return null; }
    }

    /// <summary>把联网拉取的原文歌词落盘；原文为空则不写。译文暂不持久化（本地 lrc 一般不含译文）。</summary>
    public static void Save(SongTrack track, string? original)
    {
        if (string.IsNullOrWhiteSpace(original)) return;
        try
        {
            string? path = ResolveSavePath(track);
            if (path is null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, original.TrimEnd() + Environment.NewLine, new UTF8Encoding(false));
        }
        catch { /* 落盘失败不影响播放 */ }
    }

    /// <summary>本地曲：歌曲同目录同名 .lrc；在线曲：config\lyrics\歌名 - 歌手.lrc。</summary>
    private static string? ResolveLocalPath(SongTrack track)
    {
        if (track.IsLocal && !string.IsNullOrEmpty(track.FilePath))
            return Path.ChangeExtension(track.FilePath, ".lrc");

        string name = SafeFileName($"{track.Title} - {track.Artist}");
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Path.Combine(SettingsStore.Load().ResolveLyricDir(), name + ".lrc");
    }

    /// <summary>落盘路径：本地曲写回同目录；在线曲写入独立歌词文件夹。</summary>
    private static string? ResolveSavePath(SongTrack track)
    {
        if (track.IsLocal && !string.IsNullOrEmpty(track.FilePath))
            return Path.ChangeExtension(track.FilePath, ".lrc");

        string name = SafeFileName($"{track.Title} - {track.Artist}");
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Path.Combine(SettingsStore.Load().ResolveLyricDir(), name + ".lrc");
    }

    /// <summary>按 BOM / 严格 UTF-8 探测读取文本，失败回退 GBK。</summary>
    private static string ReadTextDetect(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try
        {
            var strict = new UTF8Encoding(false, true);
            return strict.GetString(bytes);
        }
        catch
        {
            return Gbk.GetString(bytes);
        }
    }

    /// <summary>清理文件名中的非法字符，过长截断。</summary>
    private static string SafeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        name = name.Trim();
        return name.Length > 80 ? name[..80] : name;
    }
}
