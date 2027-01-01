using System.Text;
using Player.Core.Models;
using Player.Core.Player;
using TagLib;

namespace Player.Core.Local;

/// <summary>
/// 本地音乐库：递归扫描指定目录或读取指定文件，用 TagLibSharp 读取
/// 标题/歌手/专辑/时长，并结合文件信息得到大小与格式。单文件失败不影响整体。
/// </summary>
public static class LocalLibrary
{
    /// <summary>支持的本地音频扩展名（小写、含点）。</summary>
    public static readonly string[] SupportedExtensions =
    {
        ".ape", ".flac", ".mp3", ".m4a", ".ogg", ".wav", ".wma", ".aac", ".opus", ".mka",
    };

    /// <summary>“常见格式”对应的扩展名（与自动扫描弹窗文案一致：.mp3 .flac .ape .m4a .ogg）。</summary>
    public static readonly HashSet<string> CommonExtensions =
        new(new[] { ".mp3", ".flac", ".ape", ".m4a", ".ogg" }, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 按设置中的时长/格式规则构建扫描过滤器。
    /// 时长：2分钟以上→120 秒下限；30秒以上→30 秒下限；全部时长→不限制。
    /// 格式：常见格式→仅 5 种；全部音频格式→全部受支持扩展名。
    /// </summary>
    public static ScanFilter BuildFilter(string durationRule, string formatRule)
    {
        var filter = new ScanFilter();

        filter.MinSeconds = durationRule switch
        {
            "30秒以上" => 30.0,
            "2分钟以上" => 120.0,
            _ => null, // 全部时长
        };

        if (formatRule == "常见格式")
            filter.EnabledExtensions = new HashSet<string>(CommonExtensions, StringComparer.OrdinalIgnoreCase);

        return filter;
    }

    /// <summary>
    /// 自动扫描过滤规则：EnabledExtensions 为空表示全部支持格式；
    /// MinSeconds/MaxSeconds 为 null 表示该方向不限制。
    /// </summary>
    public sealed class ScanFilter
    {
        public HashSet<string>? EnabledExtensions;
        public double? MinSeconds;
        public double? MaxSeconds;

        /// <summary>某扩展名是否通过格式过滤。</summary>
        public bool ExtensionAllowed(string ext)
            => EnabledExtensions is null || EnabledExtensions.Count == 0 || EnabledExtensions.Contains(ext);

        /// <summary>某时长是否通过时长过滤。</summary>
        public bool DurationAllowed(TimeSpan duration)
        {
            if (MinSeconds is not null && duration.TotalSeconds < MinSeconds.Value) return false;
            if (MaxSeconds is not null && duration.TotalSeconds > MaxSeconds.Value) return false;
            return true;
        }
    }

    /// <summary>扫描多个目录（| 分隔或列表），按规则过滤，返回本地歌曲模型列表。</summary>
    public static List<SongTrack> Scan(IEnumerable<string> directories, ScanFilter? filter = null)
        => Scan(directories, filter, out _);

    /// <summary>
    /// 扫描多个目录（| 分隔或列表），按规则过滤，返回本地歌曲模型列表。
    /// encryptedSkipped 为被跳过的加密缓存文件数（.kgm/.kgg/.kgma/.vpr 及 .kgm.flac 等双扩展名）。
    /// </summary>
    public static List<SongTrack> Scan(IEnumerable<string> directories, ScanFilter? filter, out int encryptedSkipped)
    {
        encryptedSkipped = 0;
        var result = new List<SongTrack>();
        var validDirs = directories
            .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (validDirs.Count == 0) return result;

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in validDirs)
        {
            foreach (var f in SafeEnumerateFiles(dir))
            {
                // 加密缓存（.kgm/.kgma/.kgg/.vpr，含 xxx.kgm.flac 双扩展名）优先拦截并计数：
                // 无论最终扩展名是否在白名单内（裸 .kgma/.kgg 也计入提示），都不送进 TagLib/解码器。
                if (VlcPlayer.IsEncryptedFile(f))
                {
                    encryptedSkipped++;
                    continue;
                }

                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (Array.Exists(SupportedExtensions, e => e == ext) && (filter?.ExtensionAllowed(ext) ?? true))
                    files.Add(f);
            }
        }

        foreach (var path in files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var track = ReadOne(path);
            // 时长过滤：标签读取失败（时长为 0）且设置了最小秒数时会被排除
            if (filter is not null && !filter.DurationAllowed(track.Duration)) continue;
            result.Add(track);
        }

        AppLog.Info($"[本地扫描] 目录 {validDirs.Count} 个，候选音频 {files.Count} 个，加密跳过 {encryptedSkipped} 个，返回 {result.Count} 首");
        return result;
    }

    /// <summary>
    /// 读取用户手动添加的文件（支持单个或多选批量）：仅保留受支持的音频、去重，
    /// 不做时长过滤（用户明确选择的文件一律保留）。
    /// </summary>
    public static List<SongTrack> ReadFiles(IEnumerable<string> paths)
        => ReadFiles(paths, out _);

    /// <summary>
    /// 读取用户手动添加的文件；encryptedSkipped 为被跳过的加密缓存文件数。
    /// </summary>
    public static List<SongTrack> ReadFiles(IEnumerable<string> paths, out int encryptedSkipped)
    {
        encryptedSkipped = 0;
        var result = new List<SongTrack>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string path = raw.Trim();
            if (!System.IO.File.Exists(path)) continue;

            // 加密缓存优先拦截并计数（含裸 .kgma/.kgg 与 .kgm.flac 双扩展名）
            if (VlcPlayer.IsEncryptedFile(path))
            {
                encryptedSkipped++;
                continue;
            }

            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (!Array.Exists(SupportedExtensions, e => e == ext)) continue;
            files.Add(path);
        }

        foreach (var path in files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            result.Add(ReadOne(path));
        return result;
    }

    /// <summary>读取单个文件的歌曲信息；标签缺失或读取失败时用文件名兜底。</summary>
    public static SongTrack ReadOne(string path)
    {
        var info = new FileInfo(path);
        var track = new SongTrack
        {
            IsLocal = true,
            Source = "本地",
            FilePath = path,
            SizeBytes = info.Exists ? info.Length : null,
            Format = info.Extension.TrimStart('.').ToLowerInvariant(),
        };

        try
        {
            using var tag = TagLib.File.Create(path);
            track.Title = FixEncoding(tag.Tag.Title);
            track.Artist = FixEncoding(tag.Tag.JoinedPerformers);
            track.Album = FixEncoding(tag.Tag.Album);
            track.Duration = tag.Properties.Duration;
            // 封面：TagLib 可读取内嵌图片，先保存到模型（播放页按需使用）
            if (tag.Tag.Pictures?.Length > 0)
                track.CoverUrl = "embedded://" + path;
        }
        catch (Exception ex)
        {
            // 标签读取失败（损坏/不支持/被裁剪）：记录诊断信息，保留文件信息，时长留空
            AppLog.Warn($"读取本地标签失败：{path}", ex);
        }

        // 标签标题缺失时用文件名（去扩展名）兜底
        if (string.IsNullOrEmpty(track.Title))
            track.Title = Path.GetFileNameWithoutExtension(path);
        return track;
    }

    // ---------- 标签编码乱码兜底 ----------

    /// <summary>GBK(936) 编码，用于把被误按 Latin1 解码的标签文本重新解码。</summary>
    private static readonly Encoding Gbk = Encoding.GetEncoding(936,
        EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    /// <summary>
    /// 标签文本编码兜底：检测到乱码特征（替换符或连续西欧重音字符）时，
    /// 先按 Latin1 回退字节再按 GBK 重解；结果含中文才采用，否则保留原值。
    /// </summary>
    private static string FixEncoding(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        if (!LooksMojibake(s)) return s;
        try
        {
            byte[] bytes = Encoding.Latin1.GetBytes(s);
            string gbk = Gbk.GetString(bytes);
            if (HasChinese(gbk)) return gbk;
        }
        catch { /* 重解失败保留原值 */ }
        return s;
    }

    /// <summary>疑似乱码：含 U+FFFD 替换符，或出现两个以上西欧重音字符。</summary>
    private static bool LooksMojibake(string s)
    {
        if (s.Contains('\uFFFD')) return true;
        int accented = 0;
        foreach (char c in s)
        {
            if (c is >= '\u00C0' and <= '\u00FF' && ++accented >= 2) return true;
        }
        return false;
    }

    /// <summary>字符串是否含 CJK 统一表意文字。</summary>
    private static bool HasChinese(string s)
    {
        foreach (char c in s)
            if (c >= '\u4E00' && c <= '\u9FFF') return true;
        return false;
    }

    /// <summary>递归枚举文件，遇无权限目录跳过。</summary>
    private static IEnumerable<string> SafeEnumerateFiles(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] subFiles = Array.Empty<string>();
            string[] subDirs = Array.Empty<string>();
            try { subFiles = Directory.GetFiles(dir); } catch { continue; }
            try { subDirs = Directory.GetDirectories(dir); } catch { }
            foreach (var f in subFiles) yield return f;
            foreach (var d in subDirs) pending.Push(d);
        }
    }
}
