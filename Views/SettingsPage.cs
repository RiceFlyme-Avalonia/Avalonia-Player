using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Player.Core;
using Player.Core.Shell;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 设置页：常规（标题/播放模式/自动进播放页）、皮肤（即时切换）、下载、音量。
/// 保存时写回 settings.json 并广播 SettingsSaved；返回触发 BackRequested。
/// </summary>
public sealed class SettingsPage : UserControl
{
    private readonly PlayerSettings _settings;

    private readonly TextBox _titleBox = new();
    private readonly ComboBox _modeBox = new();
    private readonly ToggleSwitch _autoPageBox = new();
    private readonly ToggleSwitch _titleBarBox = new();
    private Button _skinOpenBtn = null!;
    private readonly Slider _volumeSlider = new();
    private readonly TextBlock _volumeText = new();

    // 启动相关
    private readonly ToggleSwitch _autoStartBox = new();
    private readonly ComboBox _startMethodBox = new();
    private readonly ToggleSwitch _autoPlayBox = new();
    private readonly ToggleSwitch _shellMenuBox = new();
    private readonly Button _shellEditBtn = new();

    // Win11 经典完整右键菜单（仅 Win11 显示；系统级 CLSID 开关 + 重启资源管理器）
    private readonly ToggleSwitch _classicMenuBox = new();
    private readonly Button _restartExplorerBtn = new();
    private bool _suppressClassicEvent;

    // 下载设置
    private readonly ComboBox _namingBox = new();
    private readonly ComboBox _dlQualityBox = new();
    private readonly TextBlock _dlDirLabel = new();
    private string _dlDir = "";

    // 桌面歌词
    private readonly ToggleSwitch _lyricShowBox = new();
    private readonly ComboBox _lyricFontBox = new();
    private readonly ComboBox _lyricSizeBox = new();
    private readonly ComboBox _lyricColorBox = new();
    private readonly ComboBox _lyricOpacityBox = new();
    private readonly ToggleSwitch _lyricLockBox = new();
    private readonly ComboBox _lyricOrientBox = new();
    private readonly ToggleSwitch _lyricTopBox = new();

    // 播放页歌词（内嵌，独立于桌面悬浮歌词）
    private readonly ComboBox _npLyricFontBox = new();
    private readonly ComboBox _npLyricSizeBox = new();
    private readonly ComboBox _npLyricColorBox = new();
    private readonly ComboBox _npLyricOpacityBox = new();
    private Border? _lyricGroup;
    private Border? _timerGroup;
    /// <summary>全部分组框（换肤时手动重赋 GroupBack / Border / 标题前景，固化画刷不随动态资源刷新）。</summary>
    private readonly List<Border> _groups = new();

    // 定时任务
    private readonly ComboBox _timerModeBox = new();
    private readonly ComboBox _timerActionBox = new();
    private readonly TextBox _timerClockBox = new();
    private readonly TextBox _timerCountBox = new();

    // 视频 / 设备
    private readonly ComboBox _renderBox = new();
    private readonly ComboBox _hwBackendBox = new();
    private readonly ComboBox _audioDeviceBox = new();

    // 目录
    private string _cacheDir = "";
    private readonly TextBlock _cacheDirLabel = new();
    private string _lyricDir = "";
    private readonly TextBlock _lyricDirLabel = new();
    private string _artistDir = "";
    private readonly TextBlock _artistDirLabel = new();

    // 播放 / 缓存
    private readonly TextBox _fadeBox = new();
    private readonly ComboBox _playQualityBox = new();
    private readonly ComboBox _cacheLimitBox = new();
    private readonly TextBox _cacheMaxBox = new();

    // 定时：播放 n 首
    private readonly TextBox _timerSongsBox = new();

    /// <summary>请求返回上一页。</summary>
    public event Action? BackRequested;
    /// <summary>设置已保存。</summary>
    public event Action<PlayerSettings>? SettingsSaved;

    public SettingsPage(PlayerSettings settings)
    {
        _settings = settings;

        var panel = new StackPanel
        {
            Margin = new Avalonia.Thickness(24, 16),
            Spacing = 14,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // 顶部标题（返回按钮移至底部，与保存设置并排）
        var headText = new TextBlock
        {
            Text = "设置", FontSize = 20, FontWeight = Avalonia.Media.FontWeight.Bold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        panel.Children.Add(headText);

        // 字体契约：全局微软雅黑、下拉框楷体、品牌标题华文彩云（设置页不提供字体设置项）
        var comboFont = new Avalonia.Media.FontFamily("楷体");
        _modeBox.FontFamily = comboFont;
        _namingBox.FontFamily = comboFont;

        // ---- 常规分组 ----
        _titleBox.Text = _settings.标题;
        _titleBox.Classes.Add("SearchBox");
        _titleBox.Height = 30;
        _titleBox.Width = 130;
        _modeBox.ItemsSource = new[] { "顺序播放", "单曲循环", "随机播放" };
        _modeBox.SelectedItem = _settings.播放模式;
        _modeBox.Height = 30;
        _autoPageBox.IsChecked = _settings.自动进播放页 != "否";
        _titleBarBox.IsChecked = _settings.原生标题栏 != "否";
        panel.Children.Add(MakeGroup("常规", new[]
        {
            MakeRow("窗口标题", _titleBox),
            MakeRow("播放模式", _modeBox),
            MakeRow("双击进播放页", _autoPageBox),
            MakeRow("原生标题栏", _titleBarBox),
        }, twoColumn: true));

        // ---- 启动分组：开机自启动 + 方式 + 自动播放歌曲 ----
        _autoStartBox.IsChecked = _settings.开机自启动 == "是";
        _startMethodBox.ItemsSource = PlayerSettings.KnownAutostartMethods;
        _startMethodBox.SelectedItem = PlayerSettings.KnownAutostartMethods.Contains(_settings.自启动方式)
            ? _settings.自启动方式 : PlayerSettings.KnownAutostartMethods[0];
        _startMethodBox.Height = 30;
        _autoPlayBox.IsChecked = _settings.自动播放歌曲 == "是";
        _shellMenuBox.IsChecked = _settings.资源管理器菜单 != "否";

        _shellEditBtn.Content = "编辑菜单…";
        _shellEditBtn.Height = 30;
        _shellEditBtn.MinWidth = 116;
        _shellEditBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _shellEditBtn.IsEnabled = _shellMenuBox.IsChecked == true;
        _shellEditBtn.Click += async (_, _) => await OpenShellMenuEditor();

        // 开关与“编辑菜单”按钮同一行：开关即时写回模型并按当前设置重建/注销注册表
        var shellRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        shellRow.Children.Add(_shellMenuBox);
        shellRow.Children.Add(_shellEditBtn);

        _shellMenuBox.IsCheckedChanged += (_, _) =>
        {
            bool on = _shellMenuBox.IsChecked == true;
            _settings.资源管理器菜单 = YesNo(_shellMenuBox.IsChecked);
            _shellEditBtn.IsEnabled = on;
            ShellContextMenu.SetEnabled(on, _settings);
        };

        // 仅用户手动点击开关时引导（程序化回显 / 恢复默认只改 IsChecked，不触发 Click，避免弹窗打断）。
        _shellMenuBox.Click += async (_, _) =>
        {
            if (_shellMenuBox.IsChecked != true) return;
            if (!ClassicContextMenu.IsWindows11 || ClassicContextMenu.IsEnabled()) return;
            if (TopLevel.GetTopLevel(this) is not Window owner) return;

            var (ok, _) = await ConfirmDialog.ShowAsync(owner,
                "需要经典右键菜单",
                "Win11 新版右键菜单默认不显示“媒体播放器”级联菜单。\n是否现在启用 Windows 经典完整右键菜单并重启资源管理器？\n（重启会关闭已打开的文件夹窗口，不影响其他程序）",
                "启用并重启");
            if (ok)
                await SetClassicMenuAsync(true, askRestart: true);
        };

        // 关闭自启动时禁用方式下拉
        _startMethodBox.IsEnabled = _autoStartBox.IsChecked == true;
        _autoStartBox.IsCheckedChanged += (_, _) => _startMethodBox.IsEnabled = _autoStartBox.IsChecked == true;

        panel.Children.Add(MakeGroup("启动", new[]
        {
            MakeRow("开机自启动", _autoStartBox),
            MakeRow("启动方式", _startMethodBox),
            MakeRow("自动播放歌曲", _autoPlayBox),
            MakeRow("资源管理器右键菜单", shellRow),
        }, twoColumn: true));

        // ---- Win11 经典完整右键菜单（仅 Win11；Win10 本身即经典菜单） ----
        if (ClassicContextMenu.IsWindows11)
        {
            _suppressClassicEvent = true;
            _classicMenuBox.IsChecked = ClassicContextMenu.IsEnabled();
            _suppressClassicEvent = false;

            _restartExplorerBtn.Content = "立即重启资源管理器";
            _restartExplorerBtn.Height = 30;
            _restartExplorerBtn.MinWidth = 150;
            _restartExplorerBtn.HorizontalAlignment = HorizontalAlignment.Left;
            _restartExplorerBtn.Click += async (_, _) => await PromptRestartExplorer();

            _classicMenuBox.IsCheckedChanged += async (_, _) =>
            {
                if (_suppressClassicEvent) return;
                bool on = _classicMenuBox.IsChecked == true;
                if (on) ClassicContextMenu.Enable();
                else ClassicContextMenu.Disable();
                await PromptRestartExplorer();
            };

            var classicRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            classicRow.Children.Add(_classicMenuBox);
            classicRow.Children.Add(_restartExplorerBtn);

            var classicHint = new TextBlock
            {
                Text = "Win11 新版右键菜单默认不显示本播放器的级联菜单。开启后恢复 Windows 经典完整右键菜单（对所有程序生效），并需重启资源管理器；关闭可恢复 Win11 默认菜单。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                FontSize = 11,
                Margin = new Avalonia.Thickness(90, 2, 0, 0),
                Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            };

            panel.Children.Add(MakeGroup("Win11 右键菜单", new Control[]
            {
                MakeRow("经典完整菜单", classicRow),
                classicHint,
            }));
        }

        // ---- 皮肤分组（卡片预览弹窗，选择即时生效） ----
        _skinOpenBtn = new Button
        {
            Classes = { "FlatButton" },
            Content = CurrentSkinName(),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 200,
            Height = 30,
        };
        _skinOpenBtn.Click += async (_, _) => await OpenSkinPicker();
        panel.Children.Add(MakeGroup("皮肤", new[] { MakeRow("皮肤方案", _skinOpenBtn) }));

        SyncTitleBarToggle();

        // ---- 下载分组 ----
        _dlDir = _settings.下载位置;
        _namingBox.ItemsSource = PlayerSettings.KnownDownloadNaming;
        _namingBox.SelectedItem = PlayerSettings.KnownDownloadNaming.Contains(_settings.下载命名)
            ? _settings.下载命名 : PlayerSettings.KnownDownloadNaming[0];
        _namingBox.Height = 30;
        _dlQualityBox.ItemsSource = PlayerSettings.KnownQualities;
        _dlQualityBox.SelectedItem = AudioQuality.Normalize(_settings.下载音质);
        _dlQualityBox.Height = 30;

        _dlDirLabel.Text = DescribeDownloadDir(_dlDir);
        _dlDirLabel.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var dlPickBtn = new Button { Content = "选择目录", Classes = { "FlatButton" }, Height = 30, MinWidth = 80 };
        dlPickBtn.Click += async (_, _) => await PickDownloadFolderAsync();
        var dlResetBtn = new Button { Content = "恢复默认", Classes = { "FlatButton" }, Height = 30, MinWidth = 80 };
        dlResetBtn.Click += (_, _) =>
        {
            _dlDir = "";
            _dlDirLabel.Text = DescribeDownloadDir("");
        };

        var dlPanel = new StackPanel { Spacing = 10 };
        dlPanel.Children.Add(MakeRow("歌曲命名", _namingBox));
        dlPanel.Children.Add(MakeRow("下载音质", _dlQualityBox));
        dlPanel.Children.Add(MakeRow("下载位置", _dlDirLabel));
        var dlBtns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Avalonia.Thickness(90, 0, 0, 0),
        };
        dlBtns.Children.Add(dlPickBtn);
        dlBtns.Children.Add(dlResetBtn);
        dlPanel.Children.Add(dlBtns);
        panel.Children.Add(MakeGroup("下载", new[] { dlPanel }));

        // ---- 目录分组：播放缓存 / 歌词保存 / 歌手写真（留空回退默认目录） ----
        _cacheDir = _settings.缓存目录;
        _lyricDir = _settings.歌词目录;
        _artistDir = _settings.写真目录;
        _cacheDirLabel.Text = DescribeDir(_cacheDir, Paths.OnlineCacheDir);
        _lyricDirLabel.Text = DescribeDir(_lyricDir, Paths.LyricDir);
        _artistDirLabel.Text = DescribeDir(_artistDir, Paths.ArtistDir);

        var cacheDirPanel = BuildDirPanel("播放缓存", _cacheDirLabel, async () => await PickFolderAsync("选择播放缓存目录"),
            p => { _cacheDir = p; _cacheDirLabel.Text = DescribeDir(p, Paths.OnlineCacheDir); },
            () => { _cacheDir = ""; _cacheDirLabel.Text = DescribeDir("", Paths.OnlineCacheDir); });
        var lyricDirPanel = BuildDirPanel("歌词保存", _lyricDirLabel, async () => await PickFolderAsync("选择歌词保存目录"),
            p => { _lyricDir = p; _lyricDirLabel.Text = DescribeDir(p, Paths.LyricDir); },
            () => { _lyricDir = ""; _lyricDirLabel.Text = DescribeDir("", Paths.LyricDir); });
        var artistDirPanel = BuildDirPanel("歌手写真", _artistDirLabel, async () => await PickFolderAsync("选择歌手写真目录"),
            p => { _artistDir = p; _artistDirLabel.Text = DescribeDir(p, Paths.ArtistDir); },
            () => { _artistDir = ""; _artistDirLabel.Text = DescribeDir("", Paths.ArtistDir); });

        panel.Children.Add(MakeGroup("目录", new[] { cacheDirPanel, lyricDirPanel, artistDirPanel }));

        // ---- 音量分组 ----
        _volumeSlider.Minimum = 0;
        _volumeSlider.Maximum = 100;
        _volumeSlider.Value = int.TryParse(_settings.音量, out int v) ? v : 80;
        _volumeSlider.Width = 160;
        _volumeText.FontSize = 12;
        _volumeText.VerticalAlignment = VerticalAlignment.Center;
        _volumeText.Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary);
        _volumeText.Text = $"{(int)_volumeSlider.Value}%";
        _volumeSlider.ValueChanged += (_, e) => _volumeText.Text = $"{(int)e.NewValue}%";
        var volPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
        };
        volPanel.Children.Add(_volumeSlider);
        volPanel.Children.Add(_volumeText);

        // 淡入淡出（毫秒，默认 1000）
        _fadeBox.Text = _settings.淡入淡出毫秒;
        _fadeBox.Height = 30;
        _fadeBox.Width = 130;
        _fadeBox.Classes.Add("SearchBox");

        // 播放音质
        _playQualityBox.ItemsSource = PlayerSettings.KnownQualities;
        _playQualityBox.SelectedItem = AudioQuality.Normalize(_settings.播放音质);
        _playQualityBox.Height = 30;

        // 缓存大小：无限制 / 限制（限制时可填上限 MB）
        _cacheLimitBox.ItemsSource = PlayerSettings.KnownCacheModes;
        _cacheLimitBox.SelectedItem = PlayerSettings.KnownCacheModes.Contains(_settings.缓存限制)
            ? _settings.缓存限制 : "无限制";
        _cacheLimitBox.Height = 30;
        _cacheMaxBox.Text = _settings.缓存上限MB;
        _cacheMaxBox.Height = 30;
        _cacheMaxBox.Classes.Add("SearchBox");
        _cacheMaxBox.Width = 90;

        var cacheMaxPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var cacheUpBtn = new Button { Content = "▲", Classes = { "FlatButton" }, Height = 30, Width = 30 };
        var cacheDownBtn = new Button { Content = "▼", Classes = { "FlatButton" }, Height = 30, Width = 30 };
        cacheUpBtn.Click += (_, _) => BumpCacheMax(256);
        cacheDownBtn.Click += (_, _) => BumpCacheMax(-256);
        var cacheHint = new TextBlock
        {
            Text = "MB（至少 2048MB）", FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        cacheMaxPanel.Children.Add(_cacheMaxBox);
        cacheMaxPanel.Children.Add(cacheUpBtn);
        cacheMaxPanel.Children.Add(cacheDownBtn);
        cacheMaxPanel.Children.Add(cacheHint);

        RefreshCacheMaxEnabled();
        _cacheLimitBox.SelectionChanged += (_, _) => RefreshCacheMaxEnabled();

        var clearCacheBtn = new Button { Content = "清空缓存", Classes = { "FlatButton" }, Height = 30, MinWidth = 90 };
        clearCacheBtn.Click += (_, _) => ClearOnlineCache(clearCacheBtn);

        panel.Children.Add(MakeGroup("播放", new[]
        {
            MakeRow("默认音量", volPanel),
            MakeRow("播放音质", _playQualityBox),
            MakeRow("淡入淡出(ms)", _fadeBox),
            MakeRow("缓存大小", _cacheLimitBox),
            MakeRow("缓存上限", cacheMaxPanel),
            MakeRow("清空缓存", clearCacheBtn),
        }, twoColumn: true));

        // ---- 桌面歌词分组 ----
        _lyricShowBox.IsChecked = _settings.歌词显示 == "是";

        _lyricFontBox.ItemsSource = new[] { "黑体", "微软雅黑", "楷体", "宋体", "仿宋", "幼圆", "隶书", "华文行楷", "华文彩云" };
        _lyricFontBox.SelectedItem = _settings.歌词字体;
        _lyricFontBox.Height = 30;

        _lyricSizeBox.ItemsSource = new[] { "28", "32", "36", "40", "44", "48" };
        _lyricSizeBox.SelectedItem = _settings.歌词字号;
        _lyricSizeBox.Height = 30;

        _lyricColorBox.ItemsSource = PlayerSettings.LyricColorSchemes.Select(s => s.Name).ToList();
        var matchedScheme = PlayerSettings.LyricColorSchemes
            .FirstOrDefault(s => s.From == _settings.歌词颜色起 && s.To == _settings.歌词颜色止);
        _lyricColorBox.SelectedItem = matchedScheme.Name;
        _lyricColorBox.Height = 30;

        _lyricOpacityBox.ItemsSource = new[] { "100", "75", "50", "25", "0" };
        _lyricOpacityBox.SelectedItem = _settings.歌词透明度;
        _lyricOpacityBox.Height = 30;

        _lyricLockBox.IsChecked = _settings.歌词锁定 == "是";

        _lyricOrientBox.ItemsSource = PlayerSettings.KnownLyricOrientations;
        _lyricOrientBox.SelectedItem = PlayerSettings.KnownLyricOrientations.Contains(_settings.歌词方向) ? _settings.歌词方向 : "横向";
        _lyricOrientBox.Height = 30;

        _lyricTopBox.IsChecked = _settings.歌词置顶 != "否";

        _lyricGroup = (Border)MakeGroup("桌面歌词", new[]
        {
            MakeRow("显示歌词", _lyricShowBox),
            MakeRow("字体", _lyricFontBox),
            MakeRow("字号", _lyricSizeBox),
            MakeRow("颜色套餐", _lyricColorBox),
            MakeRow("透明度", _lyricOpacityBox),
            MakeRow("锁定歌词", _lyricLockBox),
            MakeRow("窗口布局", _lyricOrientBox),
            MakeRow("窗口置顶", _lyricTopBox),
        }, twoColumn: true);
        panel.Children.Add(_lyricGroup);

        // ---- 播放页歌词分组（内嵌歌词，独立于桌面悬浮歌词） ----
        _npLyricFontBox.ItemsSource = new[] { "黑体", "微软雅黑", "楷体", "宋体", "仿宋", "幼圆", "隶书", "华文行楷", "华文彩云" };
        _npLyricFontBox.SelectedItem = _settings.播放页歌词字体;
        _npLyricFontBox.Height = 30;

        _npLyricSizeBox.ItemsSource = new[] { "12", "13", "14", "15", "16", "18" };
        _npLyricSizeBox.SelectedItem = _settings.播放页歌词字号;
        _npLyricSizeBox.Height = 30;

        _npLyricColorBox.ItemsSource = PlayerSettings.LyricColorSchemes.Select(s => s.Name).ToList();
        var npMatched = PlayerSettings.LyricColorSchemes
            .FirstOrDefault(s => s.From == _settings.播放页歌词颜色起 && s.To == _settings.播放页歌词颜色止);
        _npLyricColorBox.SelectedItem = npMatched.Name ?? PlayerSettings.LyricColorSchemes[0].Name;
        _npLyricColorBox.Height = 30;

        _npLyricOpacityBox.ItemsSource = new[] { "100", "75", "50", "25", "0" };
        _npLyricOpacityBox.SelectedItem = _settings.播放页歌词透明度;
        _npLyricOpacityBox.Height = 30;

        panel.Children.Add((Border)MakeGroup("播放页歌词", new[]
        {
            MakeRow("字体", _npLyricFontBox),
            MakeRow("字号", _npLyricSizeBox),
            MakeRow("颜色套餐", _npLyricColorBox),
            MakeRow("透明度", _npLyricOpacityBox),
        }, twoColumn: true));

        // ---- 视频分组 ----
        _renderBox.ItemsSource = PlayerSettings.KnownRenderModes;
        _renderBox.SelectedItem = PlayerSettings.KnownRenderModes.Contains(_settings.渲染模式) ? _settings.渲染模式 : "适应";
        _renderBox.Height = 30;

        _hwBackendBox.ItemsSource = PlayerSettings.KnownHwBackends;
        _hwBackendBox.SelectedItem = PlayerSettings.KnownHwBackends.Contains(_settings.硬件加速后端)
            ? _settings.硬件加速后端 : "自动选择";
        _hwBackendBox.Height = 30;

        // 音频输出设备：首项系统默认，其余枚举波形设备（下拉仅显示设备名，编号内部保留用于回写）
        var deviceItems = new List<AudioDevices.Device>
        {
            new(-1, "系统默认设备"),
        };
        foreach (var d in AudioDevices.List()) deviceItems.Add(d);
        _audioDeviceBox.ItemsSource = deviceItems;
        _audioDeviceBox.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(AudioDevices.Device.Name));
        _audioDeviceBox.SelectedItem = ResolveAudioDeviceItem(deviceItems, _settings.音频设备);
        _audioDeviceBox.Height = 30;

        panel.Children.Add(MakeGroup("视频", new[]
        {
            MakeRow("渲染模式", _renderBox),
            MakeRow("硬件加速", _hwBackendBox),
            MakeRow("音频输出", _audioDeviceBox),
        }, twoColumn: true));

        // ---- 定时分组：定时到时刻 / 倒计时后退出程序或关机 ----
        _timerModeBox.ItemsSource = PlayerSettings.KnownTimerModes;
        _timerModeBox.SelectedItem = PlayerSettings.KnownTimerModes.Contains(_settings.定时模式) ? _settings.定时模式 : "关闭";
        _timerModeBox.Height = 30;

        _timerActionBox.ItemsSource = PlayerSettings.KnownTimerActions;
        _timerActionBox.SelectedItem = PlayerSettings.KnownTimerActions.Contains(_settings.定时动作) ? _settings.定时动作 : "退出程序";
        _timerActionBox.Height = 30;

        _timerClockBox.Text = _settings.定时时刻;
        _timerClockBox.Height = 30;
        _timerClockBox.Width = 130;
        _timerClockBox.Classes.Add("SearchBox");
        _timerCountBox.Text = _settings.倒计时分钟;
        _timerCountBox.Height = 30;
        _timerCountBox.Width = 130;
        _timerCountBox.Classes.Add("SearchBox");
        _timerSongsBox.Text = _settings.播放首数;
        _timerSongsBox.Height = 30;
        _timerSongsBox.Width = 130;
        _timerSongsBox.Classes.Add("SearchBox");

        RefreshTimerEnabled();
        _timerModeBox.SelectionChanged += (_, _) => RefreshTimerEnabled();

        _timerGroup = (Border)MakeGroup("定时任务", new[]
        {
            MakeRow("定时模式", _timerModeBox),
            MakeRow("执行动作", _timerActionBox),
            MakeRow("时刻(HH:mm)", _timerClockBox),
            MakeRow("倒计时(分钟)", _timerCountBox),
            MakeRow("播放首数", _timerSongsBox),
        }, twoColumn: true);
        panel.Children.Add(_timerGroup);

        // ---- 底部操作行：返回 + 保存设置 并排 ----
        var backBtn = new Button { Content = "返回", Classes = { "FlatButton" }, Height = 34, MinWidth = 90 };
        backBtn.Click += (_, _) => SaveAndNotify(true);
        var resetBtn = new Button
        {
            Content = "恢复默认", Classes = { "FlatButton" }, Height = 34, MinWidth = 100,
        };
        resetBtn.Click += (_, _) => RestoreDefaults();
        var saveBtn = new Button
        {
            Content = "保存设置", Classes = { "AccentButton" }, Height = 34, MinWidth = 110,
        };
        saveBtn.Click += (_, _) => SaveAndNotify(false);
        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        actionRow.Children.Add(backBtn);
        actionRow.Children.Add(resetBtn);
        actionRow.Children.Add(saveBtn);
        panel.Children.Add(actionRow);

        // 换肤时手动重赋分组框背景/边框/标题前景，兜底固化画刷不刷新。
        SkinManager.Changed += _ => ReapplyGroups();

        Content = new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
    }

    /// <summary>按当前皮肤令牌重赋全部分组框背景、边框与标题文字色（换肤回调兜底）。</summary>
    private void ReapplyGroups()
    {
        foreach (var g in _groups)
        {
            g.Background = ThemePalette.GetBrush(ThemeToken.GroupBack);
            g.BorderBrush = ThemePalette.GetBrush(ThemeToken.Border);
            if (g.Child is StackPanel stack && stack.Children.Count > 0 && stack.Children[0] is TextBlock title)
                title.Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary);
        }
    }

    /// <summary>打开资源管理器右键菜单编辑器；确定后弹窗自行落盘并立即重建注册表。</summary>
    private async Task OpenShellMenuEditor()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dlg = new ShellMenuEditorDialog(_settings);
        await dlg.ShowDialog<bool>(owner);
    }

    /// <summary>写入/清除经典菜单 CLSID 并同步开关；可选询问重启资源管理器。</summary>
    private async Task SetClassicMenuAsync(bool on, bool askRestart)
    {
        if (on) ClassicContextMenu.Enable();
        else ClassicContextMenu.Disable();

        _suppressClassicEvent = true;
        _classicMenuBox.IsChecked = on;
        _suppressClassicEvent = false;

        if (askRestart) await PromptRestartExplorer();
    }

    /// <summary>询问是否立即重启资源管理器使菜单样式生效；取消则稍后可用按钮手动重启。</summary>
    private async Task PromptRestartExplorer()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var (ok, _) = await ConfirmDialog.ShowAsync(owner,
            "重启资源管理器",
            "菜单样式需要重启资源管理器才能生效。\n是否立即重启？重启会关闭已打开的文件夹窗口，任务栏短暂闪烁，不影响其他程序；选择“取消”可稍后点击“立即重启资源管理器”。",
            "立即重启");
        if (ok) ClassicContextMenu.RestartExplorer();
    }

    /// <summary>应用控件值到模型并保存，按需通知/返回。</summary>
    private void SaveAndNotify(bool goBack)
    {
        _settings.标题 = string.IsNullOrWhiteSpace(_titleBox.Text) ? "媒体播放器" : _titleBox.Text.Trim();
        _settings.播放模式 = _modeBox.SelectedItem?.ToString() ?? "顺序播放";
        _settings.自动进播放页 = YesNo(_autoPageBox.IsChecked);
        _settings.音量 = ((int)_volumeSlider.Value).ToString();
        _settings.下载命名 = _namingBox.SelectedItem?.ToString() ?? PlayerSettings.KnownDownloadNaming[0];
        _settings.下载音质 = AudioQuality.Normalize(_dlQualityBox.SelectedItem?.ToString());
        _settings.播放音质 = AudioQuality.Normalize(_playQualityBox.SelectedItem?.ToString());
        _settings.下载位置 = _dlDir;
        _settings.开机自启动 = YesNo(_autoStartBox.IsChecked);
        _settings.自启动方式 = _startMethodBox.SelectedItem?.ToString() ?? PlayerSettings.KnownAutostartMethods[0];
        _settings.自动播放歌曲 = YesNo(_autoPlayBox.IsChecked);
        _settings.资源管理器菜单 = YesNo(_shellMenuBox.IsChecked);
        // Mac/Win7 等自绘标题栏皮肤强制隐藏原生标题栏，开关禁用且不采纳其值；其余皮肤按开关写入
        _settings.原生标题栏 = IsTitleBarForcedHidden() ? "否" : YesNo(_titleBarBox.IsChecked);
        _settings.歌词显示 = YesNo(_lyricShowBox.IsChecked);
        _settings.歌词字体 = _lyricFontBox.SelectedItem?.ToString() ?? "楷体";
        _settings.歌词字号 = _lyricSizeBox.SelectedItem?.ToString() ?? "36";
        var scheme = PlayerSettings.LyricColorSchemes
            .FirstOrDefault(s => s.Name == _lyricColorBox.SelectedItem?.ToString());
        if (scheme.Name is not null)
        {
            _settings.歌词颜色起 = scheme.From;
            _settings.歌词颜色止 = scheme.To;
        }
        _settings.歌词透明度 = _lyricOpacityBox.SelectedItem?.ToString() ?? "100";
        _settings.歌词锁定 = YesNo(_lyricLockBox.IsChecked);
        _settings.歌词方向 = _lyricOrientBox.SelectedItem?.ToString() ?? "横向";
        _settings.歌词置顶 = YesNo(_lyricTopBox.IsChecked);
        _settings.播放页歌词字体 = _npLyricFontBox.SelectedItem?.ToString() ?? "微软雅黑";
        _settings.播放页歌词字号 = _npLyricSizeBox.SelectedItem?.ToString() ?? "14";
        var npScheme = PlayerSettings.LyricColorSchemes
            .FirstOrDefault(s => s.Name == _npLyricColorBox.SelectedItem?.ToString());
        if (npScheme.Name is not null)
        {
            _settings.播放页歌词颜色起 = npScheme.From;
            _settings.播放页歌词颜色止 = npScheme.To;
        }
        _settings.播放页歌词透明度 = _npLyricOpacityBox.SelectedItem?.ToString() ?? "100";
        _settings.渲染模式 = _renderBox.SelectedItem?.ToString() ?? "适应";
        _settings.硬件加速后端 = _hwBackendBox.SelectedItem?.ToString() ?? "自动选择";
        _settings.音频设备 = SelectedAudioDeviceNumber(_audioDeviceBox.SelectedItem as AudioDevices.Device);
        _settings.缓存目录 = _cacheDir;
        _settings.歌词目录 = _lyricDir;
        _settings.写真目录 = _artistDir;
        _settings.淡入淡出毫秒 = NormalizeInt(_fadeBox.Text, "1000", 0, 60000);
        _settings.缓存限制 = _cacheLimitBox.SelectedItem?.ToString() ?? "无限制";
        _settings.缓存上限MB = NormalizeCacheMax(_cacheMaxBox.Text);
        _settings.定时模式 = _timerModeBox.SelectedItem?.ToString() ?? "关闭";
        _settings.定时动作 = _timerActionBox.SelectedItem?.ToString() ?? "退出程序";
        _settings.定时时刻 = NormalizeClock(_timerClockBox.Text, "23:00");
        _settings.倒计时分钟 = NormalizeCount(_timerCountBox.Text, "30");
        _settings.播放首数 = NormalizeInt(_timerSongsBox.Text, "5", 1, 999);
        SettingsStore.Save(_settings);
        SettingsSaved?.Invoke(_settings);
        if (goBack) BackRequested?.Invoke();
    }

    /// <summary>立即把当前设置写盘并广播（不触发返回）。供主窗切页、隐藏托盘、退出时兜底落盘，避免未点保存导致音质选择丢失。</summary>
    public void Persist() => SaveAndNotify(false);

    /// <summary>按定时模式启用对应输入框（时刻 / 倒计时）。</summary>
    private void RefreshTimerEnabled()
    {
        string mode = _timerModeBox.SelectedItem?.ToString() ?? "关闭";
        _timerActionBox.IsEnabled = mode != "关闭";
        _timerClockBox.IsEnabled = mode == "定时时刻";
        _timerCountBox.IsEnabled = mode == "倒计时";
        _timerSongsBox.IsEnabled = mode == "播放n首";
    }

    /// <summary>恢复出厂默认：重置模型、回显控件、保存并通知主窗刷新。</summary>
    private void RestoreDefaults()
    {
        _settings.ResetDefaults();
        _dlDir = "";
        _cacheDir = "";
        _lyricDir = "";
        _artistDir = "";
        ApplyDefaultsToControls();
        SkinManager.Apply(_settings.皮肤方案);
        SettingsStore.Save(_settings);
        SettingsSaved?.Invoke(_settings);
    }

    /// <summary>把控件回显为出厂默认值（ItemsSource 已在构造初始化，此处仅回填值）。</summary>
    private void ApplyDefaultsToControls()
    {
        _titleBox.Text = _settings.标题;
        _modeBox.SelectedItem = _settings.播放模式;
        _autoPageBox.IsChecked = _settings.自动进播放页 != "否";
        _titleBarBox.IsChecked = _settings.原生标题栏 != "否";
        _skinOpenBtn.Content = CurrentSkinName();
        SyncTitleBarToggle();
        _volumeSlider.Value = int.TryParse(_settings.音量, out int v) ? v : 80;
        _volumeText.Text = $"{(int)_volumeSlider.Value}%";
        _autoStartBox.IsChecked = _settings.开机自启动 == "是";
        _startMethodBox.SelectedItem = _settings.自启动方式;
        _autoPlayBox.IsChecked = _settings.自动播放歌曲 == "是";
        _shellMenuBox.IsChecked = _settings.资源管理器菜单 != "否";
        _shellEditBtn.IsEnabled = _shellMenuBox.IsChecked == true;
        if (ClassicContextMenu.IsWindows11)
        {
            _suppressClassicEvent = true;
            _classicMenuBox.IsChecked = ClassicContextMenu.IsEnabled();
            _suppressClassicEvent = false;
        }
        _namingBox.SelectedItem = _settings.下载命名;
        _dlQualityBox.SelectedItem = AudioQuality.Normalize(_settings.下载音质);
        _dlDirLabel.Text = DescribeDownloadDir(_dlDir);
        _lyricShowBox.IsChecked = _settings.歌词显示 == "是";
        _lyricFontBox.SelectedItem = _settings.歌词字体;
        _lyricSizeBox.SelectedItem = _settings.歌词字号;
        var scheme = PlayerSettings.LyricColorSchemes
            .FirstOrDefault(s => s.From == _settings.歌词颜色起 && s.To == _settings.歌词颜色止);
        _lyricColorBox.SelectedItem = scheme.Name;
        _lyricOpacityBox.SelectedItem = _settings.歌词透明度;
        _lyricLockBox.IsChecked = _settings.歌词锁定 == "是";
        _lyricOrientBox.SelectedItem = _settings.歌词方向;
        _lyricTopBox.IsChecked = _settings.歌词置顶 != "否";
        _npLyricFontBox.SelectedItem = _settings.播放页歌词字体;
        _npLyricSizeBox.SelectedItem = _settings.播放页歌词字号;
        var npScheme = PlayerSettings.LyricColorSchemes
            .FirstOrDefault(s => s.From == _settings.播放页歌词颜色起 && s.To == _settings.播放页歌词颜色止);
        _npLyricColorBox.SelectedItem = npScheme.Name ?? PlayerSettings.LyricColorSchemes[0].Name;
        _npLyricOpacityBox.SelectedItem = _settings.播放页歌词透明度;
        _timerModeBox.SelectedItem = _settings.定时模式;
        _timerActionBox.SelectedItem = _settings.定时动作;
        _timerClockBox.Text = _settings.定时时刻;
        _timerCountBox.Text = _settings.倒计时分钟;
        _timerSongsBox.Text = _settings.播放首数;
        _renderBox.SelectedItem = _settings.渲染模式;
        _hwBackendBox.SelectedItem = _settings.硬件加速后端;
        _audioDeviceBox.SelectedItem = ResolveAudioDeviceItem(_audioDeviceBox.ItemsSource as List<AudioDevices.Device> ?? new(), _settings.音频设备);
        _cacheDirLabel.Text = DescribeDir(_cacheDir, Paths.OnlineCacheDir);
        _lyricDirLabel.Text = DescribeDir(_lyricDir, Paths.LyricDir);
        _artistDirLabel.Text = DescribeDir(_artistDir, Paths.ArtistDir);
        _fadeBox.Text = _settings.淡入淡出毫秒;
        _playQualityBox.SelectedItem = AudioQuality.Normalize(_settings.播放音质);
        _cacheLimitBox.SelectedItem = _settings.缓存限制;
        _cacheMaxBox.Text = _settings.缓存上限MB;
        RefreshCacheMaxEnabled();
        RefreshTimerEnabled();
        _startMethodBox.IsEnabled = _autoStartBox.IsChecked == true;
    }

    /// <summary>当前生效皮肤显示名。</summary>
    private static string CurrentSkinName() => SkinManager.Current?.Name ?? BuiltinSkins.All[0].Name;

    /// <summary>当前皮肤是否强制隐藏原生标题栏（Mac / Win7 走自绘标题栏）。</summary>
    private static bool IsTitleBarForcedHidden() =>
        SkinManager.Current?.Material is { } m &&
        (string.Equals(m, "macos", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(m, "win7", StringComparison.OrdinalIgnoreCase));

    /// <summary>按当前皮肤同步原生标题栏开关：强制隐藏皮肤禁用并强制关，其余皮肤恢复可用与设置值。</summary>
    private void SyncTitleBarToggle()
    {
        if (IsTitleBarForcedHidden())
        {
            _titleBarBox.IsEnabled = false;
            _titleBarBox.IsChecked = false;
        }
        else
        {
            _titleBarBox.IsEnabled = true;
            _titleBarBox.IsChecked = _settings.原生标题栏 != "否";
        }
    }

    /// <summary>弹出卡片式皮肤预览窗；选中即换肤并持久化皮肤 id。</summary>
    private async Task OpenSkinPicker()
    {
        await SkinPickerDialog.Show(this, SkinManager.Current.Id, theme =>
        {
            SkinManager.Apply(theme.Id);
            _settings.皮肤方案 = theme.Id;
            // 从 Mac/Win7 等自绘标题栏皮肤切回普通皮肤时，原生标题栏恢复开启
            if (!IsTitleBarForcedHidden()) _settings.原生标题栏 = "是";
            SettingsStore.Save(_settings);
            _skinOpenBtn.Content = theme.Name;
            SyncTitleBarToggle();
        });
    }

    /// <summary>选择下载保存目录；留空时由 ResolveDownloadDir 回退到系统音乐文件夹。</summary>
    private async Task PickDownloadFolderAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = "选择下载保存目录",
        });
        if (folders.Count == 0) return;
        _dlDir = folders[0].Path.LocalPath;
        _dlDirLabel.Text = DescribeDownloadDir(_dlDir);
    }

    /// <summary>通用目录选择器，返回选中目录路径；取消返回 null。</summary>
    private async Task<string?> PickFolderAsync(string title)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = false,
            Title = title,
        });
        return folders.Count == 0 ? null : folders[0].Path.LocalPath;
    }

    /// <summary>构造目录行：路径文本 + 选择目录 / 恢复默认按钮。</summary>
    private StackPanel BuildDirPanel(string labelText, TextBlock label, Func<Task<string?>> pick,
        Action<string> apply, Action reset)
    {
        label.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(MakeRow(labelText, label));
        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Avalonia.Thickness(90, 0, 0, 0),
        };
        var pickBtn = new Button { Content = "选择目录", Classes = { "FlatButton" }, Height = 30, MinWidth = 80 };
        pickBtn.Click += async (_, _) => { var p = await pick(); if (p is not null) apply(p); };
        var resetBtn = new Button { Content = "恢复默认", Classes = { "FlatButton" }, Height = 30, MinWidth = 80 };
        resetBtn.Click += (_, _) => reset();
        btns.Children.Add(pickBtn);
        btns.Children.Add(resetBtn);
        panel.Children.Add(btns);
        return panel;
    }

    /// <summary>目录展示文本：空值回显默认目录。</summary>
    private static string DescribeDir(string dir, string defaultDir) =>
        string.IsNullOrWhiteSpace(dir) ? $"默认：{defaultDir}" : dir;

    /// <summary>缓存上限输入框仅在“限制”模式下启用。</summary>
    private void RefreshCacheMaxEnabled() =>
        _cacheMaxBox.IsEnabled = _cacheLimitBox.SelectedItem?.ToString() == "限制";

    /// <summary>按步长调整缓存上限（MB），下限 2048。</summary>
    private void BumpCacheMax(int delta)
    {
        int cur = int.TryParse(_cacheMaxBox.Text?.Trim(), out var n) ? n : 2048;
        _cacheMaxBox.Text = Math.Max(2048, cur + delta).ToString();
    }

    /// <summary>清空在线播放缓存目录下的文件与子目录（缓存可再生），按钮短暂反馈“已清空”。</summary>
    private void ClearOnlineCache(Button btn)
    {
        try
        {
            var dir = _settings.ResolveCacheDir();
            if (Directory.Exists(dir))
            {
                foreach (var f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); } catch { }
                }
                foreach (var d in Directory.GetDirectories(dir))
                {
                    try { Directory.Delete(d, true); } catch { }
                }
            }
            btn.Content = "已清空";
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) => { btn.Content = "清空缓存"; timer.Stop(); };
            timer.Start();
        }
        catch (Exception ex)
        {
            AppLog.Warn("清空在线缓存失败", ex);
        }
    }

    /// <summary>整数规范化：解析失败越界回退默认值，夹到 [min, max]。</summary>
    private static string NormalizeInt(string? text, string fallback, int min, int max)
    {
        if (int.TryParse((text ?? "").Trim(), out var n))
            return Math.Clamp(n, min, max).ToString();
        return fallback;
    }

    /// <summary>缓存上限规范化：至少 2048MB。</summary>
    private static string NormalizeCacheMax(string? text) =>
        int.TryParse((text ?? "").Trim(), out var n) ? Math.Max(2048, n).ToString() : "2048";

    /// <summary>按已保存的设备序号匹配下拉项；未命中回退系统默认。</summary>
    private static AudioDevices.Device? ResolveAudioDeviceItem(List<AudioDevices.Device> items, string? deviceNumber)
    {
        if (!string.IsNullOrWhiteSpace(deviceNumber))
        {
            var hit = items.FirstOrDefault(i => i.Number.ToString() == deviceNumber);
            if (hit is not null) return hit;
        }
        return items.FirstOrDefault(i => i.Number == -1) ?? items[0];
    }

    /// <summary>从下拉项解析设备序号；系统默认（-1）返回空串。</summary>
    private static string SelectedAudioDeviceNumber(AudioDevices.Device? item)
    {
        if (item is null) return "";
        return item.Number == -1 ? "" : item.Number.ToString();
    }

    /// <summary>时刻规范化：合法 HH:mm 返回规范格式，否则回退默认值。</summary>
    private static string NormalizeClock(string? text, string fallback)
    {
        if (TimeSpan.TryParse((text ?? "").Trim(), out var t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1))
            return t.ToString(@"hh\:mm");
        return fallback;
    }

    /// <summary>倒计时分钟规范化：正整数 1-1440，否则回退默认值。</summary>
    private static string NormalizeCount(string? text, string fallback)
    {
        if (double.TryParse((text ?? "").Trim(), out var n) && n > 0)
            return Math.Clamp((int)Math.Round(n), 1, 1440).ToString();
        return fallback;
    }

    /// <summary>开关状态映射为"是/否"。</summary>
    private static string YesNo(bool? on) => on == true ? "是" : "否";

    /// <summary>把桌面歌词分组滚动到可视区（由歌词窗“更多设置”唤起时定位）。</summary>
    public void FocusLyricGroup() => _lyricGroup?.BringIntoView();

    public void FocusTimerGroup() => _timerGroup?.BringIntoView();

    /// <summary>外部关闭歌词窗后，回显“显示歌词”开关为关。</summary>
    public void RefreshLyricShowToggle() => _lyricShowBox.IsChecked = false;

    /// <summary>下载位置展示文本：空值说明并回显系统音乐文件夹路径。</summary>
    private static string DescribeDownloadDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            string my = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            return $"系统音乐文件夹（默认）：{my}";
        }
        return dir;
    }

    /// <summary>构造分组卡片（标题 + 行列表）；twoColumn 时行按左右两列排布。</summary>
    private Control MakeGroup(string title, IEnumerable<Control> rows, bool twoColumn = false)
    {
        Control content;
        if (twoColumn)
        {
            var rowList = rows.ToList();
            int rowCount = (rowList.Count + 1) / 2;
            var rowDefinitions = new RowDefinitions();
            for (int k = 0; k < rowCount; k++)
                rowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,*"),
                RowDefinitions = rowDefinitions,
                ColumnSpacing = 16,
                RowSpacing = 10,
                Margin = new Avalonia.Thickness(14, 10),
            };
            int i = 0;
            foreach (var r in rowList)
            {
                Grid.SetRow(r, i / 2);
                Grid.SetColumn(r, i % 2);
                grid.Children.Add(r);
                i++;
            }
            content = grid;
        }
        else
        {
            var panel = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(14, 10) };
            foreach (var r in rows) panel.Children.Add(r);
            content = panel;
        }
        var border = new Border
        {
            Background = ThemePalette.GetBrush(ThemeToken.GroupBack),
            BorderBrush = ThemePalette.GetBrush(ThemeToken.Border),
            BorderThickness = new Avalonia.Thickness(1),
            CornerRadius = new Avalonia.CornerRadius(6),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 13,
                        Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
                    },
                    content,
                },
            },
        };
        _groups.Add(border);
        return border;
    }

    /// <summary>构造"标签 + 控件"行（标签固定宽 90）。</summary>
    private static Control MakeRow(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*") };
        var lab = new TextBlock
        {
            Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        Grid.SetColumn(control, 1);
        grid.Children.Add(lab);
        grid.Children.Add(control);
        return grid;
    }
}
