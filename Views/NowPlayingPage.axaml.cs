using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Player.Core;
using Player.Core.Download;
using Player.Core.Models;
using Player.Core.NetEase;
using Player.Core.Player;
using Player.Core.Playlist;

namespace Player.Views;

/// <summary>
/// 播放页：歌词（自动高亮滚动）、歌手写真/封面、系统图标控制按钮、正在播放列表。
/// 全部状态通过订阅 <see cref="VlcPlayer"/> 事件驱动，UI 更新统一切回 UI 线程。
/// 播放模式与队列右键菜单均与引擎状态实时联动。
/// </summary>
public sealed partial class NowPlayingPage : UserControl, INotifyPropertyChanged
{
    // Segoe Fluent Icons 字形（统一引用 Core.IconFont，避免散落的错误码位）
    private const string IconPlay = IconFont.Play, IconPause = IconFont.Pause;
    private const string IconRepeat = IconFont.RepeatAll, IconRepeatOne = IconFont.RepeatOne, IconShuffle = IconFont.Shuffle;
    private const string IconVolume = IconFont.Volume, IconMute = IconFont.Mute;

    // ---------- 播放页歌词外观（绑定到 DataTemplate 内歌词文本，随设置持久化） ----------
    public new event PropertyChangedEventHandler? PropertyChanged;

    private double _npLyricFontSize = 14;
    /// <summary>播放页歌词主词字号。</summary>
    public double NpLyricFontSize
    {
        get => _npLyricFontSize;
        set { if (Math.Abs(_npLyricFontSize - value) > 0.01) { _npLyricFontSize = value; Notify(); Notify(nameof(TranslateLyricFontSize)); } }
    }

    /// <summary>翻译行字号（主词字号减 3，下限 9）。</summary>
    public double TranslateLyricFontSize => Math.Max(9, _npLyricFontSize - 3);

    private FontFamily _npLyricFont = new("微软雅黑");
    /// <summary>播放页歌词字体。</summary>
    public FontFamily NpLyricFont
    {
        get => _npLyricFont;
        set { _npLyricFont = value; Notify(); }
    }

    private IBrush _npLyricBrush = Brushes.White;
    /// <summary>播放页歌词颜色。</summary>
    public IBrush NpLyricBrush
    {
        get => _npLyricBrush;
        set { _npLyricBrush = value; Notify(); }
    }

    private double _npLyricOpacity = 1.0;
    /// <summary>播放页歌词不透明度 0-1。</summary>
    public double NpLyricOpacity
    {
        get => _npLyricOpacity;
        set { _npLyricOpacity = value; Notify(); }
    }

    private void Notify([System.Runtime.CompilerServices.CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

    private static readonly string[] Modes = { "顺序播放", "单曲循环", "随机播放" };

    private readonly VlcPlayer _player = VlcPlayer.Instance;
    private bool _seeking;
    private bool _muted;
    private int _lastVolume;
    private ScrollViewer? _lyricScroll;
    private readonly TranslateTransform _queueTransform = new();

    // 歌词居中：记录已居中的行，避免同一行重复写偏移；切回页面/尺寸变化时强制重新居中。
    private int _lastCenteredIndex = -1;
    private bool _lyricRecenterQueued;
    private int _lyricRecenterTries;
    /// <summary>队列列表当前过滤口径（标题/歌手包含）；空串表示不过滤、绑定完整可观察队列。</summary>
    private string _queueFilter = "";

    /// <summary>队列右键“搜索”回调（由 MainWindow 接线，切到在线页搜索）。</summary>
    public Action<string>? SearchRequested;

    /// <summary>请求打开设置页（睡眠按钮定位定时分组）。</summary>
    public Action? OpenSettingsRequested;

    /// <summary>请求切换桌面歌词显示。</summary>
    public Action? ToggleLyricRequested;

    /// <summary>本次右键是否命中队列中的歌曲（空白区为 false），用于阻止空白处弹菜单。</summary>
    private bool _queueRightClickOnItem;

    /// <summary>当前播放器背景样式。</summary>
    private string _playerStyle = "歌手写真";

    /// <summary>波纹动画是否显示。</summary>
    private bool _waveOn;

    /// <summary>曲线波形流动相位（每次重绘递增，形成连续起伏）。</summary>
    private double _wavePhase;

    /// <summary>最近一次音频电平（窗口尺寸变化时用它重绘，保证形状数量随宽度刷新）。</summary>
    private float _lastWaveLevel;

    /// <summary>当前歌手写真多张（轮播用）。</summary>
    private List<Bitmap> _artistPhotos = new();
    /// <summary>写真轮播当前索引。</summary>
    private int _photoIndex;
    /// <summary>写真轮播定时器（多张图片轮流显示）。</summary>
    private DispatcherTimer? _photoTimer;

    public string CountText => _player.Queue.Count > 0 ? $"队列 {_player.Queue.Count} 首" : "";

    public NowPlayingPage()
    {
        InitializeComponent();

        // 队列浮层用平移控制显隐（固定宽度，arrange 永不归零）
        QueuePanel.RenderTransform = _queueTransform;

        // 队列列表只绑定一次到可观察集合，后续增删由集合自动通知，
        // 不再整体替换/清空 ItemsSource（规避 Avalonia 12.1.5 容器生成器索引越界）
        QueueList.ItemsSource = _player.Queue;

        // ---------- 控制按钮 ----------
        BtnPlay.Click += (_, _) => _player.TogglePause();
        BtnPrev.Click += (_, _) => _player.Previous();
        BtnNext.Click += (_, _) => _player.Next();
        BtnMode.Click += (_, _) => CycleMode();
        BtnMute.Click += (_, _) => ToggleMute();
        BtnLyric.Click += (_, _) => ToggleLyricRequested?.Invoke();
        BtnSpeed.Click += (_, _) => CycleSpeed();
        BtnSleep.Click += (_, _) => OpenSettingsRequested?.Invoke();
        BtnWave.Click += (_, _) => ToggleWave();

        // ---------- 进度条：点击即跳/拖动，释放时实际 seek ----------
        SeekBar.SeekStarted += _ => _seeking = true;
        SeekBar.SeekCompleted += ratio =>
        {
            _seeking = false;
            _player.SeekRatio((float)ratio);
        };

        // ---------- 音量：拖动/点击实时生效，释放时保存 ----------
        var s = SettingsStore.Load();
        _lastVolume = ClampVolume(s.音量);
        VolumeBar.Value = _lastVolume / 100.0;
        VolText.Text = $"{_lastVolume}%";
        // 模式图标以引擎当前模式为准（引擎启动已从设置加载）
        BtnMode.Content = IconForMode(_player.PlayMode);
        _playerStyle = s.播放器样式;
        _waveOn = s.波纹显示 == "是";
        BtnSpeed.Content = "x" + _player.SpeedText;
        ApplyPlayerStyle();
        ApplyArtistOpacity();
        LoadNpLyricAppearance();
        RefreshWaveButton();
        BuildPageContextMenu();
        _player.LevelChanged += level => Dispatcher.UIThread.Post(() => DrawWave(level));
        // 窗口缩放后按新宽度重算形状数量：形状宽度固定，仅随可用宽度增减个数
        WaveCanvas.SizeChanged += (_, _) => { if (_waveOn) DrawWave(_lastWaveLevel); };
        VolumeBar.SeekDelta += ratio =>
        {
            _lastVolume = (int)Math.Round(ratio * 100.0);
            VolText.Text = $"{_lastVolume}%";
            _player.SetVolume(_lastVolume);
        };
        VolumeBar.SeekCompleted += ratio =>
        {
            _lastVolume = (int)Math.Round(ratio * 100.0);
            VolText.Text = $"{_lastVolume}%";
            SaveVolume(_lastVolume);
        };

        // ---------- 正在播放列表：双击切换 ----------
        QueueList.DoubleTapped += (_, _) =>
        {
            if (QueueList.SelectedIndex >= 0) _player.PlayAt(QueueList.SelectedIndex, true);
        };

        // ---------- 队列右键：选中所在行 + 空白区不弹 ----------
        // handledEventsToo=true：ListBox 内部处理 PointerPressed 并标记 Handled，普通 += 会被跳过。
        QueueList.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(QueueList).Properties.IsRightButtonPressed) return;
            _queueRightClickOnItem = false;
            if (e.Source is Visual src)
            {
                var row = src.FindAncestorOfType<ListBoxItem>();
                if (row?.DataContext is SongTrack track)
                {
                    QueueList.SelectedItem = track;
                    _queueRightClickOnItem = true;
                }
            }
        }, RoutingStrategies.Bubble, true);
        var queueMenu = SongMenus.BuildQueue(
            () => QueueList.SelectedItem as SongTrack,
            PlaySelected,
            t => _player.PlayNext(t),
            t => _player.Remove(t),
            OpenLocation,
            DownloadAsync,
            kw => SearchRequested?.Invoke(kw),
            () => _player.ClearQueue(),
            () => TopLevel.GetTopLevel(this) as Window,
            AddToPlaylist,
            () => _player.RestorePreviousQueue(),
            () => _player.HasPreviousQueue);
        QueueList.ContextMenu = queueMenu;
        queueMenu.Opening += (_, e) =>
        {
            if (!_queueRightClickOnItem) e.Cancel = true;
        };

        // ---------- 播放列表收起 / 展开 ----------
        BtnCollapse.Click += (_, _) => SetQueueCollapsed(true);
        BtnExpand.Click += (_, _) => SetQueueCollapsed(false);

        // ---------- 引擎事件 → UI ----------
        _player.CurrentChanged += t => Dispatcher.UIThread.Post(() => OnCurrentChanged(t));
        _player.PlayingStateChanged += playing => Dispatcher.UIThread.Post(() => BtnPlay.Content = playing ? IconPause : IconPlay);
        _player.PlayModeChanged += mode => Dispatcher.UIThread.Post(() => BtnMode.Content = IconForMode(mode));
        _player.PositionChanged += (cur, total) => Dispatcher.UIThread.Post(() => OnPosition(cur, total));
        _player.LyricsLoaded += _ => Dispatcher.UIThread.Post(BindLyrics);
        // 页面每次从主窗重新挂载（Loaded）或歌词区尺寸变化后按当前行重新居中，纠正卸载重挂导致的偏移丢失。
        LyricList.SizeChanged += OnLyricListSizeChanged;
        Loaded += (_, _) => RefreshLyricPosition();
        _player.QueueChanged += () => Dispatcher.UIThread.Post(RefreshQueue);
        // 音量被其他入口（状态栏/托盘）改动后，回写本页滑块保持三处同步
        _player.VolumeChanged += v => Dispatcher.UIThread.Post(() =>
        {
            _lastVolume = v;
            VolumeBar.Value = v / 100.0;
            VolText.Text = $"{v}%";
        });
    }

    /// <summary>绑定歌词数据源：仅在引用变化时重绑，避免同一歌词被反复重建容器导致闪烁。</summary>
    private void BindLyrics()
    {
        var cur = _player.Lyrics;
        if (ReferenceEquals(LyricList.ItemsSource, cur)) return;
        LyricList.ItemsSource = cur;
        _lastCenteredIndex = -1;
        // 新歌词绑定后等容器生成，居中到当前播放行（随后的 PositionChanged 也会兜底）。
        Dispatcher.UIThread.Post(RefreshLyricPosition, DispatcherPriority.Background);
    }

    /// <summary>当前歌曲变化：更新信息、封面、写真。</summary>
    private async void OnCurrentChanged(SongTrack? track)
    {
        RefreshQueue();
        BindLyrics();
        if (track is null)
        {
            ResetPlayerUi();
            return;
        }

        SongTitle.Text = track.Title;
        SongArtist.Text = track.Artist;
        SongAlbum.Text = string.IsNullOrEmpty(track.Album) ? "" : $"专辑：{track.Album}";

        // 音乐库搜索只给 pic_id，播放时先现取真实封面 URL（已回填则跳过），再走统一归档/内嵌加载
        if (track.Source == "音乐库")
            await YinyuekuClient.EnsureCoverAsync(track).ConfigureAwait(true);
        // 封面：下载后归档到 images\cover，本地曲优先嵌入音频标签
        CoverImage.Source = await ImageStore.LoadCoverAsync(track);
        // 歌手写真：酷我源多张轮流播放，归档到 images\artist
        await LoadArtistPhotosAsync(track);
        ApplyPlayerStyle();
    }

    /// <summary>加载歌手写真多张并启动轮播；无写真时回退封面铺背景。</summary>
    private async Task LoadArtistPhotosAsync(SongTrack track)
    {
        StopPhotoTimer();
        _artistPhotos = await ImageStore.LoadArtistPhotosAsync(track).ConfigureAwait(true);
        _photoIndex = 0;

        if (_artistPhotos.Count == 0)
        {
            // 无写真：回退封面作为背景
            ArtistBack.Source = CoverImage.Source;
            return;
        }

        ArtistBack.Source = _artistPhotos[0];
        if (_artistPhotos.Count > 1)
        {
            _photoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _photoTimer.Tick += (_, _) =>
            {
                _photoIndex = (_photoIndex + 1) % _artistPhotos.Count;
                ArtistBack.Source = _artistPhotos[_photoIndex];
            };
            _photoTimer.Start();
        }
    }

    private void StopPhotoTimer()
    {
        _photoTimer?.Stop();
        _photoTimer = null;
    }

    /// <summary>清空队列后复位播放页：清歌名/歌手/专辑/封面/写真/进度/时间/播放键，回到就绪态。</summary>
    private void ResetPlayerUi()
    {
        StopPhotoTimer();
        _artistPhotos = new List<Bitmap>();
        SongTitle.Text = "";
        SongArtist.Text = "";
        SongAlbum.Text = "";
        CoverImage.Source = null;
        ArtistBack.Source = null;
        SeekBar.Value = 0;
        CurTime.Text = "00:00";
        TotalTime.Text = "00:00";
        BtnPlay.Content = IconPlay;
    }

    /// <summary>进度更新：时间文本、进度条、歌词高亮。</summary>
    private void OnPosition(TimeSpan cur, TimeSpan total)
    {
        CurTime.Text = SongTrack.FormatDuration(cur);
        TotalTime.Text = SongTrack.FormatDuration(total);
        if (!_seeking && total > TimeSpan.Zero)
            SeekBar.Value = cur.TotalSeconds / total.TotalSeconds;

        // 歌词高亮 + 自动滚动（与桌面歌词同一时间偏移口径，保证两边同步）
        if (_player.Lyrics.Count > 0)
        {
            var adjusted = cur + TimeSpan.FromSeconds(_player.LyricOffsetSec);
            int idx = LyricParser.FindIndexAt(_player.Lyrics, adjusted);
            if (idx >= 0)
            {
                // 选中高亮始终同步；页面不可见（被切走/尚未布局）时不写滚动偏移，
                // 避免 viewport=0 算出错误位置，切回时由 RefreshLyricPosition 统一校正。
                if (LyricList.SelectedIndex != idx) LyricList.SelectedIndex = idx;
                if (IsVisible && idx != _lastCenteredIndex)
                {
                    if (CenterLyric(idx)) _lastCenteredIndex = idx;
                    else ScheduleLyricRecenter();
                }
            }
        }
    }

    /// <summary>把指定歌词行滚动到歌词区垂直居中；容器/视口尚未就绪时返回 false 并安排布局后重试。</summary>
    private bool CenterLyric(int index)
    {
        if (index < 0 || index >= _player.Lyrics.Count) return false;
        _lyricScroll ??= LyricList.FindDescendantOfType<ScrollViewer>();
        if (_lyricScroll is null)
        {
            ScheduleLyricRecenter();
            return false;
        }

        if (LyricList.ContainerFromIndex(index) is not Control container)
        {
            // 容器尚未生成（首次绑定/布局未完成）：不调用 ScrollIntoView（会先滚到边缘造成跳动），
            // 等布局完成后重试。歌词列表已禁用虚拟化，正常下一帧容器即存在。
            ScheduleLyricRecenter();
            return false;
        }

        Point? rel = container.TranslatePoint(new Point(0, 0), _lyricScroll);
        if (rel is null)
        {
            ScheduleLyricRecenter();
            return false;
        }

        double viewport = _lyricScroll.Viewport.Height;
        if (viewport <= 0)
        {
            ScheduleLyricRecenter();
            return false;
        }

        double maxOffset = Math.Max(0, _lyricScroll.Extent.Height - viewport);
        double target = _lyricScroll.Offset.Y + rel.Value.Y
            + container.Bounds.Height / 2.0 - viewport / 2.0;
        _lyricScroll.Offset = new Vector(
            _lyricScroll.Offset.X, Math.Clamp(target, 0, maxOffset));
        return true;
    }

    /// <summary>歌词区尺寸变化（窗口缩放、队列展开导致行高/宽度变化）后把当前行重新居中。</summary>
    private void OnLyricListSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.HeightChanged || e.WidthChanged) ScheduleLyricRecenter();
    }

    /// <summary>页面重新显示/切回时强制按当前行重新居中，纠正控件卸载重挂后偏移丢失或被重置。</summary>
    public void RefreshLyricPosition()
    {
        _lastCenteredIndex = -1;
        _lyricRecenterTries = 0; // 每次切回/重新绑定给完整的布局重试预算
        _lyricScroll = null; // 重新查找模板内 ScrollViewer，避免跨卸载缓存失效引用
        ScheduleLyricRecenter();
    }

    /// <summary>合并到 UI 后台优先级执行一次居中；布局未就绪时有限重试，避免高频回调重复排版。</summary>
    private void ScheduleLyricRecenter()
    {
        if (_lyricRecenterQueued) return;
        _lyricRecenterQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _lyricRecenterQueued = false;
            if (!IsVisible) return;

            int idx = LyricList.SelectedIndex;
            if (idx < 0) return; // 尚无选中行，等下一次 PositionChanged

            if (CenterLyric(idx))
            {
                _lastCenteredIndex = idx;
                _lyricRecenterTries = 0;
            }
            else if (++_lyricRecenterTries <= 30)
            {
                ScheduleLyricRecenter();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// 收起/展开右侧正在播放列表：队列浮层固定 280 宽、arrange 永不归零，
    /// 仅用 RenderTransform 平移出/入屏幕，避免 0 尺寸导致子树停止渲染；
    /// 主区域通过右内边距预留/释放队列空间。
    /// </summary>
    private void SetQueueCollapsed(bool collapsed)
    {
        _queueTransform.X = collapsed ? 280 : 0;
        BtnExpand.IsVisible = collapsed;
        MainInner.Margin = new Thickness(24, 16, collapsed ? 24 : 304, 16);
    }

    /// <summary>
    /// 队列刷新：ItemsSource 已固定绑定到可观察集合、由集合自动同步容器，
    /// 这里只需高亮当前播放项，不再重设/清空 ItemsSource。
    /// 若处于过滤态，副本需基于最新队列重新生成，否则新增/插入的曲目不会反映到列表。
    /// </summary>
    private void RefreshQueue()
    {
        if (string.IsNullOrWhiteSpace(_queueFilter))
        {
            // 无过滤口径：确保绑定回到完整可观察队列（过滤态退出后还原）
            if (!ReferenceEquals(QueueList.ItemsSource, _player.Queue))
                QueueList.ItemsSource = _player.Queue;
        }
        else
        {
            // 过滤态：按最新队列重新过滤生成副本，保证新入队/插入曲目按口径可见
            RebuildFiltered();
        }
        QueueList.SelectedIndex = _player.CurrentIndex;
    }

    /// <summary>循环切换播放模式并保存；图标由 PlayModeChanged 事件统一更新。</summary>
    private void CycleMode()
    {
        var s = SettingsStore.Load();
        int idx = Array.IndexOf(Modes, s.播放模式);
        string next = Modes[(idx + 1) % Modes.Length];
        s.播放模式 = next;
        SettingsStore.Save(s);
        // SetPlayMode 会广播 PlayModeChanged，事件处理器更新按钮图标
        _player.SetPlayMode(next);
    }

    /// <summary>队列右键“播放”：在引擎队列中定位并播放该首。</summary>
    private void PlaySelected(SongTrack track)
    {
        for (int i = 0; i < _player.Queue.Count; i++)
        {
            if (ReferenceEquals(_player.Queue[i], track))
            {
                _player.PlayAt(i, true);
                return;
            }
        }
    }

    /// <summary>队列右键在线项“下载”：按所选音质交给内置下载管理器，按音源分流解析直链。</summary>
    private async Task DownloadAsync(SongTrack track, string quality)
    {
        await DownloadManager.Instance.StartAsync(track, quality);
    }

    /// <summary>
    /// 歌词搜索：按当前歌曲名/歌手检索候选（按匹配度排序），选定后拉取该曲歌词替换当前歌词并落盘。
    /// </summary>
    private async Task OpenLyricSearchAsync()
    {
        var current = _player.Current;
        if (current is null) return;

        var owner = TopLevel.GetTopLevel(this) as Window;
        var keyword = string.IsNullOrWhiteSpace(current.Artist)
            ? current.Title
            : $"{current.Title} {current.Artist}";

        var candidate = await LyricSearchDialog.ShowAsync(owner, current, keyword);
        if (candidate is null || string.IsNullOrEmpty(candidate.Track.NetEaseId)) return;

        var (lines, original, _) = await NetEaseClient
            .GetLyricWithRawAsync(candidate.Track.NetEaseId).ConfigureAwait(true);
        if (lines.Count == 0) return;

        _player.ApplyManualLyrics(lines);
        LyricStore.Save(current, original);
    }

    /// <summary>把选中歌曲加入指定歌单。</summary>
    private static void AddToPlaylist(SongTrack track, string playlistId)
    {
        PlaylistManager.AddTracks(playlistId, new[] { track });
    }

    /// <summary>队列右键本地项“打开文件所在位置”。</summary>
    private static void OpenLocation(SongTrack track)
    {
        if (string.IsNullOrEmpty(track.FilePath) || !System.IO.File.Exists(track.FilePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"/select,\"{track.FilePath}\"",
            UseShellExecute = true
        });
    }

    /// <summary>静音切换。</summary>
    private void ToggleMute()
    {
        _muted = !_muted;
        if (_muted)
        {
            _player.SetVolume(0);
            BtnMute.Content = IconMute;
            VolText.Text = "0%";
        }
        else
        {
            _player.SetVolume(_lastVolume);
            BtnMute.Content = IconVolume;
            VolumeBar.Value = _lastVolume / 100.0;
            VolText.Text = $"{_lastVolume}%";
        }
    }

    /// <summary>过滤正在播放列表（标题/歌手匹配）。</summary>
    public void ApplyFilter(string text)
    {
        _queueFilter = text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(_queueFilter))
        {
            // 清空过滤：恢复绑定到可观察队列（不经过 null，避免容器生成器越界）
            if (!ReferenceEquals(QueueList.ItemsSource, _player.Queue))
                QueueList.ItemsSource = _player.Queue;
            QueueList.SelectedIndex = _player.CurrentIndex;
            return;
        }
        RebuildFiltered();
    }

    /// <summary>按当前过滤口径，从最新队列重新生成可见副本并绑定。</summary>
    private void RebuildFiltered()
    {
        var filtered = _player.Queue.Where(t =>
            t.Title.Contains(_queueFilter, StringComparison.OrdinalIgnoreCase)
            || t.Artist.Contains(_queueFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        QueueList.ItemsSource = filtered;
    }

    /// <summary>切回播放页时调用：清空过滤口径并还原完整队列，不沿用其它页面遗留的搜索词。</summary>
    public void ResetFilter()
    {
        _queueFilter = "";
        if (!ReferenceEquals(QueueList.ItemsSource, _player.Queue))
            QueueList.ItemsSource = _player.Queue;
        QueueList.SelectedIndex = _player.CurrentIndex;
    }

    // ---------- 倍速 / 波纹 / 背景样式 ----------

    /// <summary>循环切换倍速档位并更新按钮显示。</summary>
    private void CycleSpeed()
    {
        var speeds = PlayerSettings.KnownSpeeds;
        var cur = SettingsStore.Load().倍速;
        int idx = Array.IndexOf(speeds, cur);
        idx = (idx + 1) % speeds.Length;
        _player.SetSpeed(speeds[idx]);
        BtnSpeed.Content = "x" + _player.SpeedText;
    }

    /// <summary>开关波纹动画显示并持久化。</summary>
    private void ToggleWave()
    {
        _waveOn = !_waveOn;
        SaveSettings(s => s.波纹显示 = _waveOn ? "是" : "否");
        RefreshWaveButton();
        if (!_waveOn) WaveCanvas.Children.Clear();
        BuildPageContextMenu();
    }

    private void RefreshWaveButton() =>
        BtnWave.FontWeight = _waveOn ? FontWeight.Bold : FontWeight.Normal;

    /// <summary>按所选样式切换整窗背景元素显隐。</summary>
    private void ApplyPlayerStyle()
    {
        ArtistBack.IsVisible = _playerStyle == "歌手写真";
        CoverBack.IsVisible = _playerStyle == "唱片封面";
        RandomBack.IsVisible = _playerStyle == "随机精选背景";
        if (_playerStyle == "唱片封面") CoverBack.Source = CoverImage.Source;
        if (_playerStyle == "随机精选背景") _ = ApplyRandomBackgroundAsync();
        ApplyArtistOpacity();
    }

    private void SetPlayerStyle(string style)
    {
        _playerStyle = style;
        SaveSettings(s => s.播放器样式 = style);
        ApplyPlayerStyle();
        BuildPageContextMenu();
    }

    /// <summary>随机精选背景：联网获取必应随机壁纸（失败回退深色纯色）。</summary>
    private async Task ApplyRandomBackgroundAsync()
    {
        try
        {
            string api = "https://www.bing.com/HPImageArchive.aspx?format=js&idx=0&n=8&mkt=zh-CN";
            string body = await Http.GetStringAsync(api).ConfigureAwait(false);
            string? url = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("images", out var arr) && arr.GetArrayLength() > 0)
                {
                    var list = arr.EnumerateArray().ToList();
                    var pick = list[Random.Shared.Next(list.Count)];
                    if (pick.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String)
                        url = "https://www.bing.com" + u.GetString();
                }
            }

            if (!string.IsNullOrWhiteSpace(url))
            {
                byte[] bytes = await Http.GetBytesAsync(url).ConfigureAwait(false);
                if (bytes.Length > 0)
                {
                    using var ms = new MemoryStream(bytes);
                    var bmp = new Bitmap(ms);
                    RandomBack.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
                    return;
                }
            }
            RandomBack.Background = new SolidColorBrush(Color.FromRgb(30, 34, 44));
        }
        catch
        {
            RandomBack.Background = new SolidColorBrush(Color.FromRgb(30, 34, 44));
        }
    }

    private int CurrentOpacity() =>
        int.TryParse(SettingsStore.Load().写真透明度, out var o) ? o : 32;

    /// <summary>写真与唱片封面背景共用同一透明度（写真透明度设置）。</summary>
    private void ApplyArtistOpacity()
    {
        double op = CurrentOpacity() / 100.0;
        ArtistBack.Opacity = op;
        CoverBack.Opacity = op;
    }

    /// <summary>从设置读取播放页歌词外观并刷新绑定属性。</summary>
    private void LoadNpLyricAppearance()
    {
        var s = SettingsStore.Load();
        double.TryParse(s.播放页歌词字号, out var size);
        NpLyricFontSize = size <= 0 ? 14 : size;
        NpLyricFont = new FontFamily(string.IsNullOrWhiteSpace(s.播放页歌词字体) ? "微软雅黑" : s.播放页歌词字体);
        NpLyricBrush = new SolidColorBrush(ThemePalette.ParseHex(s.播放页歌词颜色起));
        double.TryParse(s.播放页歌词透明度, out var op);
        NpLyricOpacity = (op <= 0 ? 100 : op) / 100.0;
    }

    /// <summary>设置保存后由主窗调用，重新加载播放页歌词外观。</summary>
    public void ReloadLyricSettings() => LoadNpLyricAppearance();

    private void SetArtistOpacity(int op)
    {
        SaveSettings(s => s.写真透明度 = op.ToString());
        ApplyArtistOpacity();
        BuildPageContextMenu();
    }

    // ---------- 页面右键菜单 ----------

    /// <summary>构建播放页空白区右键菜单：歌词 / 播放器样式 / 写真透明度 / 波纹动画。</summary>
    private void BuildPageContextMenu()
    {
        var menu = new ContextMenu();

        // 歌词子菜单（与桌面歌词窗口径一致：时间 / 字号 / 字体 / 颜色）
        var lyricMenu = new MenuItem { Header = "歌词" };
        lyricMenu.Icon = new TextBlock
        {
            Text = IconFont.Lyric,
            FontFamily = new FontFamily(IconFont.Family),
            FontSize = 12,
            Width = 16,
            Height = 16,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        lyricMenu.Items.Add(MakeItem("搜索歌词…", () => _ = OpenLyricSearchAsync()));
        lyricMenu.Items.Add(BuildOffsetMenu());
        lyricMenu.Items.Add(BuildLyricSizeMenu());
        lyricMenu.Items.Add(BuildLyricFontMenu());
        lyricMenu.Items.Add(BuildLyricColorMenu());
        lyricMenu.Items.Add(BuildLyricOpacityMenu());

        // 播放器样式
        var styleMenu = new MenuItem { Header = "播放器样式" };
        foreach (var st in PlayerSettings.KnownPlayerStyles)
        {
            var captured = st;
            styleMenu.Items.Add(MakeCheckItem(st, _playerStyle == st, () => SetPlayerStyle(captured)));
        }

        // 写真透明度
        var opacityMenu = new MenuItem { Header = "写真透明度" };
        foreach (var op in new[] { 100, 75, 50, 25, 0 })
        {
            var captured = op;
            opacityMenu.Items.Add(MakeCheckItem($"{op}%", CurrentOpacity() == op, () => SetArtistOpacity(captured)));
        }

        // 波纹动画
        var waveMenu = new MenuItem { Header = "波纹动画" };
        waveMenu.Items.Add(MakeCheckItem("显示波纹", _waveOn, ToggleWave));
        var waveColorMenu = new MenuItem { Header = "颜色" };
        foreach (var (hex, name) in WaveColorOptions)
        {
            var captured = hex;
            waveColorMenu.Items.Add(MakeCheckItem(name, CurrentWaveColor().Equals(captured, StringComparison.OrdinalIgnoreCase), () => SetWaveColor(captured)));
        }
        var waveShapeMenu = new MenuItem { Header = "形状" };
        foreach (var sh in PlayerSettings.KnownWaveShapes)
        {
            var captured = sh;
            waveShapeMenu.Items.Add(MakeCheckItem(sh, CurrentWaveShape() == sh, () => SetWaveShape(captured)));
        }
        waveMenu.Items.Add(waveColorMenu);
        waveMenu.Items.Add(waveShapeMenu);
        waveMenu.Items.Add(MakeCheckItem("渐变", CurrentWaveGradient(), () => SetWaveGradient(!CurrentWaveGradient())));

        menu.Items.Add(lyricMenu);
        menu.Items.Add(styleMenu);
        menu.Items.Add(opacityMenu);
        menu.Items.Add(waveMenu);

        ContextMenu = menu;
    }

    private static MenuItem MakeItem(string text, Action onClick)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static MenuItem MakeCheckItem(string text, bool isChecked, Action onClick)
    {
        var item = new MenuItem { Header = text };
        if (isChecked) item.Icon = new TextBlock { Text = "✓", FontSize = 12 };
        item.Click += (_, _) => onClick();
        return item;
    }

    // ---------- 歌词子菜单 ----------

    private MenuItem BuildOffsetMenu()
    {
        var m = new MenuItem { Header = "时间" };
        m.Items.Add(MakeItem("提前 0.5 秒", () => NudgeOffset(0.5)));
        m.Items.Add(MakeItem("滞后 0.5 秒", () => NudgeOffset(-0.5)));
        return m;
    }

    private MenuItem BuildLyricSizeMenu()
    {
        var current = SettingsStore.Load().播放页歌词字号;
        var m = new MenuItem { Header = "字号" };
        foreach (var fs in new[] { "12", "13", "14", "15", "16", "18" })
        {
            var captured = fs;
            m.Items.Add(MakeCheckItem($"{fs} 号", current == fs,
                () => SetNpLyric(s => s.播放页歌词字号 = captured)));
        }
        return m;
    }

    private MenuItem BuildLyricFontMenu()
    {
        var current = SettingsStore.Load().播放页歌词字体;
        var m = new MenuItem { Header = "字体" };
        foreach (var fn in new[] { "黑体", "微软雅黑", "楷体", "宋体", "仿宋", "幼圆", "隶书", "华文行楷", "华文彩云" })
        {
            var captured = fn;
            m.Items.Add(MakeCheckItem(fn, current == fn,
                () => SetNpLyric(s => s.播放页歌词字体 = captured)));
        }
        return m;
    }

    private MenuItem BuildLyricColorMenu()
    {
        var cur = SettingsStore.Load();
        var m = new MenuItem { Header = "颜色" };
        foreach (var scheme in PlayerSettings.LyricColorSchemes)
        {
            var captured = scheme;
            bool on = cur.播放页歌词颜色起 == captured.From && cur.播放页歌词颜色止 == captured.To;
            m.Items.Add(MakeCheckItem(scheme.Name, on, () => SetNpLyric(s =>
            {
                s.播放页歌词颜色起 = captured.From;
                s.播放页歌词颜色止 = captured.To;
            })));
        }
        return m;
    }

    private MenuItem BuildLyricOpacityMenu()
    {
        var current = SettingsStore.Load().播放页歌词透明度;
        var m = new MenuItem { Header = "透明度" };
        foreach (var op in new[] { "100", "75", "50", "25", "0" })
        {
            var captured = op;
            m.Items.Add(MakeCheckItem($"{captured}%", current == captured,
                () => SetNpLyric(s => s.播放页歌词透明度 = captured)));
        }
        return m;
    }

    /// <summary>修改播放页歌词独立字段、持久化并刷新播放页外观（不影响桌面悬浮歌词）。</summary>
    private void SetNpLyric(Action<PlayerSettings> edit)
    {
        var s = SettingsStore.Load();
        edit(s);
        SettingsStore.Save(s);
        LoadNpLyricAppearance();
    }

    /// <summary>歌词时间微调（秒），作用于当前歌曲并持久化。</summary>
    private void NudgeOffset(double delta)
    {
        double cur = _player.LyricOffsetSec;
        cur = Math.Clamp(cur + delta, -30, 30);
        _player.LyricOffsetSec = cur;
        if (_player.Current is not null) LyricOffsetStore.Set(_player.Current, cur);
    }

    // ---------- 波纹状态读写 ----------

    /// <summary>波纹可选颜色（#RRGGBB → 中文名称），菜单展示中文名称而非色值。</summary>
    private static readonly (string Hex, string Name)[] WaveColorOptions =
    {
        ("#FFD54F", "暖黄"),
        ("#1E90FF", "天蓝"),
        ("#FFFFFF", "白色"),
        ("#4CAF50", "绿色"),
        ("#F06292", "粉色"),
        ("#EF5350", "红色"),
    };

    private static string CurrentWaveColor() => SettingsStore.Load().波纹颜色;
    private static string CurrentWaveShape() => SettingsStore.Load().波纹形状;
    private static bool CurrentWaveGradient() => SettingsStore.Load().波纹渐变 == "是";

    private static string WaveColorName(string hex) =>
        WaveColorOptions.FirstOrDefault(o => o.Hex.Equals(hex, StringComparison.OrdinalIgnoreCase)).Name ?? hex;

    private void SetWaveColor(string color)
    {
        SaveSettings(s => s.波纹颜色 = color);
        BuildPageContextMenu();
    }

    private void SetWaveShape(string shape)
    {
        SaveSettings(s => s.波纹形状 = shape);
        BuildPageContextMenu();
    }

    private void SetWaveGradient(bool on)
    {
        SaveSettings(s => s.波纹渐变 = on ? "是" : "否");
        BuildPageContextMenu();
    }

    /// <summary>按当前电平重绘波纹动画层（占满控制条中间空白格）。</summary>
    private void DrawWave(float level)
    {
        _lastWaveLevel = level;
        WaveCanvas.Children.Clear();
        if (!_waveOn) return;

        double w = WaveCanvas.Bounds.Width;
        double h = WaveCanvas.Bounds.Height;
        if (w <= 0 || h <= 0) return;

        Color color = Color.TryParse(CurrentWaveColor(), out var c) ? c : Color.FromRgb(0xFF, 0xD5, 0x4F);
        double lv = Math.Clamp(level, 0f, 1f);
        bool gradient = CurrentWaveGradient();

        IBrush brush;
        if (gradient)
        {
            // 纵向渐变：顶部固定白色，底部沿用波纹颜色
            var lg = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            };
            lg.GradientStops.Add(new GradientStop(Colors.White, 0));
            lg.GradientStops.Add(new GradientStop(color, 1));
            brush = lg;
        }
        else
        {
            byte alpha = (byte)(70 + lv * 150);
            brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        }

        // 相位随帧推进，供曲线与柱形的左右起伏共用
        _wavePhase += 0.18;
        string shape = CurrentWaveShape();
        double baseY = h;   // 基线固定在画布底部，波形一律自下而上生长

        if (shape == "柱形" || shape == "阶梯条形")
        {
            // 形状宽度与间距固定，数量随画布可用宽度增减；整体水平居中
            const double bw = 6;
            const double gapX = 3;
            double pitch = bw + gapX;
            int bars = Math.Max(1, (int)Math.Floor(w / pitch));
            double offsetX = (w - bars * pitch) / 2;
            bool stepped = shape == "阶梯条形";
            const int steps = 7;
            const double gap = 2;
            for (int i = 0; i < bars; i++)
            {
                double t = i * 1.7 + _wavePhase;
                double wave = 0.55 + 0.45 * Math.Abs(Math.Sin(t));
                double targetH = h * (0.15 + 0.85 * lv) * wave;
                double left = offsetX + i * pitch + (pitch - bw) / 2;

                if (!stepped)
                {
                    double barH = Math.Max(2, targetH);
                    var bar = new Border
                    {
                        Width = bw,
                        Height = barH,
                        Background = brush,
                        CornerRadius = new Avalonia.CornerRadius(3),
                    };
                    Canvas.SetLeft(bar, left);
                    Canvas.SetTop(bar, baseY - barH);
                    WaveCanvas.Children.Add(bar);
                    continue;
                }

                // 阶梯条形：量化到固定档位，每档一块独立方块，块间留黑缝，层次分明
                double stepH = h / steps;
                int idx = Math.Clamp((int)Math.Round(targetH / stepH), 1, steps);
                double blockH = Math.Max(2, stepH - gap);
                for (int s = 0; s < idx; s++)
                {
                    double blockTop = baseY - (s + 1) * stepH + gap / 2;
                    var block = new Border
                    {
                        Width = bw,
                        Height = blockH,
                        Background = brush,
                        CornerRadius = new Avalonia.CornerRadius(2),
                    };
                    Canvas.SetLeft(block, left);
                    Canvas.SetTop(block, blockTop);
                    WaveCanvas.Children.Add(block);
                }
            }
        }
        else
        {
            // 曲线：以底部为基线向上起伏；曲线下方（曲线到基线）用同色填充，再叠加描边
            // 点间距固定，点数随画布可用宽度增减；整体水平居中
            const double pitch = 8;
            int pts = Math.Max(2, (int)Math.Floor(w / pitch));
            double offsetX = (w - (pts - 1) * pitch) / 2;
            double baseH = h * (0.25 + 0.55 * lv);
            double amp = h * 0.22 * Math.Max(0.12, lv);
            var curvePts = new List<Avalonia.Point>(pts);
            for (int i = 0; i < pts; i++)
            {
                double x = offsetX + i * pitch;
                double t = i * 0.55 + _wavePhase;
                double v = Math.Sin(t) * 0.6 + Math.Sin(t * 2.3) * 0.4;
                double y = baseY - baseH - v * amp;
                y = Math.Clamp(y, 0, baseY);
                curvePts.Add(new Avalonia.Point(x, y));
            }

            // 填充多边形：沿曲线从左到右，再收回基线两角闭合
            var fillPts = new List<Avalonia.Point>(curvePts)
            {
                new Avalonia.Point(offsetX + (pts - 1) * pitch, baseY),
                new Avalonia.Point(offsetX, baseY),
            };
            var fill = new Polygon
            {
                Fill = brush,
                Points = fillPts,
            };
            WaveCanvas.Children.Add(fill);

            var poly = new Polyline
            {
                Stroke = brush,
                StrokeThickness = 2,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Points = curvePts,
            };
            WaveCanvas.Children.Add(poly);
        }
    }

    /// <summary>读取、修改并持久化设置。</summary>
    private static void SaveSettings(Action<PlayerSettings> edit)
    {
        var s = SettingsStore.Load();
        edit(s);
        SettingsStore.Save(s);
    }

    private static string IconForMode(string mode) => mode switch
    {
        "单曲循环" => IconRepeatOne,
        "随机播放" => IconShuffle,
        _ => IconRepeat,
    };

    private static int ClampVolume(string raw)
        => int.TryParse(raw, out int v) ? Math.Clamp(v, 0, 100) : 80;

    private void SaveVolume(int v)
    {
        var s = SettingsStore.Load();
        s.音量 = v.ToString();
        SettingsStore.Save(s);
    }
}
