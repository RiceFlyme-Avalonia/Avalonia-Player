using System.Diagnostics;
using Microsoft.Win32;

namespace Player.Core.Shell;

/// <summary>
/// Win11 经典完整右键菜单开关（per-user，HKCU 免管理员、可随时还原）。
/// <para>
/// Win11 新版紧凑菜单只显示通过 IExplorerCommand / MSIX 稀疏包注册的扩展；
/// 传统注册表静态动词（含 <c>SubCommands</c> 级联）会被收进“显示更多选项”。
/// 屏蔽新版菜单对应的 COM 类后，资源管理器回退到 Windows 经典完整菜单。
/// </para>
/// <para>
/// 26H2（Build 26300 起）仅屏蔽旧 CLSID <c>{86ca1aa0-…}</c> 已失效，
/// 必须同时屏蔽新增的 <c>{51668040-5e31-4023-bbe3-149163bd80f1}</c>，
/// 并重启资源管理器才能生效。
/// </para>
/// </summary>
public static class ClassicContextMenu
{
    private const string ClsidOld = "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    private const string Clsid26H2 = "{51668040-5e31-4023-bbe3-149163bd80f1}";
    private const string ClsidRoot = @"Software\Classes\CLSID";

    /// <summary>26H2 起始内部版本号（该版本起需要额外屏蔽新 CLSID）。</summary>
    private const int Build26H2 = 26300;

    /// <summary>是否为 Windows 11（Build 22000 及以上）。Win10 本就是经典菜单，无需开关。</summary>
    public static bool IsWindows11 => GetBuild() >= 22000;

    /// <summary>读取当前系统内部版本号（优先注册表，避免未声明兼容性时 Environment.OSVersion 谎报 6.2）。</summary>
    public static int GetBuild()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("CurrentBuild") is string raw &&
                int.TryParse(raw, out int build))
            {
                return build;
            }
        }
        catch { /* 忽略，回退 Environment */ }

        return Environment.OSVersion.Version.Build;
    }

    /// <summary>
    /// 经典完整菜单是否已启用。Win10 恒为 true；Win11 要求旧 CLSID 已置空，
    /// 26H2 及以上还要求新 CLSID 已置空。
    /// </summary>
    public static bool IsEnabled()
    {
        if (!IsWindows11) return true;
        if (!IsBlankInprocServer32(ClsidOld)) return false;
        if (GetBuild() >= Build26H2 && !IsBlankInprocServer32(Clsid26H2)) return false;
        return true;
    }

    /// <summary>启用经典完整菜单：写入所需 CLSID 的空 InprocServer32 默认值。</summary>
    public static void Enable()
    {
        WriteBlankInprocServer32(ClsidOld);
        if (GetBuild() >= Build26H2)
            WriteBlankInprocServer32(Clsid26H2);
    }

    /// <summary>关闭经典菜单、恢复 Win11 默认紧凑菜单：删除两个 per-user CLSID 屏蔽项。</summary>
    public static void Disable()
    {
        DeleteClsidTree(ClsidOld);
        DeleteClsidTree(Clsid26H2);
    }

    /// <summary>
    /// 重启资源管理器使菜单样式立即生效。会关闭已打开的文件夹窗口并让任务栏短暂闪烁，
    /// 不影响其他应用程序与文件；调用方应先征得用户同意。
    /// </summary>
    public static void RestartExplorer()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                try { p.Kill(); } catch { /* 进程可能已退出 */ }
                p.Dispose();
            }
        }
        catch { /* 忽略 */ }

        Thread.Sleep(700);

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        catch { /* 外壳通常会自动重启；手动启动失败也不影响注册表已写入 */ }
    }

    private static bool IsBlankInprocServer32(string clsid)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                $@"{ClsidRoot}\{clsid}\InprocServer32");
            if (key is null) return false;
            return key.GetValue("") is string value && value.Length == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteBlankInprocServer32(string clsid)
    {
        using var key = Registry.CurrentUser.CreateSubKey(
            $@"{ClsidRoot}\{clsid}\InprocServer32", writable: true);
        key?.SetValue("", string.Empty);
    }

    private static void DeleteClsidTree(string clsid)
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree($@"{ClsidRoot}\{clsid}", throwOnMissingSubKey: false);
        }
        catch { /* 不存在或无权限时忽略 */ }
    }
}
