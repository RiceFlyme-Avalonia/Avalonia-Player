namespace Player.Core;

/// <summary>
/// 路径定位：绿色免安装结构，配置相对 exe 所在目录，不写注册表、不装服务。
/// 复用软件工具箱 Avalonia 版 Paths 的同一思路：发布后取 exe 目录，
/// 调试（Debug）时 exe 旁没有 config 则回退到源码目录，使 F5 与命令行共用同一份配置。
/// </summary>
public static class Paths
{
    private static string? _appDir;

    /// <summary>exe 所在目录（发布后即播放器安装目录）。</summary>
    public static string BaseDir => AppContext.BaseDirectory.TrimEnd('\\', '/');

    /// <summary>实际应用根目录：优先 exe 旁目录（发布形态）；调试模式回退源码目录。</summary>
    public static string AppDir
    {
        get
        {
            if (_appDir is null)
            {
                if (File.Exists(Path.Combine(BaseDir, "config", "settings.json")))
                {
                    _appDir = BaseDir;
                }
                else
                {
                    string? src = FindSourceRoot();
                    _appDir = src ?? BaseDir;
                }
            }
            return _appDir;
        }
    }

    /// <summary>从 exe 目录向上查找源码根（含 Player.csproj 的目录），找不到返回 null。</summary>
    private static string? FindSourceRoot()
    {
        var d = new DirectoryInfo(BaseDir);
        for (int i = 0; i < 8 && d is not null; i++, d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "Player.csproj")))
                return d.FullName.TrimEnd('\\', '/');
        }
        return null;
    }

    /// <summary>配置目录（settings.json、缓存等）。</summary>
    public static string ConfigDir => Path.Combine(AppDir, "config");

    /// <summary>图片缓存目录（封面、歌手写真）。</summary>
    public static string CacheDir => Path.Combine(ConfigDir, "cache");

    /// <summary>歌词独立存放目录：在线拉取的 lrc 落盘于此；本地曲优先读取歌曲同目录同名 lrc。</summary>
    public static string LyricDir => Path.Combine(ConfigDir, "lyrics");

    /// <summary>图片独立存放目录：封面与歌手写真分类归档，区别于临时下载缓存 cache。</summary>
    public static string ImageDir => Path.Combine(ConfigDir, "images");

    /// <summary>专辑封面归档子目录。</summary>
    public static string CoverDir => Path.Combine(ImageDir, "cover");

    /// <summary>歌手写真归档子目录。</summary>
    public static string ArtistDir => Path.Combine(ImageDir, "artist");

    /// <summary>在线曲目本地缓存目录：先由 .NET 下载全曲到磁盘，再交引擎播放本地文件。</summary>
    public static string OnlineCacheDir => Path.Combine(CacheDir, "online");

    /// <summary>本地备用字体目录（微软雅黑 / 楷体 / 华文彩云；系统缺失时的提取与下载落点）。</summary>
    public static string FontsDir => Path.Combine(ConfigDir, "fonts");

    /// <summary>运行日志文件（标签读取失败、扫描异常等诊断信息）。</summary>
    public static string LogFile => Path.Combine(ConfigDir, "player.log");
}
