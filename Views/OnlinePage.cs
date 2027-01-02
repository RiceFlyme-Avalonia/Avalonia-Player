using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core.Download;
using Player.Core.Models;
using Player.Core.NetEase;
using Player.Core.Player;
using Player.Core.Playlist;
using Player.Core.Search;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 在线搜索页：关键词 → 网易云搜索 → 六列结果列表；无结果时展示搜索记录面板，
/// 点击历史关键词即搜、可清空记录。搜索记录持久化到 search-history.json。
/// 双击（或右键“播放”）只把该首加入队列并播放；右键支持下一首播放、下载与再搜索。
/// </summary>
public class OnlinePage : UserControl
{
    private readonly SongListView _list = new();
    private readonly TextBlock _status;
    private readonly Grid _historyPanel;
    private readonly WrapPanel _historyWrap;
    private readonly Border _chipBar;
    private readonly StackPanel _chipWrap;

    /// <summary>当前搜索的全量结果（各音源混合，按音源顺序拼接）；标签筛选在此集合上进行。</summary>
    private List<SongTrack> _allSongs = new();

    /// <summary>当前音源分类标签筛选后实际展示的歌曲。</summary>
    private List<SongTrack> _songs = new();

    /// <summary>当前选中的音源分类标签；搜索后默认选中第一个音源。</summary>
    private string? _activeSource;

    /// <summary>开始播放时触发（无参），供 MainWindow 自动切换到播放页。</summary>
    public event Action? PlaybackStarted;

    /// <summary>结果数量（含音源标签筛选）变化时触发，供 MainWindow 刷新顶部计数。</summary>
    public event Action? CountChanged;

    /// <summary>请求以关键词进行在线搜索（由 MainWindow 接线，负责模式切换）。</summary>
    public Action<string>? SearchRequested;

    /// <summary>结果数量文本（状态栏用）。</summary>
    public string CountText => _songs.Count > 0 ? $"共 {_songs.Count} 首" : "";

    public OnlinePage()
    {
        _status = new TextBlock
        {
            Text = "输入歌名、歌手或歌词，回车搜索在线音乐",
            FontSize = 13,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        // 历史记录面板：顶部标题行 + 关键词 WrapPanel
        _historyWrap = new WrapPanel
        {
            Margin = new Thickness(20, 12),
            Orientation = Orientation.Horizontal,
        };
        var historyHead = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(20, 18, 20, 0),
        };
        var historyTitle = new TextBlock
        {
            Text = "搜索记录",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var clearBtn = new Button
        {
            Content = "清空记录",
            Classes = { "FlatButton" },
            Height = 28,
            Padding = new Thickness(10, 0),
        };
        clearBtn.Click += (_, _) =>
        {
            SearchHistoryStore.Clear();
            RefreshHistory();
        };
        Grid.SetColumn(clearBtn, 1);
        historyHead.Children.Add(historyTitle);
        historyHead.Children.Add(clearBtn);

        _historyPanel = new Grid();
        _historyPanel.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        _historyPanel.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        Grid.SetRow(historyHead, 0);
        var historyScroll = new ScrollViewer
        {
            Content = _historyWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Grid.SetRow(historyScroll, 1);
        _historyPanel.Children.Add(historyHead);
        _historyPanel.Children.Add(historyScroll);

        // 顶部音源标签行（有结果时显示），下方为历史/状态/列表叠加区
        _chipWrap = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chipScroll = new ScrollViewer
        {
            Content = _chipWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var chipTitle = new TextBlock
        {
            Text = "音源",
            FontSize = 12,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 10, 0),
        };
        var chipGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(chipTitle, 0);
        Grid.SetColumn(chipScroll, 1);
        chipGrid.Children.Add(chipTitle);
        chipGrid.Children.Add(chipScroll);
        _chipBar = new Border
        {
            IsVisible = false,
            Padding = new Thickness(20, 8, 16, 8),
            BorderBrush = ThemePalette.GetBrush(ThemeToken.Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = chipGrid,
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        root.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        Grid.SetRow(_chipBar, 0);
        root.Children.Add(_chipBar);

        var content = new Grid();
        content.Children.Add(_historyPanel);
        content.Children.Add(_status);
        content.Children.Add(_list);
        Grid.SetRow(content, 1);
        root.Children.Add(content);
        Content = root;

        _list.ItemActivated += OnActivated;
        // 在线搜索结果：确认无音源的置灰行不弹右键菜单
        _list.BlockMenuForFailed = true;
        _list.AttachContextMenu(SongMenus.BuildOnline(
            () => _list.SelectedItem,
            OnActivated,
            t => VlcPlayer.Instance.PlayNext(t),
            PlayAll,
            DownloadAsync,
            OpenLocation,
            kw => SearchRequested?.Invoke(kw),
            () => TopLevel.GetTopLevel(this) as Window,
            AddToPlaylist));

        RefreshHistory();
    }

    /// <summary>执行搜索并刷新结果。</summary>
    public async Task SearchAsync(string keyword)
    {
        keyword = keyword?.Trim() ?? "";
        _list.IsVisible = false;
        _historyPanel.IsVisible = false;
        _chipBar.IsVisible = false;
        _status.IsVisible = true;
        _status.Text = "正在搜索…";

        var result = await MusicSearch.SearchAsync(keyword);
        // 歌词反查：对候选曲逐首匹配歌词短语，命中曲目回填歌词上下文
        await MusicSearch.AttachLyricSnippetsAsync(keyword, result);

        _allSongs = result ?? new List<SongTrack>();

        if (_allSongs.Count == 0)
        {
            _activeSource = null;
            _songs = new List<SongTrack>();
            BuildSourceChips();
            _status.Text = "未找到相关歌曲，或网络接口不可用";
            _list.SetItems(Array.Empty<SongTrack>());
            RefreshHistory();
            CountChanged?.Invoke();
            return;
        }

        // 无“全部”标签：默认选中第一个音源分类（聚合顺序：网易云/酷我/酷狗/音乐库/咪咕）
        _activeSource = SourceKey(_allSongs[0]);

        // 记录搜索历史（持久化），再展示结果
        if (keyword.Length > 0) SearchHistoryStore.Add(keyword);

        BuildSourceChips();
        ApplyFilter(selectFirst: true);
    }

    /// <summary>重建历史关键词按钮并根据是否有记录控制面板/初始提示显隐。</summary>
    public void RefreshHistory()
    {
        _historyWrap.Children.Clear();
        var records = SearchHistoryStore.Load();

        foreach (var kw in records)
        {
            var btn = new Button
            {
                Content = kw,
                Classes = { "FlatButton" },
                Height = 30,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(12, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            btn.Click += async (_, _) => await SearchAsync(kw);
            _historyWrap.Children.Add(btn);
        }

        // 有历史记录则显示历史面板、隐藏初始提示；无记录则显示初始提示
        _historyPanel.IsVisible = records.Count > 0 && _songs.Count == 0;
        _status.IsVisible = records.Count == 0 && _songs.Count == 0;
        // 显示初始提示时重置文案，避免残留上一次的“正在搜索…”
        if (_status.IsVisible) _status.Text = "输入歌名、歌手或歌词，回车搜索在线音乐";
        // 无结果时隐藏列表（否则空表头会盖住历史面板）
        _list.IsVisible = _songs.Count > 0;
    }

    /// <summary>重置为历史/初始视图（搜索框清空时由 MainWindow 调用）。</summary>
    public void ResetToHistory()
    {
        _songs = new List<SongTrack>();
        _allSongs = new List<SongTrack>();
        _activeSource = null;
        _chipWrap.Children.Clear();
        _chipBar.IsVisible = false;
        _list.IsVisible = false;
        RefreshHistory();
        CountChanged?.Invoke();
    }

    /// <summary>
    /// 播放音质设置变化后，按新档位刷新全部搜索结果的格式/大小显示。
    /// 直接更新曲目属性，列表行通过 PropertyChanged 自动刷新，无需重建集合或重置选中/滚动。
    /// </summary>
    public void RefreshQualityDisplay(string quality)
    {
        foreach (var t in _allSongs) t.ApplyDisplayQuality(quality);
    }

    /// <summary>音源分组键：空音源归为“未知”，并去除首尾空白。</summary>
    private static string SourceKey(SongTrack t) =>
        string.IsNullOrWhiteSpace(t.Source) ? "未知" : t.Source.Trim();

    /// <summary>按当前全量结果生成各音源分类标签（含数量）；顺序沿用聚合搜索的拼接顺序，不含“全部”。</summary>
    private void BuildSourceChips()
    {
        _chipWrap.Children.Clear();
        foreach (var g in _allSongs.GroupBy(SourceKey))
        {
            AddSourceChip(g.Key, g.Key, g.Count());
        }
        _chipBar.IsVisible = _allSongs.Count > 0;
    }

    /// <summary>新增一个音源分类胶囊。</summary>
    private void AddSourceChip(string source, string label, int count)
    {
        var chip = new Button
        {
            Classes = { "SourceChip" },
            Content = $"{label} {count}",
            Tag = source,
        };
        chip.Classes.Set("active", _activeSource == source);
        chip.Click += (_, _) =>
        {
            _activeSource = source;
            foreach (var b in _chipWrap.Children.OfType<Button>())
            {
                b.Classes.Set("active", (b.Tag as string ?? string.Empty) == source);
            }
            ApplyFilter(selectFirst: true);
        };
        _chipWrap.Children.Add(chip);
    }

    /// <summary>按选中音源分类筛选并刷新列表；无选中时回退第一个音源。</summary>
    private void ApplyFilter(bool selectFirst)
    {
        if (string.IsNullOrEmpty(_activeSource) && _allSongs.Count > 0)
            _activeSource = SourceKey(_allSongs[0]);

        _songs = _allSongs.Where(t => SourceKey(t) == _activeSource).ToList();

        _list.SetItems(_songs);
        if (selectFirst) _list.SelectIndex(0);
        _list.IsVisible = _songs.Count > 0;
        _status.IsVisible = false;
        _historyPanel.IsVisible = false;
        CountChanged?.Invoke();
    }

    /// <summary>激活某首：只把该首加入队列并播放（不清空现有队列、不整组入队）。</summary>
    private void OnActivated(SongTrack track)
    {
        VlcPlayer.Instance.PlayOnlyThis(track);
        PlaybackStarted?.Invoke();
    }

    /// <summary>播放全部：把当前搜索结果整组入队，从第一首开始播放。</summary>
    private void PlayAll()
    {
        if (_songs.Count == 0) return;
        VlcPlayer.Instance.SetQueueAndPlay(_songs, 0);
        PlaybackStarted?.Invoke();
    }

    /// <summary>按右键选择的音质下载该歌曲，交给下载管理器统一管理（进度在下载页查看）。</summary>
    private async Task DownloadAsync(SongTrack track, string quality)
    {
        await DownloadManager.Instance.StartAsync(track, quality);
    }

    /// <summary>在资源管理器中定位并选中该已下载文件。</summary>
    private static void OpenLocation(SongTrack track)
    {
        if (string.IsNullOrEmpty(track.FilePath) || !System.IO.File.Exists(track.FilePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"/select,\"{track.FilePath}\"",
            UseShellExecute = true
        });
    }

    /// <summary>把选中歌曲加入指定歌单。</summary>
    private static void AddToPlaylist(SongTrack track, string playlistId)
    {
        PlaylistManager.AddTracks(playlistId, new[] { track });
    }
}
