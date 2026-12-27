using System.Text;
using System.Text.Json;

namespace Player.Core;

/// <summary>
/// 字体条目：定义界面依赖的字体族名、本地备用文件名、系统 Fonts 文件名与注册表值名，
/// 以及缺失时的下载直链。下载直链可由 config\font-sources.json 覆盖，便于补链接而不重新编译。
/// </summary>
public sealed class FontItem
{
    public FontItem(string family, string file, string systemFile, string regName, string license, string url, bool required)
    {
        Family = family;
        File = file;
        SystemFile = systemFile;
        RegName = regName;
        License = license;
        Url = url;
        Required = required;
    }

    public string Family { get; }
    public string File { get; }
    public string SystemFile { get; }
    public string RegName { get; }
    public string License { get; }
    /// <summary>下载直链；空字符串表示尚未配置，下载流程跳过并记入日志。</summary>
    public string Url { get; internal set; }
    public bool Required { get; }

    /// <summary>是否已配置可下载地址。</summary>
    public bool HasUrl => Url.Trim().Length > 0;
}

/// <summary>
/// 字体清单：仅三个界面必需字体（微软雅黑 / 楷体 / 华文彩云）。
/// 启动提取本地备用；系统缺失时按清单直链下载并用户级安装，装完自动重启。
/// </summary>
public static class FontCatalog
{
    /// <summary>外部下载源配置文件（JSON）：可覆盖直链。</summary>
    public static string SourcesFile => Path.Combine(Paths.ConfigDir, "font-sources.json");

    private static readonly List<FontItem> _items = new()
    {
        new FontItem("Microsoft YaHei", "msyh.ttc", "msyh.ttc",
            "Microsoft YaHei & Microsoft YaHei UI (TrueType)",
            "系统字体（Windows 自带，随系统授权使用）", "", true),
        new FontItem("楷体", "simkai.ttf", "simkai.ttf",
            "楷体 (TrueType)",
            "系统字体（Windows 自带，随系统授权使用）", "", true),
        new FontItem("华文彩云", "STCAIYUN.TTF", "STCAIYUN.TTF",
            "华文彩云 (TrueType)",
            "系统字体（Windows 自带，随系统授权使用）", "", true),
    };

    /// <summary>全部字体条目。</summary>
    public static IReadOnlyList<FontItem> Items => _items;

    /// <summary>界面必需字体条目。</summary>
    public static IEnumerable<FontItem> Required => _items.Where(i => i.Required);

    private static bool _sourcesLoaded;

    /// <summary>按族名查找条目，未收录返回 null。</summary>
    public static FontItem? Find(string family)
    {
        foreach (var i in _items)
            if (string.Equals(i.Family, family, StringComparison.OrdinalIgnoreCase)) return i;
        return null;
    }

    /// <summary>
    /// 读取 config\font-sources.json：同名族名覆盖下载直链。
    /// 文件不存在时生成带说明的模板；解析失败保留内置清单。
    /// </summary>
    public static void LoadSources()
    {
        if (_sourcesLoaded) return;
        _sourcesLoaded = true;
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            string path = SourcesFile;
            if (!File.Exists(path))
            {
                File.WriteAllText(path, Template(), new UTF8Encoding(false));
                return;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                string family = Str(el, "family");
                string url = Str(el, "url");
                if (family.Length == 0) continue;

                var existing = Find(family);
                if (existing is not null)
                {
                    if (url.Length > 0) existing.Url = url;
                }
            }
        }
        catch { /* 配置异常保留内置清单，不影响启动 */ }
    }

    private static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "").Trim()
            : "";

    /// <summary>生成下载源模板：列出内置条目，url 留空待填；_说明 字段不作为字体读取。</summary>
    private static string Template()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[");
        sb.AppendLine("  {\"_说明\": \"family 与播放器字体族名一致时覆盖其下载直链；url 留空表示暂不下载。\"},");
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            sb.AppendLine("  {");
            sb.AppendLine($"    \"family\": \"{it.Family}\",");
            sb.AppendLine($"    \"file\": \"{it.File}\",");
            sb.AppendLine($"    \"systemFile\": \"{it.SystemFile}\",");
            sb.AppendLine($"    \"regName\": \"{it.RegName}\",");
            sb.AppendLine($"    \"license\": \"{it.License}\",");
            sb.AppendLine($"    \"url\": \"{it.Url}\"");
            sb.AppendLine(i + 1 < _items.Count ? "  }," : "  }");
        }
        sb.AppendLine("]");
        return sb.ToString();
    }
}
