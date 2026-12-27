using System.Net.Http;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Player.Core;

/// <summary>
/// 字体就绪处理，全部在主窗体创建、界面取用字体之前执行：
/// 1. 提取（<see cref="Extract"/>）：把系统字体目录中已在清单内的字体复制到 config\fonts 作为本地备用；
/// 2. 缺失安装（<see cref="EnsureAndInstall"/>）：系统与本地都缺失时，优先用本地备用文件、
///    否则按直链下载到 config\fonts，再用户级安装到当前用户字体目录并写入 HKCU 注册表，立即加载；
/// 3. 会话兜底（<see cref="LoadSession"/>）：本地有备用文件但尚未系统识别时，AddFontResourceW
///    仅对当前进程会话临时加载（不写系统，进程退出后释放）。
/// </summary>
public static class FontExtractor
{
    /// <summary>系统已安装字体清单所在注册表项。</summary>
    private const string FontRegKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int AddFontResourceW(string lpFileName);

    /// <summary>字体就绪状态。</summary>
    public enum FontState
    {
        SystemInstalled,   // 系统已安装（注册表或系统 Fonts 命中）
        LocalOnly,         // 系统未装，但 config\fonts 有备用文件（会话加载即可用）
        MissingWithUrl,    // 系统与本地都没有，已配置下载直链
        MissingNoUrl       // 系统与本地都没有，且尚未配置下载直链
    }

    /// <summary>
    /// 启动统一入口：提取本地备用 → 缺失字体下载并用户级安装 → 会话兜底加载。
    /// 返回本轮实际新安装到当前用户字体目录的字体个数（大于 0 时调用方应重启程序使字体全局生效）。
    /// </summary>
    public static int EnsureAndInstall(Action<string>? log = null)
    {
        Extract();

        int installed = 0;
        foreach (var item in FontCatalog.Required)
        {
            try
            {
                if (IsReady(item)) continue;

                string localPath = Path.Combine(Paths.FontsDir, item.File);
                // 本地备用文件缺失且有直链：先下载到 config\fonts，GDI 校验通过再改名
                if (!File.Exists(localPath) && item.HasUrl)
                {
                    if (!DownloadItem(item, log)) continue;
                }
                if (!File.Exists(localPath))
                {
                    log?.Invoke($"缺少字体且无可用备用/直链：{item.Family}");
                    continue;
                }

                if (InstallUser(item, localPath))
                {
                    installed++;
                    log?.Invoke($"已安装字体：{item.Family}");
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"字体处理异常 {item.Family}：{ex.GetType().Name}");
            }
        }

        LoadSession();
        return installed;
    }

    /// <summary>从当前系统字体目录复制清单内字体到 config\fonts；返回成功复制的文件数。</summary>
    public static int Extract()
    {
        int ok = 0;
        try
        {
            Directory.CreateDirectory(Paths.FontsDir);
            foreach (var t in FontCatalog.Items)
            {
                try
                {
                    string? src = null;
                    foreach (var dir in SystemFontDirs())
                    {
                        var candidate = Path.Combine(dir, t.SystemFile);
                        if (File.Exists(candidate)) { src = candidate; break; }
                    }
                    if (src is null) continue;
                    File.Copy(src, Path.Combine(Paths.FontsDir, t.File), overwrite: true);
                    ok++;
                }
                catch { /* 单个字体失败不影响其余 */ }
            }
        }
        catch { }
        return ok;
    }

    /// <summary>
    /// 用户级安装：复制到 %LOCALAPPDATA%\Microsoft\Windows\Fonts，写 HKCU 字体注册表并立即加载。
    /// 不需要管理员权限，仅对当前用户生效；成功返回 true。
    /// </summary>
    private static bool InstallUser(FontItem item, string localPath)
    {
        try
        {
            string userFonts = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Fonts");
            Directory.CreateDirectory(userFonts);
            string target = Path.Combine(userFonts, item.SystemFile);
            File.Copy(localPath, target, overwrite: true);

            using var key = Registry.CurrentUser.OpenSubKey(FontRegKey, writable: true);
            key?.SetValue(item.RegName, item.SystemFile, RegistryValueKind.String);

            AddFontResourceW(target);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// 会话级兜底：系统注册表与字体目录均未识别某字体、但本地有备用文件时，
    /// AddFontResourceW 仅对当前进程会话临时加载；返回会话加载个数。
    /// </summary>
    public static int LoadSession()
    {
        int loaded = 0;
        try
        {
            foreach (var t in FontCatalog.Items)
            {
                try
                {
                    string localPath = Path.Combine(Paths.FontsDir, t.File);
                    if (!File.Exists(localPath)) continue;
                    bool systemHas = false;
                    foreach (var dir in SystemFontDirs())
                        if (File.Exists(Path.Combine(dir, t.SystemFile))) { systemHas = true; break; }
                    if (systemHas) continue;
                    if (RegInstalled(Registry.LocalMachine, t) || RegInstalled(Registry.CurrentUser, t)) continue;
                    if (AddFontResourceW(localPath) > 0) loaded++;
                }
                catch { /* 单个字体失败不影响其余 */ }
            }
        }
        catch { }
        return loaded;
    }

    // ==================== 缺失检测与下载 ====================

    /// <summary>系统字体目录：系统级 WINDIR\Fonts 与当前用户级 %LOCALAPPDATA%\Microsoft\Windows\Fonts。</summary>
    private static IEnumerable<string> SystemFontDirs()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
    }

    /// <summary>在指定注册表根（HKLM/HKCU）字体项中判定是否已登记：先按登记名精确匹配，再按族名前缀兼容带字重后缀的登记名。</summary>
    private static bool RegInstalled(RegistryKey root, FontItem item)
    {
        try
        {
            using var key = root.OpenSubKey(FontRegKey, writable: false);
            if (key is null) return false;
            foreach (var name in key.GetValueNames())
            {
                if (string.Equals(name, item.RegName, StringComparison.OrdinalIgnoreCase)) return true;
                if (!string.IsNullOrEmpty(item.Family) &&
                    name.StartsWith(item.Family, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>判定某字体当前就绪状态。</summary>
    public static FontState StateOf(FontItem item)
    {
        try
        {
            foreach (var dir in SystemFontDirs())
                if (File.Exists(Path.Combine(dir, item.SystemFile))) return FontState.SystemInstalled;
            if (RegInstalled(Registry.LocalMachine, item) || RegInstalled(Registry.CurrentUser, item))
                return FontState.SystemInstalled;
            if (File.Exists(Path.Combine(Paths.FontsDir, item.File))) return FontState.LocalOnly;
            return item.HasUrl ? FontState.MissingWithUrl : FontState.MissingNoUrl;
        }
        catch
        {
            return item.HasUrl ? FontState.MissingWithUrl : FontState.MissingNoUrl;
        }
    }

    /// <summary>某字体是否已就绪：系统已安装（注册表或 Fonts 目录命中）或本地 config\fonts 已有备用文件。</summary>
    public static bool IsReady(FontItem item)
    {
        var st = StateOf(item);
        return st == FontState.SystemInstalled || st == FontState.LocalOnly;
    }

    /// <summary>
    /// 下载单个字体条目到 config\fonts：先写 .part 临时文件，用字体头魔数校验后再改名，
    /// 避免错误页或压缩包混进字体目录。成功返回 true；未配置直链或失败返回 false。
    /// </summary>
    public static bool DownloadItem(FontItem item, Action<string>? log = null)
    {
        if (!item.HasUrl)
        {
            log?.Invoke($"未配置下载直链，跳过：{item.Family}");
            return false;
        }

        Directory.CreateDirectory(Paths.FontsDir);
        string target = Path.Combine(Paths.FontsDir, item.File);
        string temp = target + ".part";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Player/1.0");
            using var resp = http.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode)
            {
                log?.Invoke($"下载失败 {item.Family}：HTTP {(int)resp.StatusCode}");
                return false;
            }
            using (var src = resp.Content.ReadAsStream())
            using (var dst = File.Create(temp))
                src.CopyTo(dst);

            if (!IsValidFontFile(temp))
            {
                log?.Invoke($"下载内容不是有效字体，已丢弃：{item.Family}");
                TryDelete(temp);
                return false;
            }
            File.Move(temp, target, overwrite: true);
            log?.Invoke($"已下载字体：{item.Family}");
            return true;
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            log?.Invoke($"下载异常 {item.Family}：{ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>校验下载文件是否为可加载字体（TrueType / OpenType / TrueType Collection 头魔数）。</summary>
    private static bool IsValidFontFile(string path)
    {
        try
        {
            byte[] head = new byte[4];
            using var fs = File.OpenRead(path);
            int read = fs.Read(head, 0, 4);
            if (read < 4) return false;

            uint tag = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
            if (tag == 0x74746366u || tag == 0x4F54544Fu || tag == 0x00010000u) return true;

            string ascii = System.Text.Encoding.ASCII.GetString(head);
            return ascii is "ttcf" or "OTTO";
        }
        catch { return false; }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
