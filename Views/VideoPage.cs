using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Player.Core;
using Player.Core.Models;
using Player.Core.Player;
using Player.Core.Skin;
using Player.Core.Video;

namespace Player.Views;

/// <summary>
/// 视频页：三视图（详细数据 / 平铺 / 文件夹两级导航，口径与本地歌曲页一致）。
/// 持久化来源 = 手动添加本地文件 + 在线网址（videos.json）；自动扫描目录结果仅驻留内存，
/// 启动按设置目录重扫。右键支持播放、打开文件所在位置、打开所在文件夹、排序、删除、下载（仅在线）。
/// </summary>
public sealed class VideoPage : UserControl
{
    // 详细数据视图（表头 + 列表）
    private readonly DockPanel _detailHost;
    private readonly ListBox _detailList;
    // 平铺视图
    private readonly ListBox _tileList;
    private readonly TextBlock _tileEmpty;
    // 文件夹视图：一级文件夹网格 + 二级目录内视频详情
    private readonly ItemsControl _folderGrid;
    private readonly Grid _folderDetailHost;
    private readonly ListBox _folderDetail;
    private readonly TextBlock _folderTitle;
    private readonly TextBlock _folderEmpty;

    private readonly Grid _viewHost;
    private readonly TextBlock _emptyHint;

    // 持久化来源（手动本地 + 在线）；扫描目录结果驻留内存；_all 为合并后的有效列表
    private List<VideoTrack> _videos = new();
    private List<VideoTrack> _scanned = new();
    private List<VideoTrack> _all = new();
    private List<VideoTrack> _filtered = new();

    private string _filter = "";
    private VideoSortKey _sortKey = VideoSortKey.Title;
    private string _currentView;
    private string _folderNav = "";   // 文件夹视图二级所在目录，"" = 一级文件夹网格

    private Button _btnTile = null!, _btnDetail = null!, _btnFolder = null!;

    /// <summary>请求播放指定视频（由主窗先开独立视频窗、等宿主就绪后再交引擎起播）。</summary>
    public event Action<VideoTrack>? PlayRequested;

    /// <summary>列表数量文本（状态栏用）。</summary>
    public string CountText => _filtered.Count > 0 ? $"共 {_filtered.Count} 个" : "";

    /// <summary>受支持的本地视频扩展名（小写、含点）。</summary>
    private static readonly string[] VideoExtensions =
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v",
        ".ts", ".rmvb", ".rm", ".mpg", ".mpeg", ".ogv", ".3gp",
    };

    /// <summary>“常见视频格式”扩展名（与扫描弹窗文案一致）。</summary>
    private static readonly HashSet<string> CommonVideoExtensions =
        new(new[] { ".mp4", ".mkv", ".avi", ".wmv", ".m4v" }, StringComparer.OrdinalIgnoreCase);

    public VideoPage()
    {
        var saved = SettingsStore.Load();
        _currentView = PlayerSettings.KnownVideoViews.Contains(saved.视频视图) ? saved.视频视图 : "详细数据";

        _videos = VideoStore.Load();

        _emptyHint = new TextBlock
        {
            Text = "还没有视频，可点击上方【手动添加】或【自动扫描文件夹】添加",
            FontSize = 13,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };

        // ---------- 详细数据视图 ----------
        _detailList = new ListBox
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderThickness = new Thickness(0),
            ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel()),
            ItemTemplate = new FuncDataTemplate<VideoTrack>((t, _) => t is null ? null : BuildRow(t)),
        };
        _detailList.DoubleTapped += (_, _) => { if (_detailList.SelectedItem is VideoTrack t) PlayVideo(t); };

        var detailHeader = BuildDetailHeader();
        DockPanel.SetDock(detailHeader, Dock.Top);
        _detailHost = new DockPanel();
        _detailHost.Children.Add(detailHeader);
        _detailHost.Children.Add(_detailList);

        // ---------- 平铺视图 ----------
        _tileEmpty = BuildCenterHint("当前视图没有匹配的视频");
        _tileList = new ListBox
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Margin = new Thickness(10) }),
            ItemTemplate = new FuncDataTemplate<VideoTrack>((t, _) => t is null ? null : BuildTileCard(t)),
        };
        _tileList.DoubleTapped += (_, _) => { if (_tileList.SelectedItem is VideoTrack t) PlayVideo(t); };

        // ---------- 文件夹视图：一级文件夹网格 ----------
        _folderGrid = new ItemsControl
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Margin = new Thickness(10) }),
            ItemTemplate = new FuncDataTemplate<FolderItem>((f, _) => f is null ? null : BuildFolderCard(f)),
        };

        // ---------- 文件夹视图：二级目录内视频 ----------
        _folderEmpty = BuildCenterHint("当前文件夹没有匹配的视频");
        _folderTitle = new TextBlock
        {
            FontSize = 13, FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var backBtn = new Button { Content = "← 返回", Classes = { "FlatButton" }, Height = 30, MinWidth = 84 };
        backBtn.Click += (_, _) => BackToFolders();

        var topBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(12, 8, 12, 4),
            VerticalAlignment = VerticalAlignment.Center,
        };
        topBar.Children.Add(backBtn);
        topBar.Children.Add(_folderTitle);

        _folderDetail = new ListBox
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderThickness = new Thickness(0),
            ItemTemplate = new FuncDataTemplate<VideoTrack>((t, _) => t is null ? null : BuildRow(t)),
        };
        _folderDetail.DoubleTapped += (_, _) => { if (_folderDetail.SelectedItem is VideoTrack t) PlayVideo(t); };

        var folderHeader = BuildDetailHeader();
        _folderDetailHost = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(folderHeader, 1);
        Grid.SetRow(_folderDetail, 2);
        Grid.SetRow(_folderEmpty, 2);
        _folderDetailHost.Children.Add(topBar);
        _folderDetailHost.Children.Add(folderHeader);
        _folderDetailHost.Children.Add(_folderEmpty);
        _folderDetailHost.Children.Add(_folderDetail);

        // ---------- 视图宿主 ----------
        _viewHost = new Grid();
        _viewHost.Children.Add(_detailHost);
        _viewHost.Children.Add(WrapInGrid(_tileList, _tileEmpty));
        _viewHost.Children.Add(_folderGrid);
        _viewHost.Children.Add(_folderDetailHost);
        _viewHost.Children.Add(_emptyHint);

        var root = new DockPanel();
        var toolBar = BuildToolBar();
        DockPanel.SetDock(toolBar, Dock.Top);
        root.Children.Add(toolBar);
        root.Children.Add(_viewHost);
        Content = root;

        // 三个视图各自挂载独立右键菜单（共享实例会导致 Opening 命中状态互相覆盖）。
        var menuDetail = BuildVideoMenu();
        var menuTile = BuildVideoMenu();
        var menuFolder = BuildVideoMenu();
        AttachListMenu(_detailList, menuDetail);
        AttachListMenu(_tileList, menuTile);
        AttachListMenu(_folderDetail, menuFolder);

        ApplyFilterList();

        // 后台探测本地视频时长（未播放前列表即显示总时长）；已持久化时长的不重复探测
        _ = ProbeMissingDurationsAsync();
        // 启动按设置目录重扫视频
        _ = ScanVideoDirsAsync();

        // 取到总时长后回填当前视频，刷新列表时长列
        VideoPlayer.Instance.PositionChanged += (_, total) => Dispatcher.UIThread.Post(() =>
        {
            var t = VideoPlayer.Instance.Current;
            if (t is { Duration.Ticks: 0 } && total.TotalSeconds > 0)
            {
                t.Duration = total;
                if (_videos.Contains(t)) VideoStore.Save(_videos); // 持久化来源落盘，重启后不再 00:00
                RefreshViewSources();
            }
        });
    }

    // ---------- 工具行 ----------

    private Grid BuildToolBar()
    {
        var bar = new Grid { Height = 44 };
        bar.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        bar.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Pixel)));
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        var leftGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0),
            Spacing = 8,
        };
        var manualBtn = new Button
        {
            Content = "手动添加", Classes = { "FlatButton" },
            Height = 30, MinWidth = 88, Padding = new Thickness(12, 0),
        };
        manualBtn.Click += async (_, _) => await ManualAddAsync();
        var scanBtn = new Button
        {
            Content = "自动扫描文件夹", Classes = { "FlatButton" },
            Height = 30, MinWidth = 120, Padding = new Thickness(12, 0),
        };
        scanBtn.Click += async (_, _) => await OpenScanDialogAsync();
        leftGroup.Children.Add(manualBtn);
        leftGroup.Children.Add(scanBtn);
        Grid.SetColumn(leftGroup, 0);
        Grid.SetRow(leftGroup, 0);

        var rightGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            Spacing = 4,
        };
        _btnTile = MakeViewButton(IconFont.Grid, "平铺视图", "平铺");
        _btnDetail = MakeViewButton(IconFont.List, "详细数据视图", "详细数据");
        _btnFolder = MakeViewButton(IconFont.Folder, "文件夹视图", "文件夹");
        rightGroup.Children.Add(_btnTile);
        rightGroup.Children.Add(_btnDetail);
        rightGroup.Children.Add(_btnFolder);
        Grid.SetColumn(rightGroup, 2);
        Grid.SetRow(rightGroup, 0);

        var line = new Border
        {
            Background = ThemePalette.GetBrush(ThemeToken.Border),
            IsHitTestVisible = false,
        };
        Grid.SetRow(line, 1);
        Grid.SetColumnSpan(line, 3);

        bar.Children.Add(leftGroup);
        bar.Children.Add(rightGroup);
        bar.Children.Add(line);
        return bar;
    }

    private Button MakeViewButton(string glyph, string tip, string view)
    {
        var btn = new Button
        {
            Content = glyph,
            FontFamily = new FontFamily(IconFont.Family),
            FontSize = 15,
            Classes = { "FlatButton" },
            Width = 38,
            Height = 30,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => SwitchView(view);
        return btn;
    }

    // ---------- 表头 ----------

    /// <summary>详细数据视图表头：列宽与行模板一致（标题弹性，格式/大小/时长固定）。</summary>
    private static Grid BuildDetailHeader()
    {
        var head = new Grid
        {
            Height = 30,
            Background = ThemePalette.GetBrush(ThemeToken.HeadBack),
            ColumnDefinitions = new ColumnDefinitions("*,80,80,70"),
            Margin = new Thickness(0, 0, 0, 1),
        };
        head.Children.Add(HeaderCell("标题", 0));
        head.Children.Add(HeaderCell("格式", 1));
        head.Children.Add(HeaderCell("大小", 2));
        head.Children.Add(HeaderCell("时长", 3));
        return head;
    }

    private static TextBlock HeaderCell(string text, int col)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.GetBrush(ThemeToken.HeadText),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0),
        };
        Grid.SetColumn(tb, col);
        return tb;
    }

    // ---------- 列表行 / 卡片 ----------

    private static Control BuildRow(VideoTrack track)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,80,80,70"), Margin = new Thickness(10, 6) };
        var title = new TextBlock
        {
            Text = track.Title, FontSize = 13, Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        var format = new TextBlock
        {
            Text = track.Format, FontSize = 11, Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var size = new TextBlock
        {
            Text = track.SizeText, FontSize = 11, Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var duration = new TextBlock
        {
            Text = track.DurationText, FontSize = 11, Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 0); Grid.SetColumn(format, 1); Grid.SetColumn(size, 2); Grid.SetColumn(duration, 3);
        grid.Children.Add(title); grid.Children.Add(format); grid.Children.Add(size); grid.Children.Add(duration);
        return grid;
    }

    /// <summary>平铺紧凑卡片：左影片图标，右标题 + 格式/大小/时长。</summary>
    private Control BuildTileCard(VideoTrack track)
    {
        var card = new Border
        {
            Width = 280,
            Padding = new Thickness(10, 8),
            Margin = new Thickness(6, 4),
            Background = ThemePalette.GetBrush(ThemeToken.GroupBack),
            BorderBrush = ThemePalette.GetBrush(ThemeToken.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };

        var icon = new TextBlock
        {
            Text = IconFont.Folder,
            FontFamily = new FontFamily(IconFont.Family),
            FontSize = 26,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };

        var textPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        var title = new TextBlock
        {
            Text = track.Title, FontSize = 13, FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var meta = new TextBlock
        {
            Text = $"{track.Format} · {track.SizeText} · {track.DurationText}",
            FontSize = 11, Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        textPanel.Children.Add(title);
        textPanel.Children.Add(meta);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(textPanel, 1);
        grid.Children.Add(icon);
        grid.Children.Add(textPanel);
        card.Child = grid;
        return card;
    }

    // ---------- 文件夹视图（两级导航） ----------

    private sealed class FolderItem
    {
        public string Dir { get; init; } = "";
        public int Count { get; init; }
        public string ShortName =>
            Path.GetFileName(Dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } n ? n : Dir;
    }

    private Control BuildFolderCard(FolderItem folder)
    {
        var panel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = new TextBlock
        {
            Text = IconFont.Folder, FontFamily = new FontFamily(IconFont.Family),
            FontSize = 40, Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var name = new TextBlock
        {
            Text = folder.ShortName, FontSize = 12, Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var count = new TextBlock
        {
            Text = $"{folder.Count} 个", FontSize = 11, Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        panel.Children.Add(icon);
        panel.Children.Add(name);
        panel.Children.Add(count);

        var card = new Button
        {
            Classes = { "FlatButton" },
            Content = panel,
            Width = 150,
            Padding = new Thickness(10, 14),
            Margin = new Thickness(8, 6),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        card.Click += (_, _) => EnterFolder(folder.Dir);
        return card;
    }

    private void RefreshFolderGroups()
    {
        var groups = _filtered
            .Where(t => !string.IsNullOrEmpty(t.FilePath))
            .GroupBy(t => Path.GetDirectoryName(t.FilePath) ?? "", StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new FolderItem { Dir = g.Key, Count = g.Count() })
            .ToList();
        _folderGrid.ItemsSource = groups;
    }

    private void EnterFolder(string dir)
    {
        _folderNav = dir;
        ShowFolderDetail();
    }

    private void BackToFolders()
    {
        _folderNav = "";
        ApplyViewVisibility();
    }

    private void ShowFolderDetail()
    {
        var items = _filtered.Where(t =>
            string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                _folderNav, StringComparison.OrdinalIgnoreCase)).ToList();

        _folderTitle.Text = Path.GetFileName(_folderNav.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } n
            ? n : _folderNav;
        _folderDetail.ItemsSource = items;
        bool has = items.Count > 0;
        _folderEmpty.IsVisible = !has;
        _folderDetail.IsVisible = has;
        ApplyViewVisibility();
    }

    // ---------- 视图切换 ----------

    private void SwitchView(string view)
    {
        if (!PlayerSettings.KnownVideoViews.Contains(view) || view == _currentView) return;
        _currentView = view;

        if (view != "文件夹") _folderNav = "";

        var s = SettingsStore.Load();
        s.视频视图 = view;
        SettingsStore.Save(s);

        ApplyViewVisibility();
        UpdateViewButtons();
    }

    private void ApplyViewVisibility()
    {
        bool hasData = _all.Count > 0;
        _emptyHint.IsVisible = !hasData;
        _viewHost.IsVisible = hasData;

        _detailHost.IsVisible = hasData && _currentView == "详细数据";
        _tileList.IsVisible = hasData && _currentView == "平铺";
        _tileEmpty.IsVisible = hasData && _currentView == "平铺" && _filtered.Count == 0;

        bool folder = hasData && _currentView == "文件夹";
        bool inFolder = folder && _folderNav.Length > 0;
        _folderGrid.IsVisible = folder && !inFolder;
        _folderDetailHost.IsVisible = inFolder;

        UpdateViewButtons();
    }

    private void UpdateViewButtons()
    {
        Highlight(_btnTile, _currentView == "平铺");
        Highlight(_btnDetail, _currentView == "详细数据");
        Highlight(_btnFolder, _currentView == "文件夹");
    }

    private static void Highlight(Button btn, bool active)
    {
        btn.Background = ThemePalette.GetBrush(active ? ThemeToken.Accent : ThemeToken.PanelBack);
        btn.Foreground = ThemePalette.GetBrush(active ? "#FFFFFF" : ThemeToken.TextPrimary);
    }

    // ---------- 播放 / 入库 ----------

    private void PlayVideo(VideoTrack track) => PlayRequested?.Invoke(track);

    /// <summary>输入在线网址：直接播放并自动加入视频列表（网址仅落盘，不在列表显示）；按网址去重。</summary>
    public void PlayOnlineUrl(string url)
    {
        url = url.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out _)) return;

        var track = _videos.FirstOrDefault(v => !v.IsLocal &&
            string.Equals(v.Url, url, StringComparison.OrdinalIgnoreCase));
        if (track is null)
        {
            track = new VideoTrack
            {
                IsLocal = false,
                Title = GuessTitle(url),
                Url = url,
            };
            _videos.Add(track);
            VideoStore.Save(_videos);
            ApplyFilterList();
        }
        PlayRequested?.Invoke(track);
    }

    public void ApplyFilter(string text)
    {
        _filter = text?.Trim() ?? "";
        ApplyFilterList();
    }

    public void SubmitOnlineUrl(string text)
    {
        text = text?.Trim() ?? "";
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            PlayOnlineUrl(text);
            return;
        }
        _filter = text;
        ApplyFilterList();
    }

    // ---------- 手动添加 / 自动扫描 ----------

    private async Task ManualAddAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var patterns = VideoExtensions.Select(e => "*" + e).ToArray();
        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true,
                Title = "选择视频文件（可多选）",
                FileTypeFilter = new[] { new FilePickerFileType("视频文件") { Patterns = patterns }, FilePickerFileTypes.All },
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("视频文件选择器异常", ex);
            return;
        }
        if (files.Count == 0) return;

        foreach (var f in files)
        {
            string? path = f?.Path?.LocalPath;
            if (!string.IsNullOrEmpty(path)) AddLocalFile(path);
        }
        VideoStore.Save(_videos);
        ApplyFilterList();
        _ = ProbeMissingDurationsAsync();
    }

    /// <summary>打开视频扫描弹窗；确认后规则已保存，立即重扫目录。</summary>
    private async Task OpenScanDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var settings = SettingsStore.Load();
        bool confirmed = await VideoScanDialog.ShowAsync(owner, settings);
        if (confirmed) await ScanVideoDirsAsync();
    }

    /// <summary>按设置目录与格式规则重扫视频（结果驻留内存，不写入 videos.json）。</summary>
    private async Task ScanVideoDirsAsync()
    {
        var settings = SettingsStore.Load();
        var dirs = settings.视频目录.Split(
            '|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool allFormat = settings.视频格式规则 != "常见格式";

        _scanned = await Task.Run(() =>
        {
            var result = new List<VideoTrack>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in dirs)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                foreach (var f in SafeEnumerate(dir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (!VideoExtensions.Contains(ext)) continue;
                    if (!allFormat && !CommonVideoExtensions.Contains(ext)) continue;
                    if (!seen.Add(f)) continue;
                    var info = new FileInfo(f);
                    result.Add(new VideoTrack
                    {
                        IsLocal = true,
                        FilePath = f,
                        Title = Path.GetFileNameWithoutExtension(f),
                        Format = ext.TrimStart('.').ToLowerInvariant(),
                        SizeBytes = info.Exists ? info.Length : null,
                    });
                }
            }
            return result;
        });

        ApplyFilterList();
    }

    /// <summary>加入单个本地视频（按路径去重），补大小/格式信息。</summary>
    private void AddLocalFile(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        if (_videos.Any(v => string.Equals(v.FilePath, path, StringComparison.OrdinalIgnoreCase))) return;

        var info = new FileInfo(path);
        _videos.Add(new VideoTrack
        {
            IsLocal = true,
            FilePath = path,
            Title = Path.GetFileNameWithoutExtension(path),
            Format = info.Extension.TrimStart('.').ToLowerInvariant(),
            SizeBytes = info.Exists ? info.Length : null,
        });
    }

    /// <summary>后台探测时长为 0 的本地视频；读到后回填列表并落盘，失败留待播放时引擎回填。</summary>
    private async Task ProbeMissingDurationsAsync()
    {
        var missing = _all
            .Where(v => v.IsLocal && v.Duration.Ticks == 0 && !string.IsNullOrEmpty(v.FilePath))
            .ToList();

        foreach (var t in missing)
        {
            var d = await Task.Run(() => VideoProbe.ReadDuration(t.FilePath!));
            if (d > TimeSpan.Zero)
            {
                t.Duration = d;
                Dispatcher.UIThread.Post(RefreshViewSources);
            }
        }
        VideoStore.Save(_videos);
    }

    /// <summary>删除选中视频：持久化来源同步落盘；扫描目录来源仅从内存移除。</summary>
    private void Remove(VideoTrack track)
    {
        _videos.Remove(track);
        _scanned.Remove(track);
        _all.Remove(track);
        VideoStore.Save(_videos);
        ApplyFilterList();
        if (ReferenceEquals(VideoPlayer.Instance.Current, track)) VideoPlayer.Instance.Stop();
    }

    /// <summary>
    /// 清空当前列表显示的部分：搜索筛选结果，或文件夹二级视图下当前目录内条目；未显示部分保留。
    /// 持久化来源（手动本地 + 在线）同步落盘；扫描目录来源仅从内存移除。
    /// </summary>
    private void ClearVisible()
    {
        IEnumerable<VideoTrack> visible = _filtered;
        if (_currentView == "文件夹" && _folderNav.Length > 0)
        {
            visible = _filtered.Where(t =>
                string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                    _folderNav, StringComparison.OrdinalIgnoreCase));
        }

        var removed = visible.ToList();
        if (removed.Count == 0) return;

        foreach (var t in removed)
        {
            _videos.Remove(t);
            _scanned.Remove(t);
            _all.Remove(t);
        }
        VideoStore.Save(_videos);
        ApplyFilterList();
    }

    // ---------- 位置菜单 ----------

    /// <summary>在资源管理器中定位并选中该文件。</summary>
    private static void OpenLocation(VideoTrack track)
    {
        if (string.IsNullOrEmpty(track.FilePath) || !File.Exists(track.FilePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"/select,\"{track.FilePath}\"",
            UseShellExecute = true,
        });
    }

    // ---------- 排序 ----------

    private void SortBy(VideoSortKey key)
    {
        _sortKey = key;
        ApplyFilterList();
    }

    private void ApplySort()
    {
        var cmp = _sortKey switch
        {
            VideoSortKey.Format => CompareText(v => v.Format),
            VideoSortKey.Size => CompareNum(v => v.SizeBytes ?? 0),
            VideoSortKey.Duration => CompareNum(v => v.Duration.Ticks),
            VideoSortKey.Folder => CompareFolder,
            _ => CompareText(v => v.Title),
        };
        _all.Sort(cmp);
    }

    /// <summary>按文件夹排序：先比所在目录完整路径，同目录再比标题。</summary>
    private static int CompareFolder(VideoTrack a, VideoTrack b)
    {
        string da = string.IsNullOrEmpty(a.FilePath) ? "" : Path.GetDirectoryName(a.FilePath) ?? "";
        string db = string.IsNullOrEmpty(b.FilePath) ? "" : Path.GetDirectoryName(b.FilePath) ?? "";
        int c = string.Compare(da, db, StringComparison.OrdinalIgnoreCase);
        if (c != 0) return c;
        return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
    }

    private static Comparison<VideoTrack> CompareText(Func<VideoTrack, string> key) =>
        (a, b) => string.Compare(key(a), key(b), StringComparison.OrdinalIgnoreCase);

    private static Comparison<VideoTrack> CompareNum(Func<VideoTrack, long> key) =>
        (a, b) => key(a).CompareTo(key(b));

    // ---------- 数据合并 / 视图同步 ----------

    /// <summary>合并持久化来源与扫描目录结果（按路径去重），排序后按关键词过滤并同步三视图。</summary>
    private void ApplyFilterList()
    {
        var merged = new List<VideoTrack>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in _videos.Concat(_scanned))
        {
            if (string.IsNullOrEmpty(t.FilePath) && t.IsLocal) continue;
            string key = t.IsLocal ? t.FilePath! : "url:" + t.Url;
            if (seen.Add(key)) merged.Add(t);
        }
        _all = merged;
        ApplySort();

        _filtered = string.IsNullOrWhiteSpace(_filter)
            ? _all
            : _all.Where(v =>
                v.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                v.Format.Contains(_filter, StringComparison.OrdinalIgnoreCase)).ToList();

        RefreshViewSources();

        // 二级目录保持过滤同步；当前目录已无匹配则回落一级网格
        if (_folderNav.Length > 0)
        {
            bool stillHere = _filtered.Any(t =>
                string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                    _folderNav, StringComparison.OrdinalIgnoreCase));
            if (stillHere) ShowFolderDetail();
            else _folderNav = "";
        }

        ApplyViewVisibility();
    }

    /// <summary>把当前过滤结果同步到三个视图（不重算合并/过滤）。</summary>
    private void RefreshViewSources()
    {
        _detailList.ItemsSource = _filtered.ToList();
        _tileList.ItemsSource = _filtered.ToList();
        RefreshFolderGroups();
        if (_folderNav.Length > 0) _folderDetail.ItemsSource = _filtered
            .Where(t => string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                _folderNav, StringComparison.OrdinalIgnoreCase)).ToList();
        VideoPlayer.Instance.SetPlaylist(_filtered);
    }

    // ---------- 右键菜单 ----------

    private ContextMenu BuildVideoMenu()
    {
        VideoTrack? Current() =>
            _detailList.SelectedItem as VideoTrack ??
            _tileList.SelectedItem as VideoTrack ??
            _folderDetail.SelectedItem as VideoTrack;

        var menu = new ContextMenu();
        menu.Items.Add(Item("播放", () => { if (Current() is { } t) PlayVideo(t); }));
        menu.Items.Add(Item("打开文件所在位置", () => { if (Current() is { } t) OpenLocation(t); }));
        menu.Items.Add(new Separator());

        var sortRoot = Item("排序方式");
        var sortItems = new List<(MenuItem Item, VideoSortKey Key)>
        {
            (SortItem("名字", VideoSortKey.Title), VideoSortKey.Title),
            (SortItem("格式", VideoSortKey.Format), VideoSortKey.Format),
            (SortItem("大小", VideoSortKey.Size), VideoSortKey.Size),
            (SortItem("时长", VideoSortKey.Duration), VideoSortKey.Duration),
            (SortItem("文件夹", VideoSortKey.Folder), VideoSortKey.Folder),
        };
        foreach (var (mi, _) in sortItems) sortRoot.Items.Add(mi);
        menu.Items.Add(sortRoot);

        var removeItem = Item("删除", () => { if (Current() is { } t) Remove(t); });
        var downloadItem = Item("下载", () => { if (Current() is { } t) _ = DownloadAsync(t); });

        menu.Opening += (_, _) =>
        {
            var t = Current();
            bool local = t is { IsLocal: true };
            removeItem.IsVisible = true;
            downloadItem.IsVisible = !local;
            foreach (var (mi, key) in sortItems) mi.Icon = key == _sortKey ? CheckGlyph() : null;
        };
        menu.Items.Add(removeItem);
        menu.Items.Add(downloadItem);

        menu.Items.Add(new Separator());
        menu.Items.Add(Item("清空列表", ClearVisible));

        return menu;
    }

    /// <summary>为普通 ListBox 挂载右键菜单：右键选中所在行，空白区 Opening 取消。</summary>
    private static void AttachListMenu(ListBox listBox, ContextMenu menu)
    {
        bool rightOnItem = false;
        listBox.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(listBox).Properties.IsRightButtonPressed) return;
            rightOnItem = false;
            if (e.Source is Visual src)
            {
                var row = src.FindAncestorOfType<ListBoxItem>();
                if (row?.DataContext is VideoTrack track)
                {
                    listBox.SelectedItem = track;
                    rightOnItem = true;
                }
            }
        }, RoutingStrategies.Bubble, true);

        listBox.ContextMenu = menu;
        menu.Opening += (_, e) =>
        {
            if (!rightOnItem) e.Cancel = true;
        };
    }

    /// <summary>下载在线视频到系统下载目录（简单流式保存）。</summary>
    private async Task DownloadAsync(VideoTrack track)
    {
        if (track.IsLocal || string.IsNullOrEmpty(track.Url)) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            var bytes = await http.GetByteArrayAsync(track.Url).ConfigureAwait(false);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, SanitizeFileName(track.Title) + ".mp4");
            await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false);
            AppLog.Info("视频已下载：" + file);
        }
        catch (Exception ex)
        {
            AppLog.Warn("视频下载失败：" + track.Title, ex);
        }
    }

    // ---------- 辅助 ----------

    private static string GuessTitle(string url)
    {
        try
        {
            var u = new Uri(url);
            var name = Path.GetFileName(u.AbsolutePath);
            return string.IsNullOrWhiteSpace(name) ? u.Host : Path.GetFileNameWithoutExtension(name);
        }
        catch { return url; }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "video";
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    private static IEnumerable<string> SafeEnumerate(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] files = Array.Empty<string>();
            string[] dirs = Array.Empty<string>();
            try { files = Directory.GetFiles(dir); } catch { continue; }
            try { dirs = Directory.GetDirectories(dir); } catch { }
            foreach (var f in files) yield return f;
            foreach (var d in dirs) pending.Push(d);
        }
    }

    private static TextBlock BuildCenterHint(string text) => new()
    {
        Text = text, FontSize = 13,
        Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    private static Grid WrapInGrid(Control list, Control hint)
    {
        var g = new Grid();
        g.Children.Add(hint);
        g.Children.Add(list);
        return g;
    }

    private static MenuItem Item(string header, Action? onClick = null)
    {
        var mi = new MenuItem { Header = header };
        if (onClick is not null) mi.Click += (_, _) => onClick();
        return mi;
    }

    private MenuItem SortItem(string header, VideoSortKey key)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => SortBy(key);
        return mi;
    }

    private static TextBlock CheckGlyph() => new()
    {
        Text = "✓", FontSize = 12, FontWeight = FontWeight.SemiBold,
    };
}

/// <summary>视频列表排序字段。</summary>
public enum VideoSortKey
{
    Title,
    Format,
    Size,
    Duration,
    Folder,
}
