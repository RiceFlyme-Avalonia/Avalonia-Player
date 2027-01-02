using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Player.Core;
using Player.Core.Download;
using Player.Core.Models;
using Player.Core.NetEase;
using Player.Core.Player;
using Player.Core.Playlist;
using Player.Core.Shell;
using Player.Core.Skin;
using Player.Core.Win32;

namespace Player.Views;

public sealed partial class MainWindow : Window
{
    private readonly PlayerSettings _settings;
    private readonly OnlinePage _onlinePage;
    private readonly LocalPage _localPage;
    private readonly NowPlayingPage _playingPage;
    private readonly PlaylistPage _playlistPage;
    private readonly DownloadPage _downloadPage;
    private readonly VideoPage _videoPage;
    private SettingsPage _settingsPage = null!;

    private string _mode = "online";   // online | local | playing | download
    private string _page = "online";   // online | local | playing | download | 设置
    private string _lastPage = "online";

    /// <summary>各页面各自记忆的搜索/筛选词，避免一页筛选词串到其他页面。</summary>
    private readonly Dictionary<string, string> _filterText = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>程序化恢复搜索框文本时抑制 TextChanged 重复套用筛选。</summary>
    private bool _suppressFilter;

    // ---------- 托盘 / 关闭行为 ----------
    private NativeTrayIcon? _nativeTray;
    private TrayControlPopup? _trayPopup;
    private bool _quitting;

    // ---------- 独立视频窗 / 音视频互斥 ----------
    private VideoWindow? _videoWindow;

    // ---------- 桌面歌词悬浮窗 ----------
    private DesktopLyricWindow? _lyricWindow;

    // ---------- 定时退出/关机 ----------
    private SleepTimerService? _sleepTimer;

    public MainWindow()
    {
        InitializeComponent();

        _settings = SettingsStore.Load();
        ApplyTitle(_settings.标题);
        Icon = LoadWindowIcon();

        // 玻璃材质：窗口级亚克力/模糊降级链；换肤后实时跟随
        ApplyGlassTransparency();
        SkinManager.Changed += _ => Dispatcher.UIThread.Post(() =>
        {
            ApplyGlassTransparency();
            ApplyTitleBar();
            ApplyWin7Aero();
        });

        // 三个模式页面单例
        _onlinePage = new OnlinePage();
        _onlinePage.PlaybackStarted += () =>
        {
            if (SettingsStore.Load().自动进播放页 == "是") SwitchMode("playing");
        };
        _onlinePage.SearchRequested = OnMenuSearch;
        // 音源标签切换后刷新顶部“共 N 首”计数
        _onlinePage.CountChanged += UpdateCount;

        _localPage = new LocalPage();
        _localPage.PlaybackStarted += () =>
        {
            if (SettingsStore.Load().自动进播放页 == "是") SwitchMode("playing");
        };
        _localPage.SearchRequested = OnMenuSearch;
        // 主动“自动扫描”前由本地页请求清空全局搜索框：同步清掉本页筛选词与输入框，避免旧关键词把新结果滤空。
        _localPage.ClearSearchRequested += () =>
        {
            _filterText["local"] = "";
            _suppressFilter = true;
            SearchBox.Text = "";
            _suppressFilter = false;
        };

        _playingPage = new NowPlayingPage();
        _playingPage.SearchRequested = OnMenuSearch;
        _playingPage.OpenSettingsRequested += () => OpenSettings("timer");
        _playingPage.ToggleLyricRequested += ToggleLyricFromPage;

        _playlistPage = new PlaylistPage();
        _playlistPage.PlaybackStarted += () =>
        {
            if (SettingsStore.Load().自动进播放页 == "是") SwitchMode("playing");
        };

        _downloadPage = new DownloadPage();
        _downloadPage.Changed += () => Dispatcher.UIThread.Post(UpdateCount);

        _videoPage = new VideoPage();
        _videoPage.PlayRequested += OnVideoPlayRequested;

        _settingsPage = new SettingsPage(_settings);
        _settingsPage.BackRequested += () => SwitchMode(_lastPage);
        _settingsPage.SettingsSaved += OnSettingsSaved;

        // 托盘图标与菜单；第二实例激活信号 → UI 线程唤起主窗
        SetupTray();
        InstanceManager.ActivationRequested += () => Dispatcher.UIThread.Post(ShowMain);

        // 资源管理器右键菜单：第二实例经命名管道转发的命令 → 切 UI 线程执行并唤起窗口
        InstanceManager.CommandReceived += args => Dispatcher.UIThread.Post(() =>
        {
            ShowMain();
            DispatchExternalCommand(args);
        });
        // 窗口订阅前（欢迎窗/启动早期）已到达的命令，订阅后补发一次
        var pendingCommand = InstanceManager.TakePendingCommand();
        if (pendingCommand is { Length: > 0 })
            Dispatcher.UIThread.Post(() => { ShowMain(); DispatchExternalCommand(pendingCommand); });

        // 旧版“Win11 经典完整菜单”会全局屏蔽 Win11 新菜单 CLSID；该设置项已移除，
        // 启动时一次性清理屏蔽项，恢复系统默认菜单样式（传统级联在 Win11“显示更多选项”、Win10 直接显示）。
        try { ClassicContextMenu.Disable(); } catch { /* 清理失败不影响启动 */ }

        // 按设置同步资源管理器右键菜单：开启则注册/幂等刷新，关闭则彻底注销，
        // 避免“开关显示关、旧菜单仍残留”；歌单增删改后同样幂等同步（Sync 内部按总开关决定注册或清理）。
        ShellContextMenu.SetEnabled(_settings.资源管理器菜单 == "是", _settings);
        PlaylistManager.Changed += () => ShellContextMenu.Sync();

        // 程序未运行时由右键菜单首次启动：主窗打开后处理一次自身命令行参数
        Opened += OnFirstOpenedHandleArgs;

        // 主窗空白处右键：唤出与托盘单击一致的控制弹窗（命中列表项/按钮/输入框时不拦截，保留其自身右键菜单）
        AddHandler(InputElement.PointerReleasedEvent, OnWindowRightClick, RoutingStrategies.Bubble, true);

        // 模式切换
        BtnModeOnline.Click += (_, _) => SwitchMode("online");
        BtnModeLocal.Click += (_, _) => SwitchMode("local");
        BtnModePlaying.Click += (_, _) => SwitchMode("playing");
        BtnModeVideo.Click += (_, _) => SwitchMode("video");
        BtnModePlaylist.Click += (_, _) => SwitchMode("playlist");
        BtnModeDownload.Click += (_, _) => SwitchMode("download");
        BtnSettings.Click += (_, _) =>
        {
            if (_page == "设置") SwitchMode(_lastPage == "设置" ? "online" : _lastPage);
            else { _lastPage = _page; SwitchPage("设置"); }
        };
        BtnExit.Click += (_, _) => QuitApp();

        // 自绘窗口按钮：经典右上组 + Mac 左上交通灯；关闭走 Closing 拦截（默认隐藏到托盘）
        BtnMin.Click += (_, _) => WindowState = WindowState.Minimized;
        BtnMax.Click += (_, _) => ToggleMaximize();
        BtnClose.Click += (_, _) => Close();
        TrafficMin.Click += (_, _) => WindowState = WindowState.Minimized;
        TrafficMax.Click += (_, _) => ToggleMaximize();
        TrafficClose.Click += (_, _) => Close();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty) UpdateMaxIcon();
        };

        // 隐藏原生标题栏后，应用内工具行承担拖拽移动；命中按钮/输入框时不拦截拖拽
        TitleBarRow.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual v &&
                (v.FindAncestorOfType<Button>() is not null ||
                 v.FindAncestorOfType<TextBox>() is not null)) return;
            BeginMoveDrag(e);
        };

        ApplyTitleBar();

        // 搜索：在线模式回车触发网易云搜索；视频模式回车提交在线网址；本地/播放页输入即过滤
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            string q = (SearchBox.Text ?? "").Trim();
            if (_mode == "online") _ = _onlinePage.SearchAsync(q);
            else if (_mode == "video") _videoPage.SubmitOnlineUrl(q);
        };
        SearchBox.TextChanged += (_, _) =>
        {
            if (_suppressFilter) return;
            string q = (SearchBox.Text ?? "").Trim();
            _filterText[_mode] = q;
            if (_mode == "local") _localPage.ApplyFilter(q);
            else if (_mode == "playing") _playingPage.ApplyFilter(q);
            else if (_mode == "video") _videoPage.ApplyFilter(q);
            else if (_mode == "online" && q.Length == 0) _onlinePage.ResetToHistory();
        };

        // 播放引擎状态 → 状态栏
        var player = VlcPlayer.Instance;
        player.CurrentChanged += t => Dispatcher.UIThread.Post(() =>
            NowLabel.Text = t is null ? "就绪" : $"正在播放：{t.Title} - {t.Artist}");
        player.ErrorOccurred += msg => Dispatcher.UIThread.Post(() =>
        {
            // 仅在播放页展示失败原因；其它页面不打断当前状态栏内容，播放正常时由 CurrentChanged 刷新标题
            if (_mode != "playing") return;
            NowLabel.Text = msg;
        });
        player.QueueChanged += () => Dispatcher.UIThread.Post(UpdateCount);
        player.PlayModeChanged += mode => Dispatcher.UIThread.Post(() => ModeLabel.Text = mode);

        // ---------- 无有效音源：主窗口中心浅灰提示浮层 ----------
        // 每次确认失败即显示并重新计时，4 秒后无论是否全部失败都自动收起；
        // 失败曲目在列表/队列中的置灰状态由 FailedTrackStore 持久化，不受浮层消失影响。
        // 一旦真正起播立即隐藏。浮层 IsHitTestVisible=False，不拦截任何操作。
        bool noSourceArmed = false;
        DispatcherTimer? noSourceTimer = null;

        void HideNoSourceHint() => NoSourceHint.IsVisible = false;

        void RefreshNoSourceHint()
        {
            if (player.IsPlaying) { noSourceArmed = false; HideNoSourceHint(); return; }
            // 到期收起后（armed=false），队列/当前曲事件不再把浮层重新拉起；
            // 只有再次收到 ErrorOccurred 才会重新武装显示。
            if (!noSourceArmed) { HideNoSourceHint(); return; }
            NoSourceHint.IsVisible = true;
        }

        void ArmNoSourceHint()
        {
            noSourceArmed = true;
            NoSourceHint.IsVisible = true;
            noSourceTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            noSourceTimer.Stop();
            noSourceTimer.Tick -= OnNoSourceTimerTick;
            noSourceTimer.Tick += OnNoSourceTimerTick;
            noSourceTimer.Start();
        }

        void OnNoSourceTimerTick(object? sender, EventArgs e)
        {
            noSourceTimer?.Stop();
            noSourceArmed = false;
            HideNoSourceHint();
        }

        player.ErrorOccurred += _ => Dispatcher.UIThread.Post(ArmNoSourceHint);
        player.PlayingStateChanged += playing => Dispatcher.UIThread.Post(() =>
        {
            if (playing) { noSourceArmed = false; HideNoSourceHint(); }
            else RefreshNoSourceHint();
        });
        player.QueueChanged += () => Dispatcher.UIThread.Post(RefreshNoSourceHint);
        player.CurrentChanged += _ => Dispatcher.UIThread.Post(RefreshNoSourceHint);

        // 状态栏播放模式以引擎当前模式为准（引擎启动已从设置加载），后续由事件实时联动
        ModeLabel.Text = player.PlayMode;

        // 状态栏播放控制：上一首 / 暂停播放 / 下一首 / 静音
        BtnPrevStatus.Click += (_, _) => player.Previous();
        BtnPlayStatus.Click += (_, _) => player.TogglePause();
        BtnNextStatus.Click += (_, _) => player.Next();
        BtnMuteStatus.Click += (_, _) => player.ToggleMute();

        // 播放键图标跟随播放状态
        player.PlayingStateChanged += playing => Dispatcher.UIThread.Post(() =>
            BtnPlayStatus.Content = playing ? IconFont.Pause : IconFont.Play);

        // 状态栏高亮歌词跟随进度；新曲歌词加载期间清空
        player.PositionChanged += (cur, _) => Dispatcher.UIThread.Post(() => UpdateStatusLyric(cur));
        player.LyricsLoaded += _ => Dispatcher.UIThread.Post(() => LyricStatus.Text = "");

        // 状态栏音量组：喇叭 + 滑条 + 百分比；拖动实时设置音量；播放页/托盘改动后回写
        VolumeBar.Value = player.Volume / 100.0;
        VolText.Text = $"{player.Volume}%";
        VolumeBar.SeekDelta += ratio =>
        {
            int v = (int)Math.Round(ratio * 100.0);
            VolText.Text = $"{v}%";
            player.SetVolume(v);
        };
        player.VolumeChanged += v => Dispatcher.UIThread.Post(() =>
        {
            VolumeBar.Value = v / 100.0;
            VolText.Text = $"{v}%";
        });

        // ---------- 音视频互斥：视频起播暂停音乐；歌曲起播保存视频断点并收回视频窗 ----------
        VideoPlayer.Instance.CurrentChanged += OnVideoCurrentChanged;
        VlcPlayer.Instance.CurrentChanged += OnSongStarted;

        // 注入下载管理器的 UI 调度器，保证集合变更回到 UI 线程
        DownloadManager.Instance.MarshalToUi = a => Dispatcher.UIThread.Post(a);

        // 启动恢复：重建下载任务（下载中/排队异常态恢复为暂停，不自动开始），
        // 再恢复播放队列（仅重建列表、定位当前项，不自动播放）。
        DownloadManager.Instance.Restore();
        player.RestoreState();

        // 下载完成时 DownloadManager.RegisterAsLocal 已把曲目合并进 local-songs.json；
        // 这里仅在“本次会话新完成”的下载出现时静默重载本地页（不扫目录、不打断批量操作）。
        // 启动前已完成的历史下载计入基线，避免恢复任务时把已清空的歌曲重新带回列表。
        var completedDownloadIds = new HashSet<string>(
            DownloadManager.Instance.Items
                .Where(i => i.Status == DownloadStatus.Completed && !string.IsNullOrEmpty(i.Id))
                .Select(i => i.Id!),
            StringComparer.Ordinal);
        DownloadManager.Instance.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            bool hasFresh = DownloadManager.Instance.Items.Any(i =>
                i.Status == DownloadStatus.Completed &&
                !string.IsNullOrEmpty(i.Id) && completedDownloadIds.Add(i.Id!));
            if (hasFresh) _ = _localPage.ReloadFromStoreAsync();
        });

        // 自动播放歌曲开关开启时续播恢复出的当前项（断点随恢复位置应用）
        if (_settings.自动播放歌曲 == "是") player.PlayRestored();

        // 自启动项与持久化设置保持一致（修复配置迁移或残留项）
        ApplyAutostart(_settings);

        // 关窗时持久化：下载任务快照、播放队列与位置（隐藏到托盘与真正退出都先落盘）。
        // 搜索记录在每次新增时已即时写盘，无需在此额外保存。
        Closing += (_, e) =>
        {
            DownloadManager.Instance.SaveState();
            VlcPlayer.Instance.SaveState();
            _settingsPage.Persist();

            if (_quitting) return;
            // 关闭按钮默认隐藏到托盘，不退出程序；真正退出走托盘菜单「退出程序」。
            e.Cancel = true;
            HideToTray();
        };

        // 启动即后台扫描本地目录（TagLib 较慢，不阻塞首屏），否则切到本地页时列表为空
        _ = _localPage.RefreshFromSettings();

        // 桌面歌词悬浮窗（按设置决定是否显示）
        InitLyricWindow();

        // 定时退出/关机服务；触发退出时走统一退出流程（先保存状态、收托盘）
        _sleepTimer = new SleepTimerService(_settings);
        _sleepTimer.ExitRequested += () => Dispatcher.UIThread.Post(QuitApp);
        _sleepTimer.PauseRequested += () => Dispatcher.UIThread.Post(VlcPlayer.Instance.PauseEngine);

        SwitchMode("online");
    }

    /// <summary>右键“搜索”：切到在线页并以关键词（歌名/歌手名）搜索网易云。</summary>
    private async void OnMenuSearch(string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return;
        SwitchMode("online");
        SearchBox.Text = keyword;
        await _onlinePage.SearchAsync(keyword);
    }

    /// <summary>设置保存后应用标题/皮肤/播放模式等。</summary>
    private void OnSettingsSaved(PlayerSettings s)
    {
        ApplyTitle(s.标题);
        VlcPlayer.Instance.SetPlayMode(s.播放模式);
        ModeLabel.Text = s.播放模式;
        _onlinePage.RefreshQualityDisplay(s.播放音质);
        _ = _localPage.RefreshFromSettings();
        ApplyAutostart(s);
        ApplyTitleBar();
        SyncLyricWindow(s);
        _playingPage?.ReloadLyricSettings();
        _videoWindow?.ApplyRenderMode(s.渲染模式);
        _sleepTimer?.Reload(s);
    }

    // ---------- 桌面歌词悬浮窗 ----------

    /// <summary>启动时按设置决定是否显示歌词窗。</summary>
    private void InitLyricWindow()
    {
        if (_settings.歌词显示 == "是") ShowLyricWindow();
    }

    /// <summary>创建（或复用）并显示歌词窗，应用最新设置。</summary>
    private void ShowLyricWindow()
    {
        if (_lyricWindow is not null)
        {
            _lyricWindow.ApplySettings(_settings);
            if (!_lyricWindow.IsVisible) _lyricWindow.Show();
            return;
        }
        _lyricWindow = new DesktopLyricWindow(_settings);
        _lyricWindow.RequestOpenSettings += () => OpenSettings("lyric");
        _lyricWindow.RequestExit += () => CloseLyricFromWindow();
        _lyricWindow.LockChanged += locked =>
        {
            _settings.歌词锁定 = locked ? "是" : "否";
            SettingsStore.Save(_settings);
        };
        _lyricWindow.Closed += (_, _) => _lyricWindow = null;
        _lyricWindow.Show();
    }

    /// <summary>关闭并清空歌词窗引用。</summary>
    private void HideLyricWindow()
    {
        try { _lyricWindow?.Close(); } catch { }
        _lyricWindow = null;
    }

    /// <summary>由歌词窗 ✖️ 触发：仅关闭桌面歌词并写配置、同步设置页开关，不退出程序。</summary>
    private void CloseLyricFromWindow()
    {
        _settings.歌词显示 = "否";
        SettingsStore.Save(_settings);
        HideLyricWindow();
        _settingsPage.RefreshLyricShowToggle();
    }

    /// <summary>播放页【词】按钮：切换桌面歌词显示并同步配置与设置页开关。</summary>
    private void ToggleLyricFromPage()
    {
        _settings.歌词显示 = _settings.歌词显示 == "是" ? "否" : "是";
        SettingsStore.Save(_settings);
        SyncLyricWindow(_settings);
        _settingsPage.RefreshLyricShowToggle();
    }

    /// <summary>按设置开关歌词窗；已显示则刷新外观。</summary>
    private void SyncLyricWindow(PlayerSettings s)
    {
        if (s.歌词显示 == "是") ShowLyricWindow();
        else HideLyricWindow();
    }

    /// <summary>切换桌面歌词锁定状态（托盘“歌词锁”入口）。</summary>
    private void ToggleLyricLock()
    {
        if (_lyricWindow is null) return;
        _lyricWindow.SetLock(!_lyricWindow.IsLocked);
    }

    /// <summary>按设置启用/关闭开机自启动；方式非法回退启动文件夹。</summary>
    private static void ApplyAutostart(PlayerSettings s)
    {
        try
        {
            if (s.开机自启动 == "是")
            {
                var method = PlayerSettings.KnownAutostartMethods.Contains(s.自启动方式)
                    ? s.自启动方式 : PlayerSettings.KnownAutostartMethods[0];
                StartupManager.Enable(method);
            }
            else
            {
                StartupManager.Disable();
            }
        }
        catch { /* 自启动注册失败不影响主流程 */ }
    }

    private void ApplyTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) title = "媒体播放器";
        Title = title;
    }

    /// <summary>状态栏高亮歌词：按当前进度取对应歌词行文本。</summary>
    private void UpdateStatusLyric(TimeSpan cur)
    {
        var lyrics = VlcPlayer.Instance.Lyrics;
        if (lyrics.Count == 0) { LyricStatus.Text = ""; return; }
        int idx = LyricParser.FindIndexAt(lyrics, cur);
        LyricStatus.Text = idx >= 0 ? lyrics[idx].Text : "";
    }

    /// <summary>玻璃材质：窗口级亚克力/模糊降级链；纯色材质清空降级链回退不透明。</summary>
    private void ApplyGlassTransparency()
    {
        try
        {
            if (ThemePalette.IsGlass)
            {
                TransparencyLevelHint = new[]
                {
                    WindowTransparencyLevel.AcrylicBlur,
                    WindowTransparencyLevel.Blur,
                    WindowTransparencyLevel.Transparent,
                };
            }
            else
            {
                TransparencyLevelHint = Array.Empty<WindowTransparencyLevel>();
            }
        }
        catch { /* 平台不支持透明时保持默认背景 */ }
    }

    /// <summary>当前皮肤是否为 Mac 皮肤（交通灯布局，隐藏右上原生三按钮）。</summary>
    private static bool IsMacSkin() =>
        string.Equals(SkinManager.Current?.Material, "macos", StringComparison.OrdinalIgnoreCase);

    /// <summary>当前皮肤是否为 Win7 Aero 皮肤（标题栏/按钮走 Aero 磨砂渐变）。</summary>
    private static bool IsWin7Skin() =>
        string.Equals(SkinManager.Current?.Material, "win7", StringComparison.OrdinalIgnoreCase);

    /// <summary>Win7 皮肤：标题栏套用 Aero 磨砂渐变；窗口三按钮保持透明无边框，与旁边电源/设置按钮一致。其余皮肤还原令牌底色。</summary>
    private void ApplyWin7Aero()
    {
        bool win7 = IsWin7Skin();
        TitleBarRow.Background = win7 ? BuildAeroTitleBrush() : ThemePalette.GetBrush(ThemeToken.WindowBack);
        // 三按钮沿用 TitleBarButton 透明无边框样式，不再叠加 AeroButton 的 1px 边框与渐变底色。
        foreach (var b in new[] { BtnMin, BtnMax, BtnClose })
        {
            b.Classes.Remove("AeroButton");
        }
    }

    /// <summary>Win7 Aero 标题栏纵向渐变画笔。</summary>
    private static LinearGradientBrush BuildAeroTitleBrush() => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromRgb(0xDC, 0xE9, 0xF5), 0),
            new GradientStop(Color.FromRgb(0xB7, 0xD3, 0xEC), 1),
        },
    };

    /// <summary>
    /// 应用标题栏显隐与窗口按钮布局：
    /// - Mac 皮肤：永远隐藏原生装饰，左上红黄绿交通灯；
    /// - 其余皮肤：按「原生标题栏」设置决定原生装饰；隐藏时右上显示自绘最小化/最大化/关闭。
    /// 隐藏原生标题栏时不显示系统标题文字，应用内品牌 logo 保留。
    /// </summary>
    private void ApplyTitleBar()
    {
        bool native = _settings.原生标题栏 != "否";
        bool isMac = IsMacSkin();
        bool hideNative = !native || isMac || IsWin7Skin();
        try
        {
            // 彻底移除原生最小化/最大化/关闭按钮（仅扩展客户区仍会残留原生按钮区）
            WindowDecorations = hideNative ? WindowDecorations.None : WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = hideNative;
            // 隐藏原生装饰时把标题栏高度压到 0；-1 恢复系统默认标题栏高度
            ExtendClientAreaTitleBarHeightHint = hideNative ? 0 : -1;
        }
        catch { /* 平台不支持扩展客户区时保持默认装饰 */ }

        MacTraffic.IsVisible = isMac;
        WinButtons.IsVisible = !isMac && (!native || IsWin7Skin());
        UpdateMaxIcon();
        ApplyWin7Aero();
    }

    /// <summary>最大化/还原切换。</summary>
    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>最大化按钮图标随窗口状态切换（最大化=还原，普通=最大化）。</summary>
    private void UpdateMaxIcon() => BtnMax.Content =
        WindowState == WindowState.Maximized ? "❐" : "▢";

    // ---------- 托盘 / 关闭行为 ----------

    /// <summary>嵌入资源图标：avares://Player/Assets/logo.ico；资源缺失返回 null。</summary>
    private static WindowIcon? LoadWindowIcon()
    {
        try
        {
            using var s = AssetLoader.Open(new Uri("avares://Player/Assets/logo.ico"));
            return new WindowIcon(s);
        }
        catch { return null; }
    }

    /// <summary>
    /// 创建原生托盘图标：自托管通知区图标；左键单击与双击均唤出主窗口，右键弹出控制条小窗；
    /// 播放控制与主界面/设置/退出全部走自定义弹出小窗，不挂原生右键菜单。
    /// </summary>
    private void SetupTray()
    {
        try
        {
            string tip = string.IsNullOrWhiteSpace(_settings.标题) ? "媒体播放器" : _settings.标题;
            _nativeTray = new NativeTrayIcon(tip);
            _nativeTray.LeftClicked += () => Dispatcher.UIThread.Post(ShowMain);
            _nativeTray.LeftDoubleClicked += () => Dispatcher.UIThread.Post(ShowMain);
            _nativeTray.RightClicked += () => Dispatcher.UIThread.Post(ShowTrayPopup);
        }
        catch { /* 托盘不可用（无 shell 通知区）不阻断主流程 */ }
    }

    /// <summary>托盘左键：弹出控制条小窗；已展开则收起，再次点击在开合间切换。</summary>
    private void ToggleTrayPopup()
    {
        if (_trayPopup is { IsVisible: true })
        {
            ClosePopup();
            return;
        }
        OpenTrayPopup();
    }

    /// <summary>托盘右键：小窗已展开则保持，否则弹出控制条小窗。</summary>
    private void ShowTrayPopup()
    {
        if (_trayPopup is { IsVisible: true }) return;
        OpenTrayPopup();
    }

    /// <summary>创建并显示控制条小窗，挂接主界面/设置/退出三个请求。</summary>
    private void OpenTrayPopup()
    {
        try { _trayPopup?.Close(); } catch { }
        _trayPopup = new TrayControlPopup();
        // 底部操作行请求：先收小窗，再由主窗执行唤回/设置/退出
        _trayPopup.RequestShowMain += () => { ClosePopup(); ShowMain(); };
        _trayPopup.RequestSettings += () => { ClosePopup(); OpenSettings(); };
        _trayPopup.RequestToggleLyricLock += () => ToggleLyricLock();
        _trayPopup.RequestExit += () => QuitApp();
        _trayPopup.Closed += (_, _) => _trayPopup = null;
        _trayPopup.Show();
    }

    /// <summary>关闭小窗并清空引用（Closed 回调也会置空，此处为主动关闭路径兜底）。</summary>
    private void ClosePopup()
    {
        try { _trayPopup?.Close(); } catch { }
        _trayPopup = null;
    }

    /// <summary>唤回主窗口：显示 → 还原最小化 → 前置。</summary>
    private void ShowMain()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private bool _startupArgsHandled;

    /// <summary>程序未运行时由资源管理器右键首次启动：主窗打开后处理一次自身命令行参数。</summary>
    private void OnFirstOpenedHandleArgs(object? sender, EventArgs e)
    {
        if (_startupArgsHandled) return;
        _startupArgsHandled = true;

        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (args.Length == 0) return;
        DispatchExternalCommand(args);
    }

    /// <summary>执行一条外部命令（资源管理器右键 / 命令行参数），统一回调页面切换与轻提示。</summary>
    private void DispatchExternalCommand(string[] args) =>
        _ = ExternalCommands.HandleAsync(
            args, this,
            notify: ShowExternalMessage,
            showPlayPage: () => SwitchMode("playing"),
            showLocalPage: () => SwitchMode("local"),
            showPlaylistPage: () => SwitchMode("playlist"),
            addLocalAsync: tracks => _localPage.AddExternalTracksAsync(tracks));

    private Window? _externalToast;
    private CancellationTokenSource? _externalToastCts;

    /// <summary>右键菜单等外部操作的居中轻提示（自动消失、不抢焦点、不拦截鼠标）。</summary>
    private void ShowExternalMessage(string message)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            _externalToastCts?.Cancel();
            if (_externalToast is not null)
            {
                _externalToast.Close();
                _externalToast = null;
            }

            var text = new TextBlock
            {
                Text = message,
                Foreground = Brushes.White,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440,
                TextAlignment = TextAlignment.Center,
            };

            // 独立无边框小窗：相对主窗居中、不抢焦点、不进任务栏，避免受主窗 Grid 行列布局限制
            var toast = new Window
            {
                Content = text,
                Width = 470,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                WindowDecorations = Avalonia.Controls.WindowDecorations.None,
                Background = new SolidColorBrush(Color.FromArgb(235, 38, 38, 38)),
                Padding = new Thickness(18, 12, 18, 12),
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            toast.Show(this);
            _externalToast = toast;

            var cts = new CancellationTokenSource();
            _externalToastCts = cts;
            try
            {
                await Task.Delay(2600, cts.Token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            if (_externalToast == toast)
            {
                toast.Close();
                _externalToast = null;
            }
        });
    }

    /// <summary>托盘「设置」：先唤回主窗，再切换到设置页（与顶部齿轮同一逻辑）。</summary>
    private void OpenSettings(string? focus = null)
    {
        ShowMain();
        if (_page == "设置") SwitchMode(_lastPage == "设置" ? "online" : _lastPage);
        else { _lastPage = _page; SwitchPage("设置"); }
        if (focus == "lyric") Dispatcher.UIThread.Post(() => _settingsPage.FocusLyricGroup());
        if (focus == "timer") Dispatcher.UIThread.Post(() => _settingsPage.FocusTimerGroup());
    }

    /// <summary>隐藏到托盘：主窗隐藏，托盘图标保留作为唤回入口。</summary>
    private void HideToTray() => Hide();

    // ---------- 音视频互斥编排 ----------

    /// <summary>视频请求起播：先打开独立视频窗、等宿主就绪后再交引擎起播，并暂停正在播放的音乐。</summary>
    private void OnVideoPlayRequested(VideoTrack track)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OpenVideoWindow();
            _videoWindow?.RequestPlay(track);
            if (VlcPlayer.Instance.IsPlaying) VlcPlayer.Instance.PauseEngine();
        });
    }

    /// <summary>视频已切换：音乐若在播放则暂停（视频窗已在请求阶段打开，此处不再开窗）。</summary>
    private void OnVideoCurrentChanged(VideoTrack? track)
    {
        if (track is null) return;
        if (VlcPlayer.Instance.IsPlaying) VlcPlayer.Instance.PauseEngine();
    }

    /// <summary>歌曲起播：若视频窗处于打开状态，保存视频断点并收回视频窗。</summary>
    private void OnSongStarted(SongTrack? track)
    {
        if (track is null) return;
        _sleepTimer?.RegisterSongStarted();
        if (_videoWindow is not { IsVisible: true }) return;
        Dispatcher.UIThread.Post(CloseVideoWindowSaved);
    }

    private void OpenVideoWindow()
    {
        if (_videoWindow is { IsVisible: true }) return;
        try { _videoWindow?.Close(); } catch { }
        _videoWindow = new VideoWindow();
        _videoWindow.AttachOwner(this);
        _videoWindow.DirectClosed += OnVideoDirectClosed;
        _videoWindow.Closed += (_, _) => _videoWindow = null;
        _videoWindow.Show();
    }

    /// <summary>切去播歌曲：保存视频断点 → 程序化关闭视频窗。新歌已由歌曲引擎起播，不再恢复旧暂停歌曲。</summary>
    private void CloseVideoWindowSaved()
    {
        VideoPlayer.Instance.SaveCurrentPosition();
        CloseVideoWindowProgrammatic();
    }

    /// <summary>用户直接关闭视频窗：停止播放、丢弃断点；音乐保持暂停，不自动恢复。</summary>
    private void OnVideoDirectClosed()
    {
        VideoPlayer.Instance.Stop();
        VideoPlayer.Instance.DiscardCurrentPosition();
    }

    private void CloseVideoWindowProgrammatic()
    {
        if (_videoWindow is null) return;
        _videoWindow.ProgrammaticClose = true;
        try { _videoWindow.Close(); } catch { }
        VideoPlayer.Instance.Stop();
        _videoWindow = null;
    }

    /// <summary>主窗空白处右键唤出托盘控制弹窗；命中交互控件时放行，避免与其自身右键菜单冲突。</summary>
    private void OnWindowRightClick(object? sender, PointerReleasedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (e.Source is Visual v &&
            (v.FindAncestorOfType<ListBoxItem>() is not null ||
             v.FindAncestorOfType<Button>() is not null ||
             v.FindAncestorOfType<TextBox>() is not null)) return;
        ToggleTrayPopup();
    }

    /// <summary>真正退出：置退出标志 → 收托盘 → 结束桌面生命周期。</summary>
    private void QuitApp()
    {
        _quitting = true;
        // 退出前把挂起未落盘的歌曲级歌词偏移写回映射文件
        LyricOffsetStore.FlushPending();
        _sleepTimer?.Stop();
        try { _trayPopup?.Close(); } catch { }
        try { _lyricWindow?.Close(); } catch { }
        try { _nativeTray?.Dispose(); } catch { }
        try
        {
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life)
                life.Shutdown();
            else Close();
        }
        catch { Close(); }
    }

    // ---------- 模式/页面切换 ----------

    private void SwitchMode(string mode)
    {
        _mode = mode;
        _page = mode;
        ShowPage(mode);
    }

    private void SwitchPage(string page)
    {
        _page = page;
        ShowPage(page);
    }

    private void ShowPage(string page)
    {
        // 离开设置页前兜底落盘：避免未点保存就切走导致音质选择丢失
        if (_page == "设置" && page != "设置") _settingsPage.Persist();

        // 隔离各页搜索词：离开旧页前保存其当前筛选词，进入新页后恢复该页自己的筛选词
        if (!string.IsNullOrEmpty(_mode)) _filterText[_mode] = (SearchBox.Text ?? "").Trim();
        _filterText.TryGetValue(page, out var restored);
        restored ??= "";

        _page = page;
        ContentHost.Children.Clear();

        switch (page)
        {
            case "online":
                ContentHost.Children.Add(_onlinePage);
                SearchBox.PlaceholderText = "输入歌曲名，回车搜索";
                // 切回在线页时按最新播放音质校正格式列（覆盖“改了下拉但直接切页、未点保存”的情况）
                _onlinePage.RefreshQualityDisplay(_settings.播放音质);
                break;
            case "local":
                ContentHost.Children.Add(_localPage);
                SearchBox.PlaceholderText = "实时过滤本地歌曲";
                break;
            case "playing":
                ContentHost.Children.Add(_playingPage);
                SearchBox.PlaceholderText = "过滤正在播放列表";
                break;
            case "playlist":
                ContentHost.Children.Add(_playlistPage);
                SearchBox.PlaceholderText = "我的歌单";
                break;
            case "video":
                ContentHost.Children.Add(_videoPage);
                SearchBox.PlaceholderText = "筛选视频，或粘贴在线视频网址直接播放";
                break;
            case "download":
                ContentHost.Children.Add(_downloadPage);
                SearchBox.PlaceholderText = "下载任务管理";
                break;
            case "设置":
                ContentHost.Children.Add(_settingsPage);
                break;
        }

        // 程序化恢复本页筛选词，抑制 TextChanged 重复套用后再按本页词过滤
        _suppressFilter = true;
        SearchBox.Text = restored;
        _suppressFilter = false;
        ApplyPageFilter(page, restored);
        if (page == "playing") _playingPage.RefreshLyricPosition();

        UpdateModeButtons();
        UpdateCount();
        UpdateStatusBar();
    }

    /// <summary>按页面类型套用恢复出的筛选词；空词时还原完整列表。</summary>
    private void ApplyPageFilter(string page, string q)
    {
        switch (page)
        {
            case "local":
                _localPage.ApplyFilter(q);
                break;
            case "playing":
                if (string.IsNullOrWhiteSpace(q)) _playingPage.ResetFilter();
                else _playingPage.ApplyFilter(q);
                break;
            case "video":
                _videoPage.ApplyFilter(q);
                break;
            case "online":
                if (q.Length == 0) _onlinePage.ResetToHistory();
                break;
        }
    }

    /// <summary>
    /// 状态栏显隐：歌曲播放页仅保留最右侧循环方式与版本号，
    /// 其余播放控制 / 歌名 / 歌词状态 / 音量组在播放页隐藏（播放页底部控制条已自带）。
    /// </summary>
    private void UpdateStatusBar()
    {
        bool isPlaying = _page == "playing";
        BtnPrevStatus.IsVisible = !isPlaying;
        BtnPlayStatus.IsVisible = !isPlaying;
        BtnNextStatus.IsVisible = !isPlaying;
        NowLabel.IsVisible = !isPlaying;
        LyricStatus.IsVisible = !isPlaying;
        VolumeStatusPanel.IsVisible = !isPlaying;
        ModeLabel.IsVisible = true;
        VerLabel.IsVisible = true;
    }

    /// <summary>当前模式按钮隐藏（与工具箱一致），设置页隐藏全部模式按钮与搜索。</summary>
    private void UpdateModeButtons()
    {
        bool isSettings = _page == "设置";
        BtnModeOnline.IsVisible = !isSettings && _mode != "online";
        BtnModeLocal.IsVisible = !isSettings && _mode != "local";
        BtnModePlaying.IsVisible = !isSettings && _mode != "playing";
        BtnModeVideo.IsVisible = !isSettings && _mode != "video";
        BtnModePlaylist.IsVisible = !isSettings && _mode != "playlist";
        BtnModeDownload.IsVisible = !isSettings && _mode != "download";
        SearchBox.IsVisible = !isSettings;
        CountLabel.IsVisible = !isSettings;
    }

    /// <summary>更新数量统计文本。</summary>
    private void UpdateCount()
    {
        CountLabel.Text = _page switch
        {
            "online" => _onlinePage.CountText,
            "local" => _localPage.CountText,
            "playing" => _playingPage.CountText,
            "playlist" => _playlistPage.CountText,
            "video" => _videoPage.CountText,
            "download" => _downloadPage.CountText,
            _ => ""
        };
    }
}
