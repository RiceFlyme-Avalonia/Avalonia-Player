using System.Text;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Player.Core;

/// <summary>
/// 本地备用字体接入 Avalonia：
/// <see cref="FontExtractor"/> 的会话兜底走 GDI 的 AddFontResourceW，只对 GDI 绘制生效；
/// Avalonia 底层的 Skia/DirectWrite 看不到这部分会话字体，因此仅存在于 config\fonts 的字体
/// （系统未安装时）必须通过私有字体集合注册进 FontManager，界面才能按族名取用。
/// 集合为进程会话级：不复制到系统 Fonts、不写注册表，进程退出即释放。
/// 调用时机：Avalonia 平台初始化完成、创建任何窗体之前（App.OnFrameworkInitializationCompleted）。
/// </summary>
public static class AvaloniaFonts
{
    /// <summary>私有集合固定键：scheme 必须是 FontManager.FontCollectionScheme（"fonts"），否则 AddFontCollection 抛异常。</summary>
    private static readonly Uri CollectionKey = new("fonts:player-local");

    private static LocalFontCollection? _collection;
    private static bool _registered;

    /// <summary>清单族名 → 字体文件内部字形族名（用于按 fonts:key#Face 形式精确指向私有集合）。</summary>
    private static readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>把界面使用的族名解析为可用字体族名：私有集合字体返回 `fonts:player-local#&lt;字形族名&gt;`；否则原样返回。</summary>
    public static string Resolve(string family)
    {
        if (_aliases.TryGetValue(family, out var face) && face.Length > 0)
            return $"{CollectionKey}#{face}";
        return family;
    }

    /// <summary>
    /// 把 config\fonts 中系统未安装的清单字体注册进 FontManager。
    /// 失败全部静默（字体缺失时由平台字体回退，不影响启动）。返回成功装入的字形集个数。
    /// </summary>
    public static int RegisterLocal()
    {
        if (_registered) return _collection?.Count ?? 0;
        _registered = true;

        int loaded = 0;
        var log = new StringBuilder();
        try
        {
            var coll = new LocalFontCollection(CollectionKey);
            var faces = new List<string>();
            foreach (var item in FontCatalog.Items)
            {
                try
                {
                    string path = Path.Combine(Paths.FontsDir, item.File);
                    if (!File.Exists(path)) continue;
                    // 系统已安装的字体直接由平台字体管理器提供，无需私有集合重复装入
                    if (FontExtractor.StateOf(item) == FontExtractor.FontState.SystemInstalled) continue;
                    string? face = coll.TryLoad(path);
                    if (face is null)
                    {
                        log.AppendLine($"装入失败  file={item.File}  family={item.Family}");
                        continue;
                    }
                    loaded++;
                    faces.Add(face);
                    _aliases[item.Family] = face;
                    log.AppendLine($"已装入  file={item.File}  family={item.Family}  字形族名={face}");
                }
                catch (Exception ex)
                {
                    log.AppendLine($"异常  file={item.File}  {ex.GetType().Name}");
                }
            }

            if (loaded > 0)
            {
                FontManager.Current.AddFontCollection(coll);
                _collection = coll;
            }

            foreach (var face in faces)
            {
                bool plain = false, scoped = false;
                try { plain = FontManager.Current.TryGetGlyphTypeface(new Typeface(face), out _); }
                catch { }
                try { scoped = FontManager.Current.TryGetGlyphTypeface(new Typeface($"{CollectionKey}#{face}"), out _); }
                catch { }
                log.AppendLine($"验证私有集合  family={face}  裸族名={plain}  集合限定={scoped}");
            }
        }
        catch (Exception ex)
        {
            log.AppendLine($"注册整体失败  {ex.GetType().Name}  {ex.Message}");
        }

        WriteLog(log, loaded);
        return loaded;
    }

    /// <summary>注册结果写入 config\fonts\register.log（UTF-8 无 BOM）；仅在确有字体装入时落盘。</summary>
    private static void WriteLog(StringBuilder log, int loaded)
    {
        if (loaded == 0) return;
        try
        {
            Directory.CreateDirectory(Paths.FontsDir);
            File.WriteAllText(
                Path.Combine(Paths.FontsDir, "register.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  本地备用字体注册（装入 {loaded} 个）{Environment.NewLine}{log}",
                new UTF8Encoding(false));
        }
        catch { /* 日志失败不影响主流程 */ }
    }
}

/// <summary>
/// 磁盘字体集合：从文件流直接解析字形集（TrueType / OpenType / TrueType Collection），不经 AssetLoader。
/// </summary>
public sealed class LocalFontCollection : FontCollectionBase
{
    public LocalFontCollection(Uri key) => Key = key;

    /// <inheritdoc />
    public override Uri Key { get; }

    /// <summary>加载单个字体文件，成功返回字体内部字形族名，失败返回 null。</summary>
    public string? TryLoad(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (!TryAddGlyphTypeface(stream, out var glyphTypeface) || glyphTypeface is null) return null;
            return glyphTypeface.FamilyName;
        }
        catch { return null; }
    }
}
