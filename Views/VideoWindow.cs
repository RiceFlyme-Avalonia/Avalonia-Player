using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Player.Core;
using Player.Core.Models;
using Player.Core.Player;
using Player.Core.Skin;
using System.Runtime.InteropServices;

namespace Player.Views;

/// <summary>
/// 独立视频播放窗：承载视频画面与全套控制（播放/暂停、进度、音量、上一部/下一部、全屏），
/// 支持快捷键。窗口不可最大化，但可关闭；关闭分两种路径——
/// 直接关闭由主窗判定为丢弃进度；由主窗程序化关闭（切去播歌曲）不触发 <see cref="DirectClosed"/>。
/// </summary>
public sealed class VideoWindow : Window
{
    private readonly VideoPlayer _player = VideoPlayer.Instance;

    private readonly Image _image;
    private WriteableBitmap? _bitmap;
    private readonly Button _prevBtn;
    private readonly Button _playBtn;
    private readonly Button _nextBtn;
    private readonly Button _fullscreenBtn;
    private readonly ScrubBar _seekBar;
    private readonly ScrubBar _volBar;
    private readonly TextBlock _timeLabel;
    private readonly TextBlock _volText;
    private readonly TextBlock _titleLabel;

    private bool _seeking;
    private bool _isFullscreen;
    private string _renderMode = "适应";

    /// <summary>待起播视频：布局就绪后再交引擎起播。</summary>
    private VideoTrack? _pendingTrack;

    /// <summary>主窗在程序化关闭前置位：true 表示本次关闭由主窗发起，不视为直接关闭。</summary>
    public bool ProgrammaticClose { get; set; }

    /// <summary>由主窗挂接所属窗口（Owner 为受保护 setter，经此方法设置以居中于主窗）。</summary>
    public void AttachOwner(Window owner) => Owner = owner;

    /// <summary>请求播放：等布局就绪后再交引擎起播。</summary>
    public void RequestPlay(VideoTrack track)
    {
        _pendingTrack = track;
        _ = PlayPendingWhenReadyAsync();
    }

    private async Task PlayPendingWhenReadyAsync()
    {
        await Task.Delay(120);
        if (_pendingTrack is null) return;
        var track = _pendingTrack;
        _pendingTrack = null;
        VideoPlayer.Instance.Play(track);
    }

    /// <summary>用户直接点关闭（或系统关闭）时触发；程序化关闭不触发。</summary>
    public event Action? DirectClosed;

    private readonly Action<bool> _stateHandler;
    private readonly Action<VideoTrack?> _currentHandler;
    private readonly Action<TimeSpan, TimeSpan> _positionHandler;
    private readonly Action<int> _volumeHandler;
    private readonly Action<VideoFrame> _frameHandler;

    public VideoWindow()
    {
        Title = "视频播放";
        Width = 960;
        Height = 560;
        MinWidth = 640;
        MinHeight = 360;
        CanResize = true;
        CanMaximize = false;                 // 不可最大化，可关闭
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei");

        // ---------- 画面 ----------
        _renderMode = SettingsStore.Load().渲染模式;
        _image = new Image { Stretch = MapStretch(_renderMode) };

        // ---------- 控制按钮 ----------
        _prevBtn = MakeButton(IconFont.Previous, 36, 30, 14);
        _playBtn = MakeButton(IconFont.Play, 40, 34, 16);
        _nextBtn = MakeButton(IconFont.Next, 36, 30, 14);
        _prevBtn.Click += (_, _) => _player.Previous();
        _playBtn.Click += (_, _) => _player.TogglePause();
        _nextBtn.Click += (_, _) => _player.Next();

        // ---------- 进度条 + 时间 ----------
        _seekBar = new ScrubBar { Height = 24, VerticalAlignment = VerticalAlignment.Center };
        _seekBar.SeekStarted += _ => _seeking = true;
        _seekBar.SeekCompleted += ratio => { _seeking = false; _player.SeekRatio((float)ratio); };
        _timeLabel = new TextBlock
        {
            Width = 96, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Right,
        };

        // ---------- 音量 ----------
        _volBar = new ScrubBar { Width = 110, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        _volBar.SeekDelta += ratio => _player.SetVolume((int)Math.Round(ratio * 100.0));
        _volText = new TextBlock
        {
            Width = 40, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
            TextAlignment = TextAlignment.Right,
        };

        // ---------- 全屏 ----------
        _fullscreenBtn = MakeButton("⛶", 36, 30, 14);
        _fullscreenBtn.Click += (_, _) => ToggleFullscreen();

        // 左侧：上一部 / 播放暂停 / 下一部 + 通宽进度条 + 时间；网格让进度条占满剩余宽度
        var seekPanel = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto") };
        Grid.SetColumn(_prevBtn, 0);
        Grid.SetColumn(_playBtn, 1);
        Grid.SetColumn(_nextBtn, 2);
        Grid.SetColumn(_seekBar, 3);
        Grid.SetColumn(_timeLabel, 4);
        seekPanel.Children.Add(_prevBtn);
        seekPanel.Children.Add(_playBtn);
        seekPanel.Children.Add(_nextBtn);
        seekPanel.Children.Add(_seekBar);
        seekPanel.Children.Add(_timeLabel);

        var volRow = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { _volBar, _volText, _fullscreenBtn },
        };
        var controlBar = new DockPanel { Margin = new Thickness(12, 4) };
        DockPanel.SetDock(volRow, Dock.Right);
        controlBar.Children.Add(volRow);
        controlBar.Children.Add(seekPanel);

        _titleLabel = new TextBlock
        {
            Margin = new Thickness(12, 6, 0, 0), FontSize = 12,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(_titleLabel, 0);
        Grid.SetRow(_image, 1);
        Grid.SetRow(controlBar, 2);
        root.Children.Add(_titleLabel);
        root.Children.Add(_image);
        root.Children.Add(controlBar);
        Content = root;

        BuildRenderMenu();

        // ---------- 状态订阅 ----------
        _stateHandler = playing => Dispatcher.UIThread.Post(UpdatePlayButton);
        _currentHandler = t => Dispatcher.UIThread.Post(() => UpdateTitle(t));
        _positionHandler = (cur, len) => Dispatcher.UIThread.Post(() => UpdateProgress(cur, len));
        _volumeHandler = v => Dispatcher.UIThread.Post(RefreshVolume);
        _frameHandler = frame => Dispatcher.UIThread.Post(() => RenderFrame(frame));
        _player.PlayingStateChanged += _stateHandler;
        _player.CurrentChanged += _currentHandler;
        _player.PositionChanged += _positionHandler;
        _player.VolumeChanged += _volumeHandler;
        _player.FrameReady += _frameHandler;

        Closed += OnClosed;
        Opened += (_, _) =>
        {
            UpdateTitle(_player.Current);
            UpdatePlayButton();
            RefreshVolume();
        };
    }

    // ---------- 画面渲染模式 ----------

    /// <summary>应用渲染模式（适应 / 填充 / 拉伸 / 原始）。</summary>
    public void ApplyRenderMode(string mode)
    {
        _renderMode = PlayerSettings.KnownRenderModes.Contains(mode) ? mode : "适应";
        _image.Stretch = MapStretch(_renderMode);
    }

    private static Stretch MapStretch(string mode) => mode switch
    {
        "填充" => Stretch.UniformToFill,
        "拉伸" => Stretch.Fill,
        "原始" => Stretch.None,
        _ => Stretch.Uniform,
    };

    /// <summary>构造画面右键菜单：渲染模式切换。</summary>
    private void BuildRenderMenu()
    {
        var menu = new ContextMenu();
        var group = new MenuItem { Header = "渲染模式" };
        var items = new List<(MenuItem Item, string Mode)>();
        foreach (var mode in PlayerSettings.KnownRenderModes)
        {
            var item = new MenuItem { Header = mode };
            var captured = mode;
            item.Click += (_, _) =>
            {
                ApplyRenderMode(captured);
                var s = SettingsStore.Load();
                s.渲染模式 = captured;
                SettingsStore.Save(s);
            };
            items.Add((item, captured));
            group.Items.Add(item);
        }
        menu.Opening += (_, _) =>
        {
            foreach (var (mi, m) in items)
                mi.Icon = m == _renderMode ? CheckGlyph() : null;
        };
        menu.Items.Add(group);
        _image.ContextMenu = menu;
    }

    private static TextBlock CheckGlyph() => new()
    {
        Text = "✓",
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
    };

    // ---------- 画面渲染 ----------

    private void RenderFrame(VideoFrame frame)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Bgra.Length == 0) return;

        if (_bitmap is null || _bitmap.PixelSize.Width != frame.Width || _bitmap.PixelSize.Height != frame.Height)
        {
            _bitmap = new WriteableBitmap(
                new PixelSize(frame.Width, frame.Height),
                new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        using var locked = _bitmap.Lock();
        int srcStride = frame.Width * 4;
        int dstStride = locked.RowBytes;
        if (dstStride == srcStride)
        {
            Marshal.Copy(frame.Bgra, 0, locked.Address, frame.Bgra.Length);
        }
        else
        {
            // 目标行字节带 padding：逐行拷贝
            for (int y = 0; y < frame.Height; y++)
            {
                IntPtr rowDst = IntPtr.Add(locked.Address, y * dstStride);
                Marshal.Copy(frame.Bgra, y * srcStride, rowDst, srcStride);
            }
        }
        _image.Source = _bitmap;
    }

    // ---------- 控制 ----------

    private static Button MakeButton(string glyph, double width, double height, double fontSize) => new()
    {
        Content = glyph,
        Classes = { "VideoCtrl" },
        Width = width,
        Height = height,
        FontFamily = new FontFamily(IconFont.Family),
        FontSize = fontSize,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private void UpdatePlayButton() =>
        _playBtn.Content = _player.IsPlaying ? IconFont.Pause : IconFont.Play;

    private void UpdateTitle(VideoTrack? t)
    {
        Title = t?.Title ?? "视频播放";
        _titleLabel.Text = t?.Title ?? "";
    }

    private void UpdateProgress(TimeSpan cur, TimeSpan len)
    {
        if (cur < TimeSpan.Zero) cur = TimeSpan.Zero;
        if (len < TimeSpan.Zero) len = TimeSpan.Zero;

        // 引擎尚未解析出总时长（在线流常见）时，回退到曲目已持久化时长，避免进度条按 0 长度计算
        if (len <= TimeSpan.Zero && _player.Current is { Duration.Ticks: > 0 } fallback)
            len = fallback.Duration;

        if (!_seeking && len > TimeSpan.Zero)
            _seekBar.Value = Math.Clamp(cur.TotalMilliseconds / len.TotalMilliseconds, 0, 1);
        _timeLabel.Text = $"{SongTrack.FormatDuration(cur)} / {SongTrack.FormatDuration(len)}";
    }

    private void RefreshVolume()
    {
        int v = _player.Volume;
        _volBar.Value = v / 100.0;
        _volText.Text = $"{v}%";
    }

    /// <summary>窗内全屏切换：本窗在普通窗口与全屏之间切换，不另开宿主。</summary>
    public void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        WindowState = _isFullscreen ? WindowState.FullScreen : WindowState.Normal;
    }

    // ---------- 快捷键 ----------

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Space:
                _player.TogglePause();
                e.Handled = true;
                break;
            case Key.Left:
                _player.SeekBy(-5000);
                e.Handled = true;
                break;
            case Key.Right:
                _player.SeekBy(5000);
                e.Handled = true;
                break;
            case Key.Up:
                _player.ChangeVolume(5);
                e.Handled = true;
                break;
            case Key.Down:
                _player.ChangeVolume(-5);
                e.Handled = true;
                break;
            case Key.F:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case Key.Escape:
                if (_isFullscreen) ToggleFullscreen();
                e.Handled = true;
                break;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _player.PlayingStateChanged -= _stateHandler;
        _player.CurrentChanged -= _currentHandler;
        _player.PositionChanged -= _positionHandler;
        _player.VolumeChanged -= _volumeHandler;
        _player.FrameReady -= _frameHandler;
        if (!ProgrammaticClose) DirectClosed?.Invoke();
    }
}
