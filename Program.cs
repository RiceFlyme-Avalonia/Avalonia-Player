using System.Diagnostics;
using System.Text;
using System.Threading;
using Avalonia;
using Player.Core;
using Player.Core.Skin;

namespace Player;

/// <summary>
/// Avalonia 桌面宿主入口：单实例互斥锁 → 字体就绪（提取/缺失下载安装/会话兜底）→
/// 皮肤初始化 → 进入 Avalonia 生命周期。播放器使用独立锁名，与软件工具箱互不影响。
/// </summary>
internal static class Program
{
    private static object? _instanceMutex;

    /// <summary>崩溃日志：未处理异常写 exe 旁 crash.log，便于绿色/PE 环境诊断。</summary>
    static Program()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { File.WriteAllText(Path.Combine(Paths.BaseDir, "crash.log"), e.ExceptionObject?.ToString() ?? "null"); }
            catch { }
        };
    }

    /// <summary>重启前释放单实例锁，否则新实例会被判重复运行而退出。</summary>
    internal static void ReleaseSingleInstance()
    {
        if (_instanceMutex is Mutex m)
        {
            try { m.ReleaseMutex(); } catch { }
            try { m.Dispose(); } catch { }
        }
        _instanceMutex = null;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        // 注册代码页编码提供程序，使本地标签 GBK(936) 兜底解码可用
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // 独立单实例锁（与工具箱 RiceFlyme_Toolbox_SingleInstance 区分）
        _instanceMutex = new Mutex(true, "RiceFlyme_Player_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            // 重复运行：带命令行参数（资源管理器右键菜单）时先经命名管道转发给首实例执行，
            // 再通过命名事件通知首实例把主窗口调出，最后结束第二实例。
            if (args.Length > 0) InstanceManager.SendCommand(args);
            InstanceManager.SignalExisting();
            return 0;
        }

        // 首实例：启动激活信号等待循环，供第二实例跨线程唤起主窗。
        InstanceManager.CreateSignal();

        // 字体就绪：提取本地备用 → 缺失字体下载并用户级安装 → 会话兜底。
        // 本轮有新安装字体时，释放互斥锁后重启程序，让系统字体全局生效。
        FontCatalog.LoadSources();
        int installed = FontExtractor.EnsureAndInstall(LogFont);
        if (installed > 0)
        {
            RestartAndExit();
            return 0;
        }

        var settings = SettingsStore.Load();
        SkinManager.Initialize(settings.皮肤方案);

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    /// <summary>字体下载/安装结果追加写入 config\fonts\download.log（UTF-8 无 BOM），便于排查。</summary>
    private static void LogFont(string message)
    {
        try
        {
            Directory.CreateDirectory(Paths.FontsDir);
            File.AppendAllText(
                Path.Combine(Paths.FontsDir, "download.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}",
                new UTF8Encoding(false));
        }
        catch { /* 日志失败不影响主流程 */ }
    }

    /// <summary>释放单实例锁后重启自身并退出当前进程（字体安装完成后调用）。</summary>
    private static void RestartAndExit()
    {
        try
        {
            ReleaseSingleInstance();
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
        }
        catch
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }); } catch { }
        }
        Environment.Exit(0);
    }
}
