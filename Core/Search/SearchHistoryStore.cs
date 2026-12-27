using System.Text;
using System.Text.Json;

namespace Player.Core.Search;

/// <summary>
/// 搜索记录持久化（config\search-history.json，UTF-8 无 BOM）：保存在线搜索关键词，
/// 最新在前、自动去重并限制条数。重启后在线搜索页可展示历史并点击即搜。
/// 文件损坏时回退空列表，不影响搜索功能。
/// </summary>
public static class SearchHistoryStore
{
    /// <summary>最多保留的搜索记录条数。</summary>
    public const int MaxCount = 20;

    private static string FilePath => Path.Combine(Paths.ConfigDir, "search-history.json");

    /// <summary>读取全部搜索记录（最新在前）；文件不存在/损坏返回空列表。</summary>
    public static List<string> Load()
    {
        if (!File.Exists(FilePath)) return new List<string>();
        try
        {
            // 用源生成类型信息，裁剪版不依赖反射序列化
            return JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppJsonContext.Relaxed.ListString)
                   ?? new List<string>();
        }
        catch (Exception ex)
        {
            AppLog.Warn("搜索记录读取失败", ex);
            return new List<string>();
        }
    }

    /// <summary>新增一条记录：去重后置顶，截断到最大条数并保存。空关键词忽略。</summary>
    public static List<string> Add(string keyword)
    {
        keyword = keyword?.Trim() ?? "";
        var list = Load();
        if (keyword.Length == 0) return list;

        // 移除已存在的同名项（忽略大小写），再置顶
        list.RemoveAll(k => string.Equals(k, keyword, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, keyword);
        if (list.Count > MaxCount) list.RemoveRange(MaxCount, list.Count - MaxCount);
        Save(list);
        return list;
    }

    /// <summary>清空全部搜索记录。</summary>
    public static void Clear() => Save(new List<string>());

    /// <summary>写回记录列表。</summary>
    public static void Save(List<string> list)
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            string json = JsonSerializer.Serialize(list, AppJsonContext.Relaxed.ListString);
            File.WriteAllText(FilePath, json, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("搜索记录保存失败", ex);
        }
    }
}
