using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Player.Core;
using Player.Core.Skin;
using Player.Views;

namespace Player;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // UI 线程（按钮点击/绑定/布局）未处理异常统一落盘，避免被 Avalonia 静默吞掉导致“点了没反应”且无日志。
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Core.AppLog.Error("UI 线程未处理异常", e.Exception);
                try
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(Core.Paths.BaseDir, "crash.log"),
                        $"{System.DateTime.Now:yyyy-MM-dd HH:mm:ss}{System.Environment.NewLine}{e.Exception}{System.Environment.NewLine}");
                }
                catch { }
                e.Handled = true;
            };

            // 字体注册早于任何窗体：只有 config\fonts 本地备用、系统未安装的字体走私有集合接入 FontManager
            Core.AvaloniaFonts.RegisterLocal();

            // 皮肤令牌注入应用资源；换肤后刷新同一字典，DynamicResource 自动跟随
            ThemePalette.ApplyToResources(this);
            SkinManager.Changed += _ => ThemePalette.ApplyToResources(this);

            // 跟随系统皮肤：系统亮/暗主题变体运行时切换时，按新变体重刷皮肤资源。
            ActualThemeVariantChanged += (_, _) =>
            {
                if (string.Equals(SkinManager.Current?.Id, "system", StringComparison.OrdinalIgnoreCase))
                    ThemePalette.ApplyToResources(this);
            };

            // 「自动播放歌曲」开关打开时才启用欢迎窗与启动音乐；关闭时直连主窗，不显示欢迎窗、不播音乐。
            bool welcomeEnabled = SettingsStore.Load().自动播放歌曲 == "是";

            if (welcomeEnabled)
            {
                // 改为「最后一个窗口关闭才退出」：欢迎窗作为临时置顶覆盖层，关闭后主窗仍驻留，
                // 避免默认 OnMainWindowClose 在欢迎窗关闭后误判退出。
                desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;

                // 先创建并显示欢迎窗口，再在编排流程中创建主窗；
                // 主窗就绪与启动音乐播完双条件汇合后，才关闭欢迎窗、显示主窗。
                var welcome = new WelcomeWindow();
                desktop.MainWindow = welcome;
                welcome.Show();

                _ = StartWithWelcome(desktop, welcome);
            }
            else
            {
                // 直连主窗：不构造欢迎窗、不播放欢迎音乐。
                desktop.MainWindow = new MainWindow();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// 启动编排：启动音乐 → 创建主窗 → 等待「主窗就绪 + 音乐播完」两者都完成 → 露出主窗、销毁欢迎窗。
    /// 音乐先完则继续等主窗；主窗先完则继续等音乐，不提前露出。
    /// </summary>
    private async Task StartWithWelcome(IClassicDesktopStyleApplicationLifetime desktop, WelcomeWindow welcome)
    {
        var mainReady = new TaskCompletionSource();
        Task musicTask = StartupSound.PlayAsync();

        MainWindow mainWindow;
        try
        {
            mainWindow = new MainWindow();
        }
        catch
        {
            welcome.CloseWelcome();
            throw;
        }
        mainReady.SetResult();

        // 汇合：主窗创建完成 且 启动音乐播放完毕；任一先完成都等待另一方
        await Task.WhenAll(mainReady.Task, musicTask);

        desktop.MainWindow = mainWindow;
        // 先把主窗显示出来并计入存活窗口集合，再关闭欢迎窗；
        // 否则 OnLastWindowClose 会在欢迎窗关闭瞬间判定无存活窗口而退出。
        mainWindow.Show();
        mainWindow.Activate();
        welcome.CloseWelcome();
    }
}
