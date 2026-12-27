using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Player.Core.Models;
using Player.Core.Player;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 托盘自定义弹出控制条：复刻参考图的紧凑卡片——
/// 上一首 / 播放-暂停 / 下一首 横排按钮 + 当前歌名 + 喇叭分级图标与音量滑块。
/// 原生托盘菜单无法内嵌按钮与滑块，故用独立无边框 Avalonia 窗体承载；
/// 失焦、Esc 或再次点击托盘图标时关闭。状态全部订阅 <see cref="VlcPlayer"/> 事件驱动。
/// </summary>
public sealed class TrayControlPopup : Window
{
    private readonly VlcPlayer _player = VlcPlayer.Instance;
    private readonly VideoPlayer _video = VideoPlayer.Instance;

    private readonly Button _prevBtn;
    private readonly Button _playBtn;
    private readonly Button _nextBtn;
    private readonly Button _speakerBtn;
    private readonly Button _homeBtn;
    private readonly Button _settingsBtn;
    private readonly Button _lyricLockBtn;
    private readonly Button _exitBtn;
    private readonly TextBlock _songLabel;
    private readonly TextBlock _volText;
    private readonly ScrubBar _volBar;

    private readonly Action<bool> _stateHandler;
    private readonly Action<SongTrack?> _songHandler;
    private readonly Action<int> _volumeHandler;
    private readonly Action<bool> _videoStateHandler;
    private readonly Action<VideoTrack?> _videoCurrentHandler;

    /// <summary>请求显示主窗口（由主窗订阅处理）。</summary>
    public event Action? RequestShowMain;
    /// <summary>请求打开设置页（由主窗订阅处理）。</summary>
    public event Action? RequestSettings;
    /// <summary>请求退出程序（由主窗订阅处理）。</summary>
    public event Action? RequestExit;
    /// <summary>请求切换桌面歌词锁定状态（由主窗订阅处理）。</summary>
    public event Action? RequestToggleLyricLock;

    /// <summary>失焦延迟关闭计时器：避免点托盘图标时“先失焦自动关、Clicked 又重开”的切换竞争。</summary>
    private DispatcherTimer? _deactivateTimer;

    public TrayControlPopup()
    {
        Title = "播放控制";
        Width = 264;
        Height = 216;
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Microsoft YaHei");
        Background = Brushes.Transparent;
        // 玻璃材质走亚克力/模糊降级链（与主窗一致）；纯色皮肤不启用透明叠层
        TransparencyLevelHint = ThemePalette.IsGlass
            ? new[]
            {
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.Blur,
                WindowTransparencyLevel.Transparent,
            }
            : Array.Empty<WindowTransparencyLevel>();

        // ---------- 控制按钮排 ----------
        _prevBtn = MakeControlButton("⏮️", 40, 40, 18);
        _playBtn = MakeControlButton("▶️", 48, 48, 22);
        _nextBtn = MakeControlButton("⏭️", 40, 40, 18);
        var controlRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 30,
            Children = { _prevBtn, _playBtn, _nextBtn },
        };

        // ---------- 当前歌名 ----------
        _songLabel = new TextBlock
        {
            Text = "暂无播放",
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };

        // ---------- 音量行：喇叭分级图标 + 滑块 + 百分比 ----------
        _speakerBtn = MakeControlButton("🔊", 34, 34, 15);
        _volBar = new ScrubBar { Width = 130, VerticalAlignment = VerticalAlignment.Center };
        _volText = new TextBlock
        {
            Width = 36,
            FontSize = 11,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        var volumeRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 10,
            Children = { _speakerBtn, _volBar, _volText },
        };

        // ---------- 底部操作行：主界面 / 歌词锁 / 设置 / 退出程序 ----------
        _homeBtn = MakeActionButton("主界面");
        _settingsBtn = MakeActionButton("设置");
        _lyricLockBtn = MakeActionButton("歌词锁");
        _exitBtn = MakeActionButton("退出");
        var separator = new Border
        {
            Height = 1,
            Background = ThemePalette.GetBrush(ThemeToken.Border),
            Margin = new Thickness(2, 2, 2, 0),
        };
        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
            Children = { _homeBtn, _lyricLockBtn, _settingsBtn, _exitBtn },
        };

        var panel = new StackPanel { Spacing = 12, Children = { controlRow, _songLabel, volumeRow, separator, actionRow } };
        var root = new Border
        {
            Background = FrostedBackground(),
            BorderBrush = ThemePalette.GetBrush(ThemeToken.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 14),
            Child = panel,
        };
        Content = root;

        // ---------- 交互接线 ----------
        // 上一首/播放暂停/下一部：优先控制正在播放的视频，否则控制音乐
        _prevBtn.Click += (_, _) => ActivePrev();
        _nextBtn.Click += (_, _) => ActiveNext();
        _playBtn.Click += (_, _) => ActiveTogglePause();
        _speakerBtn.Click += (_, _) => { _player.ToggleMute(); RefreshVolume(); };

        // 底部操作行：仅对外发请求，具体唤回/退出逻辑由主窗订阅
        _homeBtn.Click += (_, _) => RequestShowMain?.Invoke();
        _settingsBtn.Click += (_, _) => RequestSettings?.Invoke();
        _lyricLockBtn.Click += (_, _) => RequestToggleLyricLock?.Invoke();
        _exitBtn.Click += (_, _) => RequestExit?.Invoke();

        // 拖动/点击实时生效，释放时落盘保存
        _volBar.SeekDelta += ratio =>
        {
            int v = (int)Math.Round(ratio * 100.0);
            _player.SetVolume(v);
            RefreshVolume();
        };
        _volBar.SeekCompleted += ratio =>
        {
            int v = (int)Math.Round(ratio * 100.0);
            _player.SetVolumePersisted(v);
        };

        // ---------- 引擎状态订阅（回 UI 线程刷新） ----------
        _stateHandler = playing => Dispatcher.UIThread.Post(UpdatePlayButton);
        _songHandler = t => Dispatcher.UIThread.Post(() => UpdateSong(t));
        _volumeHandler = v => Dispatcher.UIThread.Post(RefreshVolume);
        _player.PlayingStateChanged += _stateHandler;
        _player.CurrentChanged += _songHandler;
        _player.VolumeChanged += _volumeHandler;

        // 视频引擎状态联动：标题/播放图标跟随当前活动媒体
        _videoStateHandler = _ => Dispatcher.UIThread.Post(UpdatePlayButton);
        _videoCurrentHandler = t => Dispatcher.UIThread.Post(UpdateActiveLabel);
        _video.PlayingStateChanged += _videoStateHandler;
        _video.CurrentChanged += _videoCurrentHandler;

        // 失焦延迟关闭（托盘点击会先抢激活，延迟内由托盘切换逻辑抢先关闭/重开）；Esc 即时关闭
        Deactivated += (_, _) =>
        {
            _deactivateTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _deactivateTimer.Tick -= OnDeactivateClose;
            _deactivateTimer.Tick += OnDeactivateClose;
            _deactivateTimer.Start();
        };
        Activated += (_, _) => _deactivateTimer?.Stop();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) =>
        {
            _deactivateTimer?.Stop();
            _player.PlayingStateChanged -= _stateHandler;
            _player.CurrentChanged -= _songHandler;
            _player.VolumeChanged -= _volumeHandler;
            _video.PlayingStateChanged -= _videoStateHandler;
            _video.CurrentChanged -= _videoCurrentHandler;
        };

        Opened += (_, _) =>
        {
            PositionNearTray();
            Refresh();
        };
    }

    /// <summary>创建透明底圆形控制按钮（悬停走 GhostButton 皮肤令牌）。</summary>
    private static Button MakeControlButton(string glyph, double width, double height, double fontSize) => new()
    {
        Content = glyph,
        Classes = { "GhostButton" },
        Width = width,
        Height = height,
        FontSize = fontSize,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    /// <summary>创建底部操作行文字按钮：等宽、11 号字，悬停走 GhostButton 皮肤令牌。</summary>
    private static Button MakeActionButton(string text) => new()
    {
        Content = text,
        Classes = { "GhostButton" },
        Width = 52,
        Height = 30,
        FontSize = 11,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    /// <summary>失焦计时到期：仍未激活则关闭（托盘切换抢先 Close 后此处为空操作）。</summary>
    private void OnDeactivateClose(object? sender, EventArgs e)
    {
        _deactivateTimer?.Stop();
        if (!IsActive) Close();
    }

    /// <summary>打开时从引擎全量刷新一次，保证与播放页/托盘菜单状态一致。</summary>
    public void Refresh()
    {
        UpdateActiveLabel();
        UpdatePlayButton();
        RefreshVolume();
    }

    /// <summary>刷新歌名展示：无曲目显示“暂无播放”。</summary>
    private void UpdateSong(SongTrack? t)
    {
        _songLabel.Text = DescribeSong(t);
    }

    /// <summary>当前是否有视频在播放（视频引擎已加载当前项即视为视频活动）。</summary>
    private bool IsVideoActive => _video.Current is not null;

    private void ActivePrev() { if (IsVideoActive) _video.Previous(); else _player.Previous(); }
    private void ActiveNext() { if (IsVideoActive) _video.Next(); else _player.Next(); }
    private void ActiveTogglePause() { if (IsVideoActive) _video.TogglePause(); else _player.TogglePause(); }

    /// <summary>刷新标题：优先显示正在播放的视频名，否则显示歌名。</summary>
    private void UpdateActiveLabel()
    {
        _songLabel.Text = IsVideoActive ? DescribeVideo(_video.Current) : DescribeSong(_player.Current);
    }

    /// <summary>刷新播放/暂停图标（跟随当前活动媒体）。</summary>
    private void UpdatePlayButton()
    {
        bool playing = IsVideoActive ? _video.IsPlaying : _player.IsPlaying;
        _playBtn.Content = playing ? "⏸️" : "▶️";
    }

    /// <summary>刷新音量滑块、喇叭分级图标与百分比文字。</summary>
    private void RefreshVolume()
    {
        int v = _player.Volume;
        _volBar.Value = v / 100.0;
        _speakerBtn.Content = SpeakerIcon(v);
        _volText.Text = $"{v}%";
    }

    /// <summary>按音量分级取喇叭 emoji：静音 🔇 / 低 🔈 / 中 🔉 / 高 🔊。</summary>
    private static string SpeakerIcon(int volume) => volume switch
    {
        <= 0 => "🔇",
        <= 33 => "🔈",
        <= 66 => "🔉",
        _ => "🔊",
    };

    /// <summary>歌名展示文本：无歌手仅歌名，否则“歌名 - 歌手”。</summary>
    private static string DescribeSong(SongTrack? t) =>
        t is null || string.IsNullOrWhiteSpace(t.Title)
            ? "暂无播放"
            : string.IsNullOrWhiteSpace(t.Artist) ? t.Title : $"{t.Title} - {t.Artist}";

    /// <summary>视频名展示文本：无视频显示“暂无播放”。</summary>
    private static string DescribeVideo(VideoTrack? t) =>
        t is null || string.IsNullOrWhiteSpace(t.Title) ? "暂无播放" : t.Title;

    /// <summary>
    /// 弹窗卡片背景：玻璃材质取玻璃 tint 叠加不透明度形成磨砂层；纯色皮肤回退面板底色。
    /// </summary>
    private static IBrush FrostedBackground()
    {
        if (ThemePalette.IsGlass)
        {
            Color tint = ThemePalette.GetColor(ThemeToken.GlassTint);
            int op = int.TryParse(SkinManager.Current?[ThemeToken.GlassTintOpacity], out var o) ? o : 30;
            byte alpha = (byte)Math.Round(255.0 * Math.Clamp(op, 0, 100) / 100.0);
            return new SolidColorBrush(Color.FromArgb(alpha, tint.R, tint.G, tint.B));
        }
        return ThemePalette.GetBrush(ThemeToken.PanelBack);
    }

    /// <summary>定位到主屏幕工作区右下角（托盘上方），避免被任务栏遮挡。</summary>
    private void PositionNearTray()
    {
        var screen = Screens.Primary ?? Screens.All.FirstOrDefault();
        PixelRect area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        double left = Math.Max(0, area.Right - Width - 12);
        double top = Math.Max(0, area.Bottom - Height - 12);
        Position = new PixelPoint((int)left, (int)top);
    }
}
