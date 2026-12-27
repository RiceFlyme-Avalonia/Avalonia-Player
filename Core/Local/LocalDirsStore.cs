using System.Text;
using System.Text.Json;

namespace Player.Core.Local;

/// <summary>
/// 本地歌曲自动扫描目录持久化（config\local-dirs.json，UTF-8 无 BOM）。
/// 扫描文件夹由本地歌曲页“自动扫描文件夹”弹窗维护，不再写入设置模型；
/// 首次加载时从旧版 settings.json 残留的“本地目录”键迁移一次，迁移后清除旧键。
/// </summary>
public static class LocalDirsStore
{
    private static string FilePath => Path.Combine(Paths.ConfigDir, "local-dirs.json");

    /// <summary>读取扫描目录清单（去重、忽略大小写）；文件不存在/损坏返回空列表。</summary>
    public static List<string> Load()
    {
        var list = new List<string>();
        if (File.Exists(FilePath))
        {
            try
            {
                list = JsonSerializer.Deserialize(File.ReadAllText(FilePath, Encoding.UTF8),
                           AppJsonContext.Relaxed.ListString)
                       ?? new List<string>();
            }
            catch (Exception ex)
            {
                AppLog.Warn("本地扫描目录读取失败", ex);
                list = new List<string>();
            }
        }

        // 旧版迁移：独立目录文件为空时，读取 settings.json 残留的“本地目录”（| 分隔）
        if (list.Count == 0)
        {
            var settings = SettingsStore.Load();
            if (settings.Extra.TryGetValue("本地目录", out var old) &&
                !string.IsNullOrWhiteSpace(old))
            {
                list = old.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .ToList();
                if (list.Count > 0)
                {
                    settings.Extra.Remove("本地目录");
                    SettingsStore.Save(settings);
                    Save(list);
                }
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>写回扫描目录清单。</summary>
    public static void Save(List<string> dirs)
    {
        try
        {
            Directory.CreateDirectory(Paths.ConfigDir);
            string json = JsonSerializer.Serialize(dirs, AppJsonContext.Relaxed.ListString);
            File.WriteAllText(FilePath, json, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            AppLog.Warn("本地扫描目录保存失败", ex);
        }
    }
}
