using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Player.Core.Win32;

/// <summary>
/// 开机启动管理：启动文件夹（Startup .lnk）/ 注册表（HKCU\...\Run）/ 任务计划程序（schtasks onlogon）。
/// 检测与关闭均按本程序名匹配清理三种方式的残留，切换方式时先清全部残留再创建，避免多份重复启动项。
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static string ExeName
    {
        get
        {
            try { return Path.GetFileNameWithoutExtension(Environment.ProcessPath!); }
            catch { return "Player"; }
        }
    }

    private static string StartupDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Start Menu\Programs\Startup");

    private static string ExeFullPath
    {
        get
        {
            try { return Environment.ProcessPath ?? Environment.GetCommandLineArgs()[0]; }
            catch { return ExeName + ".exe"; }
        }
    }

    /// <summary>是否已开机启动（启动文件夹 lnk / Run 注册表值 / 计划任务 任一存在且指向当前 exe 才视为已启用）。</summary>
    public static bool IsAutoStartOn()
    {
        try
        {
            string name = ExeName;
            if (string.IsNullOrEmpty(name)) return false;
            string self = ExeFullPath;

            // 1) 启动文件夹 lnk：存在且 TargetPath 指向当前 exe
            string lnk = Path.Combine(StartupDir, name + ".lnk");
            if (File.Exists(lnk))
            {
                string? target = ReadShortcutTarget(lnk);
                if (PathEquals(target, self)) return true;
            }

            // 2) 注册表 Run：存在且值指向当前 exe
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                if (key?.GetValue(name) is string v && v.Length > 0)
                {
                    if (PathEquals(ExtractExePath(v), self)) return true;
                }
            }

            // 3) 计划任务：存在且 Command 指向当前 exe
            string? taskCmd = ReadTaskCommand(name);
            if (taskCmd != null && PathEquals(taskCmd, self)) return true;

            return false;
        }
        catch { return false; }
    }

    /// <summary>规范化路径并比较（忽略大小写、斜杠、外层引号）。</summary>
    private static bool PathEquals(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        a = a.Trim().Trim('"');
        b = b.Trim().Trim('"');
        try { a = Path.GetFullPath(a); } catch { }
        try { b = Path.GetFullPath(b); } catch { }
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>从注册表 Run 值（"D:\a\b.exe" 或带参数）提取 exe 路径。</summary>
    private static string ExtractExePath(string regValue)
    {
        regValue = regValue.Trim();
        if (regValue.StartsWith("\""))
        {
            int idx = regValue.IndexOf('"', 1);
            if (idx > 0) return regValue.Substring(1, idx - 1);
        }
        int sp = regValue.IndexOf(' ');
        return sp > 0 ? regValue.Substring(0, sp) : regValue;
    }

    /// <summary>读取 lnk 的 TargetPath。</summary>
    private static string? ReadShortcutTarget(string lnkPath)
    {
        try
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell")!;
            object shell = Activator.CreateInstance(shellType)!;
            try
            {
                object? sc = shellType.InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                if (sc == null) return null;
                var t = sc.GetType();
                var target = t.InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string;
                Marshal.FinalReleaseComObject(sc);
                return target;
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch { return null; }
    }

    /// <summary>读取计划任务的执行命令（&lt;Command&gt; 字段）。</summary>
    private static string? ReadTaskCommand(string taskName)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe",
                $"/query /tn \"{taskName}\" /xml")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
            if (p == null) return null;
            string xml = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            if (p.ExitCode != 0) return null;
            var m = System.Text.RegularExpressions.Regex.Match(xml, @"<Command>([^<]+)</Command>");
            return m.Success ? m.Groups[1].Value : null;
        }
        catch { return null; }
    }

    /// <summary>启用开机启动（三方式之一；先清理全部残留再创建，防止方式切换后多份残留）。</summary>
    public static bool Enable(string method)
    {
        try
        {
            RemoveAll(); // 先清残留
            string name = ExeName;
            string exe = ExeFullPath;
            switch (method)
            {
                case "注册表":
                    using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        key?.SetValue(name, $"\"{exe}\"", RegistryValueKind.String);
                    }
                    return true;
                case "任务计划程序":
                    try
                    {
                        using var p = Process.Start(new ProcessStartInfo("schtasks.exe",
                            $"/create /tn \"{name}\" /tr \"\\\"{exe}\\\"\" /sc onlogon /f")
                        { CreateNoWindow = true, UseShellExecute = false });
                        p?.WaitForExit(5000);
                        return p != null && p.ExitCode == 0;
                    }
                    catch { return false; }
                default: // 启动文件夹
                    return CreateShortcut(Path.Combine(StartupDir, name + ".lnk"), exe, "");
            }
        }
        catch { return false; }
    }

    /// <summary>关闭开机启动：清理三方式全部残留。</summary>
    public static void Disable()
    {
        try { RemoveAll(); } catch { }
    }

    /// <summary>清理全部残留：Run 注册表值 / Startup lnk / 计划任务（按本程序名匹配）。</summary>
    private static void RemoveAll()
    {
        string name = ExeName;

        // 1) HKCU Run：删除本程序名对应的值
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key != null)
            {
                foreach (string val in key.GetValueNames())
                {
                    if (val.Contains(name, StringComparison.OrdinalIgnoreCase))
                        key.DeleteValue(val, throwOnMissingValue: false);
                }
            }
        }
        catch { }

        // 2) Startup 目录：删除本程序名.lnk
        try
        {
            if (Directory.Exists(StartupDir))
            {
                foreach (string f in Directory.GetFiles(StartupDir, "*.lnk"))
                {
                    string fn = Path.GetFileNameWithoutExtension(f);
                    if (fn.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
        }
        catch { }

        // 3) 计划任务：删除本程序名任务
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", $"/delete /tn \"{name}\" /f")
            { CreateNoWindow = true, UseShellExecute = false });
            p?.WaitForExit(5000);
        }
        catch { }
    }

    /// <summary>创建快捷方式（启动文件夹方式）。</summary>
    private static bool CreateShortcut(string lnkPath, string target, string args)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
            Type shellType = Type.GetTypeFromProgID("WScript.Shell")!;
            object shell = Activator.CreateInstance(shellType)!;
            try
            {
                object? shortcut = shellType.InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                if (shortcut == null) return false;
                shellType = shortcut.GetType();
                shellType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut,
                    new object[] { target });
                if (args.Length > 0)
                    shellType.InvokeMember("Arguments", System.Reflection.BindingFlags.SetProperty, null, shortcut,
                        new object[] { args });
                shellType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut,
                    new object[] { Path.GetDirectoryName(target) ?? "" });
                shellType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut,
                    new object[] { target + ",0" });
                shellType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
                Marshal.FinalReleaseComObject(shortcut);
                return File.Exists(lnkPath);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch { return false; }
    }
}
