using System.Runtime.InteropServices;
using Microsoft.Win32;
using Player.Core.Local;
using Player.Core.Playlist;

namespace Player.Core.Shell;

/// <summary>
/// 资源管理器经典右键级联菜单（写入 HKCU，免管理员、绿色、可随时注销）：
/// 顶层名称 ▸ 播放 / 添加到本地歌曲 / 各歌单（可配置显隐与顺序）/ 新建歌单…。
/// 歌单增删、设置变更或程序启动时调用 <see cref="Sync"/> 幂等重建；
/// <see cref="SetEnabled"/> 开关注册/注销。
/// <para>
/// 结构严格对齐本机系统自带、确定可用的级联菜单
/// （HKLM\SOFTWARE\Classes\*\shell\UpdateEncryptionSettingsWork）：
/// 父动词键上把 <c>ExtendedSubCommandsKey</c> 注册为一个 <b>REG_SZ 字符串值</b>，
/// 数据是相对 HKEY_CLASSES_ROOT 的“命令集键”路径（此处即父键自身）；
/// 子命令放在该命令集键的 <c>Shell\&lt;命令&gt;</c> 子键下。
/// 注意它不是同名子键——若建成子键，Explorer 找不到该字符串值，会把父项当成
/// 无命令的普通动词，表现为“有父项但没有右箭头、无法展开”（v1.0.11 的教训）。
/// 旧版 SubCommands + 全局 CommandStore 方案（命令仓库官方仅示范注册在 HKLM，
/// HKCU 命令可能不被 Explorer 解析，表现为有箭头但子菜单为空）已废弃，仅保留清理。
/// </para>
/// 说明：这是传统注册表级联菜单；Win10 直接显示，Win11 收在“显示更多选项”（Shift+F10）。
/// 旧版“全局经典完整菜单（屏蔽 CLSID）”开关已移除，启动时会清理其 CLSID 屏蔽项。
/// 原生 Win11 顶层新菜单需 COM IExplorerCommand + 稀疏包身份，当前绿色单文件方案不引入 COM 注册。
/// </summary>
public static class ShellContextMenu
{
    private const string TopVerb = "PlayerShell";

    /// <summary>新命令名前缀（不含点号，避免个别资源管理器把点号误当命名空间分隔）。</summary>
    private const string CmdPrefix = "PlayerMenu";

    /// <summary>v1.0.8 旧版命令名前缀（含点号），重建时一并清理。</summary>
    private const string LegacyCmdPrefix = "PlayerShell.";

    /// <summary>旧版 SubCommands 方案使用的全局命令仓库（仅用于清理 v1.0.8/1.0.9 残留）。</summary>
    private const string CommandStore =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\CommandStore\shell";

    /// <summary>HKCU 下 SystemFileAssociations 的完整相对路径（Registry.CurrentUser 基准）。</summary>
    private const string ClassesRoot = @"Software\Classes\SystemFileAssociations";

    /// <summary>SystemFileAssociations 在 HKEY_CLASSES_ROOT 下的相对根（ExtendedSubCommandsKey 值以 HKCR 为基准）。</summary>
    private const string HkcrRelativeRoot = "SystemFileAssociations";

    /// <summary>级联引用值名（同时用于清理 v1.0.11 误建的同名子键）。</summary>
    private const string ExtContainer = "ExtendedSubCommandsKey";

    /// <summary>子命令容器键名（与系统范例一致，大写 Shell；注册表键名不区分大小写）。</summary>
    private const string SubShellKey = "Shell";

    private static readonly object _lock = new();

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const int SHCNF_IDLIST = 0x0000;

    /// <summary>当前 exe 完整路径（单文件发布后即 Player.exe）。</summary>
    public static string ExePath => Environment.ProcessPath ?? "";

    /// <summary>是否已注册（以 .mp3 顶层动词是否存在为准）。</summary>
    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ClassesRoot + @"\.mp3\shell\" + TopVerb);
            return key is not null;
        }
        catch { return false; }
    }

    /// <summary>开启=按当前设置重建注册；关闭=彻底注销。settings 为空时从磁盘读取。</summary>
    public static void SetEnabled(bool enabled, PlayerSettings? settings = null)
    {
        lock (_lock)
        {
            if (enabled) Sync(settings);
            else Unregister();
        }
    }

    /// <summary>按当前设置与歌单重建菜单（幂等；先清旧命令，避免已删歌单/旧命名残留）。</summary>
    public static void Sync(PlayerSettings? settings = null)
    {
        lock (_lock)
        {
            try
            {
                // 清理旧版全局 CommandStore 命令（v1.0.8/1.0.9 残留）；新方案不再写入该位置。
                UnregisterCommands();
                settings ??= SettingsStore.Load();

                string exe = ExePath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    NotifyShell();
                    return;
                }

                // 总开关关闭：移除顶层动词后返回（命令已在上面清空）
                if (settings.资源管理器菜单 != "是")
                {
                    DeleteTopVerbs();
                    NotifyShell();
                    return;
                }

                // 按最终显示顺序收集子命令；Suffix 仅作内部键名，菜单文字取 Display。
                var items = new List<(string Suffix, string Display, string Template)>();

                if (settings.右键显示播放 != "否")
                {
                    items.Add(("Play", "播放", $"\"{exe}\" --play \"%1\""));
                }

                if (settings.右键显示本地 != "否")
                {
                    items.Add(("AddLocal", "添加到本地歌曲", $"\"{exe}\" --add-local \"%1\""));
                }

                if (settings.右键显示歌单 != "否")
                {
                    var hidden = ParseIdSet(settings.右键隐藏歌单);
                    foreach (var pl in OrderedPlaylists(settings))
                    {
                        if (hidden.Contains(pl.Id)) continue;
                        string suffix = "Pl" + SanitizeId(pl.Id);
                        items.Add((suffix, $"添加到{pl.Name}歌单",
                            $"\"{exe}\" --add-playlist \"{pl.Id}\" \"%1\""));
                    }
                }

                if (settings.右键显示新建歌单 != "否")
                {
                    items.Add(("NewPlaylist", "＋ 新建歌单…", $"\"{exe}\" --new-playlist \"%1\""));
                }

                // 没有任何子项时不注册空级联，避免出现点不开的父项
                if (items.Count == 0)
                {
                    DeleteTopVerbs();
                    NotifyShell();
                    return;
                }

                string topName = string.IsNullOrWhiteSpace(settings.右键菜单名称)
                    ? "媒体播放器"
                    : settings.右键菜单名称.Trim();

                // 每种受支持音频扩展名挂同一个级联动词。
                foreach (var ext in LocalLibrary.SupportedExtensions)
                {
                    // 相对 HKEY_CLASSES_ROOT 的父键路径，同时用作 ExtendedSubCommandsKey 字符串值。
                    string relParent = HkcrRelativeRoot + @"\" + ext + @"\shell\" + TopVerb;
                    string hkcuPath = @"Software\Classes\" + relParent;

                    using var key = Registry.CurrentUser.CreateSubKey(hkcuPath, writable: true);
                    if (key is null) continue;

                    // 父键默认值必须为空（级联父项自身没有 command）；
                    // 清理旧版 SubCommands 值（CommandStore 机制）与 v1.0.11 误建的同名子键。
                    key.DeleteValue("", false);
                    key.DeleteValue("SubCommands", false);
                    try { key.DeleteSubKeyTree(ExtContainer, false); } catch { }
                    // 子命令容器整棵重建，保证已删歌单/旧顺序不残留。
                    try { key.DeleteSubKeyTree(SubShellKey, false); } catch { }

                    key.SetValue("MUIVerb", topName.Replace("&", "&&"));
                    key.SetValue("Icon", $"\"{exe}\",0");
                    // 与系统级联父键一致：多选时把全部选中文件作为一组参数传给同一个进程。
                    key.SetValue("MultiSelectModel", "Player");

                    // 关键：ExtendedSubCommandsKey 是 REG_SZ 值（不是子键），
                    // 指向“包含 Shell 子键的命令集键”；这里命令集键就是父键自身。
                    key.SetValue(ExtContainer, relParent, RegistryValueKind.String);

                    using var shell = key.CreateSubKey(SubShellKey, writable: true);
                    for (int i = 0; i < items.Count; i++)
                    {
                        var it = items[i];
                        // 三位序号前缀：无论 shell 按子键名排序还是按创建顺序枚举，
                        // 都能保证“播放 → 添加到本地 → 各歌单 → 新建歌单”的期望次序。
                        string cmdName = $"{i + 1:D3}_{it.Suffix}";
                        using var cmd = shell.CreateSubKey(cmdName, writable: true);
                        if (cmd is null) continue;

                        // 菜单文本里的 & 会被资源管理器当作助记符，统一转义为 &&。
                        string menuText = it.Display.Replace("&", "&&");
                        cmd.SetValue("MUIVerb", menuText);
                        cmd.SetValue("", menuText);
                        cmd.SetValue("MultiSelectModel", "Player");
                        try { cmd.SetValue("Icon", $"\"{exe}\",0"); } catch { }

                        using var command = cmd.CreateSubKey("command", writable: true);
                        command?.SetValue("", it.Template);
                    }
                }

                NotifyShell();
            }
            catch (Exception ex)
            {
                AppLog.Warn("注册资源管理器右键菜单失败", ex);
            }
        }
    }

    /// <summary>注销全部顶层动词与旧版 CommandStore 子命令。</summary>
    public static void Unregister()
    {
        lock (_lock)
        {
            try
            {
                DeleteTopVerbs();
                UnregisterCommands();
                NotifyShell();
            }
            catch (Exception ex)
            {
                AppLog.Warn("注销资源管理器右键菜单失败", ex);
            }
        }
    }

    /// <summary>删除各扩展名 shell 下的顶层级联动词键（含 Shell 子命令与旧版内联容器整棵子树）。</summary>
    private static void DeleteTopVerbs()
    {
        foreach (var ext in LocalLibrary.SupportedExtensions)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(
                    ClassesRoot + @"\" + ext + @"\shell\" + TopVerb, false);
            }
            catch { }
        }
    }

    /// <summary>清理旧版 CommandStore 下本程序的全部子命令（新前缀与旧点号前缀）。</summary>
    private static void UnregisterCommands()
    {
        try
        {
            using var store = Registry.CurrentUser.OpenSubKey(CommandStore, writable: true);
            if (store is null) return;
            foreach (var name in store.GetSubKeyNames())
            {
                if (name.StartsWith(CmdPrefix, StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(LegacyCmdPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    try { store.DeleteSubKeyTree(name, false); } catch { }
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// 按设置中的“右键歌单顺序”排列歌单：顺序表内的按其位置，
    /// 未列出的新歌单按创建时间追加到末尾（保证新歌单默认出现在最后）。
    /// </summary>
    public static List<PlaylistItem> OrderedPlaylists(PlayerSettings settings)
    {
        var order = ParseIdList(settings.右键歌单顺序);
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < order.Count; i++)
            rank[order[i]] = i;

        return PlaylistManager.All
            .OrderBy(p => rank.TryGetValue(p.Id, out var r) ? r : int.MaxValue)
            .ThenBy(p => p.CreatedAt)
            .ToList();
    }

    /// <summary>解析 | 分隔的 Id 列表（去空、去重、保序）。</summary>
    public static List<string> ParseIdList(string? raw) =>
        (raw ?? "")
        .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>解析 | 分隔的 Id 集合（忽略大小写）。</summary>
    public static HashSet<string> ParseIdSet(string? raw) =>
        new(ParseIdList(raw), StringComparer.OrdinalIgnoreCase);

    /// <summary>通知资源管理器文件关联/动词已变化，立即刷新右键菜单（不必重启 explorer）。</summary>
    private static void NotifyShell()
    {
        try { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero); }
        catch { }
    }

    private static string SanitizeId(string id)
    {
        if (string.IsNullOrEmpty(id)) return "x";
        foreach (var c in Path.GetInvalidFileNameChars())
            id = id.Replace(c, '_');
        return id.Length > 48 ? id[..48] : id;
    }
}
