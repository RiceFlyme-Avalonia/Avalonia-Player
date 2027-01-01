using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Player.Core;
using Player.Core.Local;
using Player.Core.Models;
using Player.Core.Player;
using Player.Core.Playlist;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 本地歌曲页：顶部【手动添加】【自动扫描文件夹】+ 视图切换（详细数据 / 平铺 / 文件夹）。
/// 歌曲唯一数据源是 config\local-songs.json（<see cref="LocalSongStore"/>）：
/// 启动只读取该文件、不扫描任何目录；手动扫描/手动添加/右键加入/下载完成按路径合并入库；
/// 清空、移除、批量删除只改 JSON（磁盘文件保留），仅“删除文件”菜单会删盘。
/// 三种视图共享同一份过滤/排序数据；右键支持播放、下一首、打开位置、排序与再搜索。
/// 文件夹视图为两级导航：一级只以大图标列出文件夹，进入后二级以详细数据视图显示该目录歌曲。
/// </summary>
public class LocalPage : UserControl
{
    // 详细数据视图
    private readonly SongListView _detailView = new();
    // 平铺视图
    private readonly ListBox _tileList;
    private readonly TextBlock _tileEmpty;
    // 文件夹视图：一级文件夹网格 + 二级目录内歌曲详情
    private readonly ItemsControl _folderGrid;
    private readonly Grid _folderDetailHost;
    private readonly SongListView _folderDetail = new();
    private readonly TextBlock _folderTitle;
    private readonly TextBlock _folderEmpty;

    private readonly Grid _viewHost;
    private readonly TextBlock _emptyHint;

    private List<SongTrack> _all = new();
    private List<SongTrack> _filtered = new();
    private string _filter = "";
    private SongSortKey _sortKey = SongSortKey.Title;
    private string _currentView;
    private string _folderNav = "";   // 文件夹视图二级所在目录，"" = 一级文件夹网格

    private Button _btnTile = null!, _btnDetail = null!, _btnFolder = null!;
    private Button _btnBatch = null!;
    private bool _batchMode;
    /// <summary>一键去重筛选模式：列表只保留重复组内的曲目（运行期临时状态）。</summary>
    private bool _dedupOnly;

    /// <summary>首次启动一次性固化迁移任务（local-songs.json 不存在时扫描旧目录并落盘）；之后启动只读 JSON。</summary>
    private Task? _initialLoadTask;

    /// <summary>本地开始播放时触发（无参），供 MainWindow 切换到播放页。</summary>
    public event Action? PlaybackStarted;

    /// <summary>请求以关键词进行在线搜索（由 MainWindow 接线，负责模式切换）。</summary>
    public Action<string>? SearchRequested;

    /// <summary>当前显示数量文本（状态栏用）。</summary>
    public string CountText => _filtered.Count > 0 ? $"共 {_filtered.Count} 首" : "";

    /// <summary>最近一次扫描被跳过的加密音频文件数（.kgm/.kgg 等），供手动添加/扫描后提示。</summary>
    public int LastEncryptedSkipped { get; private set; }

    /// <summary>用户主动“自动扫描”前请求 MainWindow 清空全局搜索框（避免旧筛选词把新结果滤空）。</summary>
    public event Action? ClearSearchRequested;

    public LocalPage()
    {
        // 初始视图从设置恢复（校验合法值）
        var saved = SettingsStore.Load();
        _currentView = PlayerSettings.KnownLocalViews.Contains(saved.本地视图)
            ? saved.本地视图 : "详细数据";

        _emptyHint = new TextBlock
        {
            Text = "还没有本地歌曲，可点击上方【手动添加】或【自动扫描文件夹】添加",
            FontSize = 13,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        // ---------- 平铺视图 ----------
        _tileEmpty = BuildCenterHint("当前视图没有匹配的歌曲");
        _tileList = new ListBox
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Margin = new Thickness(10) }),
            ItemTemplate = new FuncDataTemplate<SongTrack>((t, _) => t is null ? null : BuildTileCard(t)),
        };
        _tileList.DoubleTapped += (_, _) =>
        {
            if (_tileList.SelectedItem is SongTrack t) OnActivated(t);
        };

        // ---------- 文件夹视图：一级文件夹网格 ----------
        _folderGrid = new ItemsControl
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Margin = new Thickness(10) }),
            ItemTemplate = new FuncDataTemplate<FolderItem>((f, _) => f is null ? null : BuildFolderCard(f)),
        };

        // ---------- 文件夹视图：二级目录内歌曲（详细数据） ----------
        _folderEmpty = BuildCenterHint("当前文件夹没有匹配的歌曲");
        _folderTitle = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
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

        _folderDetailHost = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(_folderDetail, 1);
        _folderDetailHost.Children.Add(topBar);
        _folderDetailHost.Children.Add(_folderEmpty);
        _folderDetailHost.Children.Add(_folderDetail);

        // ---------- 详细视图接线 ----------
        _detailView.ItemActivated += OnActivated;
        _folderDetail.ItemActivated += OnActivated;

        // ---------- 视图宿主：三个视图叠加，切换显隐 ----------
        _viewHost = new Grid();
        _viewHost.Children.Add(_detailView);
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

        // 三个视图各自挂载独立的本地右键菜单（共享实例会导致 Opening 命中状态互相覆盖、菜单被取消）。
        var menuDetail = BuildLocalMenu();
        var menuTile = BuildLocalMenu();
        var menuFolder = BuildLocalMenu();
        _detailView.AttachContextMenu(menuDetail);
        AttachPlainListBoxMenu(_tileList, menuTile);
        _folderDetail.AttachContextMenu(menuFolder);

        ApplyViewVisibility();
    }

    /// <summary>构建本地右键菜单；current 统一从三个视图的当前选中项取。</summary>
    private ContextMenu BuildLocalMenu()
    {
        SongTrack? Current() =>
            _detailView.SelectedItem ?? _tileList.SelectedItem as SongTrack ?? _folderDetail.SelectedItem;

        return SongMenus.BuildLocal(
            Current,
            OnActivated,
            t => VlcPlayer.Instance.PlayNext(t),
            PlayAll,
            OpenLocation,
            SortBy,
            () => _sortKey,
            kw => SearchRequested?.Invoke(kw),
            async () => await ClearVisibleAsync(),
            () => TopLevel.GetTopLevel(this) as Window,
            AddToPlaylist,
            ToggleBatch,
            RunDedup,
            DeleteChecked,
            () => _batchMode,
            ShowInfo,
            DeleteFile,
            RemoveTrackSingle,
            () => _ = DeleteCheckedWithFilesAsync());
    }

    /// <summary>仅从歌曲库移除曲目（保留磁盘文件）：从 local-songs.json 摘除并刷新。</summary>
    private void RemoveTrackSingle(SongTrack track) => RemoveTracks(new[] { track });

    /// <summary>打开歌曲信息弹窗（批量态下仍可对单曲查看）。</summary>
    private async void ShowInfo(SongTrack track)
    {
        await TrackInfoDialog.ShowAsync(TopLevel.GetTopLevel(this) as Window, track);
    }

    /// <summary>删除曲目并连同磁盘文件一起删除（区别于摘列表保留文件）。</summary>
    private void DeleteFile(SongTrack track)
    {
        if (string.IsNullOrEmpty(track.FilePath)) return;
        try
        {
            if (System.IO.File.Exists(track.FilePath))
                System.IO.File.Delete(track.FilePath);
        }
        catch { /* 文件占用/无权限时仍从列表摘除，避免卡住 */ }
        RemoveTracks(new[] { track });
    }

    /// <summary>构建顶部工具行：左侧添加按钮，右侧视图切换。</summary>
    private Grid BuildToolBar()
    {
        var bar = new Grid { Height = 44 };
        bar.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        bar.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Pixel)));
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

        // 左：手动添加 / 自动扫描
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
        _btnBatch = new Button
        {
            Content = "批量操作", Classes = { "FlatButton" },
            Height = 30, MinWidth = 88, Padding = new Thickness(12, 0),
        };
        _btnBatch.Click += (_, _) => ToggleBatch();
        leftGroup.Children.Add(manualBtn);
        leftGroup.Children.Add(scanBtn);
        leftGroup.Children.Add(_btnBatch);
        Grid.SetColumn(leftGroup, 0);
        Grid.SetRow(leftGroup, 0);

        // 右：视图切换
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

    /// <summary>创建视图切换按钮，点击切换视图。</summary>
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
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => SwitchView(view);
        return btn;
    }

    // ---------- 平铺卡片（横向条目：左封面 + 右歌名/歌手） ----------

    /// <summary>构建平铺条目卡：左侧方形封面，右侧两行（歌名粗体、歌手灰色）。</summary>
    private Control BuildTileCard(SongTrack track)
    {
        var card = new Border
        {
            Width = 290,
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

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("48,*") };

        // 左：方形封面（异步加载，无封面显示音符占位）
        var coverBox = new Border
        {
            Width = 48,
            Height = 48,
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderBrush = ThemePalette.GetBrush(ThemeToken.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var img = new Image
        {
            Stretch = Stretch.UniformToFill,
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        var placeholder = new TextBlock
        {
            Text = "♪",
            FontSize = 22,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var coverInner = new Grid();
        coverInner.Children.Add(placeholder);
        coverInner.Children.Add(img);
        coverBox.Child = coverInner;
        _ = LoadCoverAsync(img, placeholder, track);
        Grid.SetColumn(coverBox, 0);

        // 右：歌名 + 歌手
        var textPanel = new StackPanel
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 4,
        };
        var title = new TextBlock
        {
            Text = track.Title,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var artist = new TextBlock
        {
            Text = track.Artist,
            FontSize = 11,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        textPanel.Children.Add(title);
        textPanel.Children.Add(artist);
        Grid.SetColumn(textPanel, 1);

        grid.Children.Add(coverBox);
        grid.Children.Add(textPanel);
        card.Child = grid;
        return card;
    }

    /// <summary>异步加载封面，成功后显示图片并隐藏占位。</summary>
    private static async Task LoadCoverAsync(Image img, Control placeholder, SongTrack track)
    {
        try
        {
            var bmp = await ImageLoader.LoadAsync(track.CoverUrl);
            if (bmp is not null)
            {
                img.Source = bmp;
                img.IsVisible = true;
                placeholder.IsVisible = false;
            }
        }
        catch { /* 加载失败保持占位 */ }
    }

    // ---------- 文件夹视图（两级导航） ----------

    /// <summary>文件夹一级条目：目录路径 + 内含歌曲数。</summary>
    private sealed class FolderItem
    {
        public string Dir { get; init; } = "";
        public int Count { get; init; }
        public string ShortName =>
            Path.GetFileName(Dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } n ? n : Dir;
    }

    /// <summary>构建文件夹大图标卡片：图标 + 目录名 + 歌曲数，点击进入该目录。</summary>
    private Control BuildFolderCard(FolderItem folder)
    {
        var panel = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };

        var icon = new TextBlock
        {
            Text = IconFont.Folder,
            FontFamily = new FontFamily(IconFont.Family),
            FontSize = 40,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var name = new TextBlock
        {
            Text = folder.ShortName,
            FontSize = 12,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var count = new TextBlock
        {
            Text = $"{folder.Count} 首",
            FontSize = 11,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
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

    /// <summary>按当前过滤结果重建一级文件夹分组（目录去重、统计歌曲数）。</summary>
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

    /// <summary>进入某文件夹（二级），列出该目录内歌曲。</summary>
    private void EnterFolder(string dir)
    {
        _folderNav = dir;
        ShowFolderDetail();
    }

    /// <summary>返回一级文件夹网格。</summary>
    private void BackToFolders()
    {
        _folderNav = "";
        ApplyViewVisibility();
    }

    /// <summary>刷新二级目录内歌曲并显示详情视图。</summary>
    private void ShowFolderDetail()
    {
        var items = _filtered.Where(t =>
            string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                _folderNav, StringComparison.OrdinalIgnoreCase)).ToList();

        _folderTitle.Text = Path.GetFileName(_folderNav.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } n
            ? n : _folderNav;
        _folderDetail.SetItems(items);
        bool has = items.Count > 0;
        _folderEmpty.IsVisible = !has;
        _folderDetail.IsVisible = has;
        ApplyViewVisibility();
    }

    // ---------- 视图切换 ----------

    /// <summary>切换视图并持久化偏好，更新按钮高亮与内容显隐。</summary>
    private void SwitchView(string view)
    {
        if (!PlayerSettings.KnownLocalViews.Contains(view) || view == _currentView) return;
        _currentView = view;

        // 切出文件夹视图时复位到一级网格，避免再次进入停留在旧二级目录
        if (view != "文件夹") _folderNav = "";

        var s = SettingsStore.Load();
        s.本地视图 = view;
        SettingsStore.Save(s);

        ApplyViewVisibility();
        UpdateViewButtons();
    }

    /// <summary>根据当前视图显示对应控件，隐藏其他；空数据时显示总空提示。</summary>
    private void ApplyViewVisibility()
    {
        bool hasData = _all.Count > 0;
        _emptyHint.IsVisible = !hasData;
        _viewHost.IsVisible = hasData;

        _detailView.IsVisible = hasData && _currentView == "详细数据";
        _tileList.IsVisible = hasData && _currentView == "平铺";
        _tileEmpty.IsVisible = hasData && _currentView == "平铺" && _filtered.Count == 0;

        bool folder = hasData && _currentView == "文件夹";
        bool inFolder = folder && _folderNav.Length > 0;
        _folderGrid.IsVisible = folder && !inFolder;
        _folderDetailHost.IsVisible = inFolder;

        UpdateViewButtons();
    }

    /// <summary>更新视图按钮高亮：当前视图按钮用强调底色，其余保持默认。</summary>
    private void UpdateViewButtons()
    {
        Highlight(_btnTile, _currentView == "平铺");
        Highlight(_btnDetail, _currentView == "详细数据");
        Highlight(_btnFolder, _currentView == "文件夹");
    }

    private void Highlight(Button btn, bool active)
    {
        btn.Background = ThemePalette.GetBrush(active ? ThemeToken.Accent : ThemeToken.PanelBack);
        btn.Foreground = ThemePalette.GetBrush(active ? "#FFFFFF" : ThemeToken.TextPrimary);
    }

    // ---------- 手动添加 / 自动扫描 ----------

    /// <summary>
    /// 手动添加：文件选择器支持单个或多选，读取标签后合并进 local-songs.json。
    /// </summary>
    private async Task ManualAddAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;

        var patterns = LocalLibrary.SupportedExtensions.Select(e => "*" + e).ToArray();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            Title = "选择音频文件（可单选或多选）",
            FileTypeFilter = new[]
            {
                new FilePickerFileType("音频文件") { Patterns = patterns },
                FilePickerFileTypes.All,
            },
        });
        if (files.Count == 0) return;

        await AddExternalFilesAsync(files.Select(f => f.Path.LocalPath));
    }

    /// <summary>
    /// 把外部传入的本地文件路径（文件选择器、资源管理器右键“添加到本地歌曲”等）读取标签后
    /// 合并进 local-songs.json。供手动添加与外部命令复用。
    /// </summary>
    public async Task AddExternalFilesAsync(IEnumerable<string> paths)
    {
        var incoming = paths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Where(System.IO.File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (incoming.Count == 0) return;

        int encrypted = 0;
        var tracks = await Task.Run(() => LocalLibrary.ReadFiles(incoming, out encrypted));
        await AddExternalTracksAsync(tracks, encrypted);
    }

    /// <summary>
    /// 把已读取标签的本地曲目（外部命令已读，避免重复 TagLib）合并进歌曲库并刷新。
    /// 已在库中的同路径曲目跳过；encryptedSkipped 为本次被拦截的加密文件数，用于手动添加后的提示。
    /// </summary>
    public async Task AddExternalTracksAsync(IEnumerable<SongTrack> tracks, int encryptedSkipped = 0)
    {
        await EnsureInitialLoadedAsync();

        var list = tracks.Where(t => !string.IsNullOrWhiteSpace(t.FilePath)).ToList();
        LastEncryptedSkipped = encryptedSkipped;
        if (list.Count == 0)
        {
            await NotifyEncryptedSkippedAsync();
            return;
        }

        // 已在库的路径不再重复合并（外部命令可能对同一批文件重复触发）。
        var existingPaths = _all
            .Where(t => !string.IsNullOrWhiteSpace(t.FilePath))
            .Select(t => t.FilePath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fresh = list.Where(t => !existingPaths.Contains(t.FilePath!)).ToList();

        if (fresh.Count > 0)
        {
            _all = LocalSongStore.AddTracks(fresh, out int added, out int updated);
            AppLog.Info($"[本地添加] 新增 {added}，更新 {updated}，库内共 {_all.Count} 首，加密跳过 {encryptedSkipped}");
            ApplySort();
            ApplyFilter();
        }
        await NotifyEncryptedSkippedAsync();
    }

    /// <summary>打开自动扫描弹窗；确认后规则已保存，立即重新扫描。</summary>
    private async Task OpenScanDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var settings = SettingsStore.Load();
        bool confirmed = await ScanFolderDialog.ShowAsync(owner, settings);
        if (!confirmed) return;

        // 主动扫描 = 全新结果集：先清搜索词/文件夹导航/去重批量态，并让 MainWindow 同步清空全局搜索框，
        // 避免上一次残留的筛选词把新扫出的歌曲滤成 0 行（表现为加密提示后列表空白、批量按钮像失灵）。
        ResetTransientFilters();
        ClearSearchRequested?.Invoke();

        await Scan();
        await NotifyEncryptedSkippedAsync();

        // 模态弹窗关闭后到布局优先级再强制重绑/重排一次，规避 ListBox 虚拟化在模态关闭后未及时刷新。
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ApplyFilter();
            _detailView.InvalidateMeasure();
            _detailView.InvalidateArrange();
            _folderDetail.InvalidateMeasure();
            _folderDetail.InvalidateArrange();
        }, DispatcherPriority.Background);
    }

    /// <summary>手动添加/扫描后，若有加密格式文件被过滤，弹一次说明（启动自动扫描不调用）。</summary>
    private async Task NotifyEncryptedSkippedAsync()
    {
        if (LastEncryptedSkipped <= 0) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        int n = LastEncryptedSkipped;
        await ConfirmDialog.ShowAsync(
            owner,
            "已跳过加密音频",
            $"本次有 {n} 个加密格式文件（如 .kgm.flac、.kgg.flac、.kgma、.vpr 等）无法解码播放，" +
            "已在扫描阶段自动跳过、不会加入歌曲列表。这类文件通常受 DRM 保护，请使用对应平台的正版客户端下载。",
            "知道了");
    }

    /// <summary>
    /// 手动扫描“自动扫描文件夹”弹窗配置的目录（按时长/格式规则过滤），
    /// 结果按文件路径合并进 local-songs.json（新增/更新，不删除库中其它歌曲）。
    /// TagLib 读取放后台线程。启动时不调用本方法（启动只读 JSON）。
    /// </summary>
    public async Task Scan()
    {
        await EnsureInitialLoadedAsync();

        var settings = SettingsStore.Load();
        var dirs = LocalDirsStore.Load();
        var filter = LocalLibrary.BuildFilter(settings.扫描时长, settings.扫描格式);

        int encrypted = 0;
        var scanned = await Task.Run(() => LocalLibrary.Scan(dirs, filter, out encrypted));
        LastEncryptedSkipped = encrypted;

        _all = LocalSongStore.AddTracks(scanned, out int added, out int updated);

        // 数据合并后旧的去重分组/勾选已失效，统一退出临时筛选与批量模式（幂等）。
        ResetDedupAndBatch();

        AppLog.Info($"[本地扫描] 手动扫描目录 {dirs.Count} 个，候选返回 {scanned.Count} 首；新增 {added}，更新 {updated}，库内共 {_all.Count} 首，加密跳过 {encrypted}；搜索词='{_filter}' 视图={_currentView} 文件夹导航='{_folderNav}' 去重={_dedupOnly} 批量={_batchMode}");

        ApplySort();
        ApplyFilter();
    }

    /// <summary>退出“一键去重”临时筛选与批量模式，复位按钮、专辑表头与全部去重/勾选标记。数据重建后调用。</summary>
    private void ResetDedupAndBatch()
    {
        _dedupOnly = false;
        _batchMode = false;
        _detailView.SetBatchMode(false);
        _folderDetail.SetBatchMode(false);
        _btnBatch.Content = "批量操作";
        _detailView.SetAlbumHeader(false);
        _folderDetail.SetAlbumHeader(false);
        foreach (var t in _all)
        {
            t.DupGroup = -1;
            t.DupWorse = false;
            t.AlbumOverride = null;
            t.IsChecked = false;
        }
    }

    /// <summary>用户主动发起全新扫描前，清空会把结果滤空的临时状态：搜索词、文件夹二级导航、去重/批量。</summary>
    private void ResetTransientFilters()
    {
        _filter = "";
        _folderNav = "";
        ResetDedupAndBatch();
    }

    /// <summary>
    /// 清空当前列表显示的部分：搜索筛选结果，或文件夹二级视图下当前目录内条目；未显示部分保留。
    /// 先弹确认并标明实际范围与数量，可勾选同时删除磁盘文件；仅移除时只从 local-songs.json 摘除，
    /// 磁盘文件保留，之后可重新“自动扫描文件夹”或“手动添加”恢复。
    /// </summary>
    private async Task ClearVisibleAsync()
    {
        IEnumerable<SongTrack> visible = _filtered;
        string scope;
        if (_currentView == "文件夹" && _folderNav.Length > 0)
        {
            visible = _filtered.Where(t =>
                string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                    _folderNav, StringComparison.OrdinalIgnoreCase));
            string folder = Path.GetFileName(_folderNav.TrimEnd('\\', '/'));
            scope = $"当前文件夹「{(!string.IsNullOrEmpty(folder) ? folder : _folderNav)}」内";
        }
        else if (!string.IsNullOrWhiteSpace(_filter))
        {
            scope = $"当前搜索结果（关键词“{_filter.Trim()}”）";
        }
        else
        {
            scope = "本地歌曲列表";
        }

        var removed = visible.ToList();
        if (removed.Count == 0) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        int fileCount = removed.Count(t =>
            !string.IsNullOrEmpty(t.FilePath) && System.IO.File.Exists(t.FilePath));

        var (ok, deleteFiles) = await ConfirmDialog.ShowAsync(
            owner,
            "清空列表",
            $"将清空{scope}的 {removed.Count} 首歌曲。\n" +
            "默认仅从本地歌曲库移除（local-songs.json），磁盘文件保留；" +
            "之后可重新“自动扫描文件夹”或“手动添加”恢复。" +
            (fileCount > 0
                ? $"\n勾选下方选项可同时删除 {fileCount} 个磁盘文件，删除后不可恢复。"
                : "\n这些条目没有可删除的本地文件。"),
            "清空",
            fileCount > 0 ? "同时删除磁盘上的文件（不可恢复）" : null,
            checkboxDefault: false,
            danger: true);
        if (!ok) return;

        if (deleteFiles)
        {
            foreach (var t in removed)
            {
                if (string.IsNullOrEmpty(t.FilePath)) continue;
                try
                {
                    if (System.IO.File.Exists(t.FilePath)) System.IO.File.Delete(t.FilePath);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("清空列表删除磁盘文件失败：" + t.FilePath, ex);
                }
            }
        }

        RemoveTracks(removed);
    }

    // ---------- 批量操作 / 一键去重 ----------

    /// <summary>进入 / 退出批量模式：两个详细数据视图同步显示复选框并允许多选。</summary>
    private void ToggleBatch() => SetBatchModeUI(!_batchMode);

    /// <summary>设置批量模式状态并刷新视图与按钮文案；退出批量时复位去重标记与临时筛选。</summary>
    private void SetBatchModeUI(bool on)
    {
        AppLog.Info($"[本地批量] SetBatchModeUI({on})；进入前 _batchMode={_batchMode}，_all={_all.Count}，_filtered={_filtered.Count}，搜索词='{_filter}'");
        _batchMode = on;
        if (!on)
        {
            _dedupOnly = false;
            foreach (var t in _all) { t.DupGroup = -1; t.DupWorse = false; t.AlbumOverride = null; }
        }
        _detailView.SetBatchMode(on);
        _folderDetail.SetBatchMode(on);
        _btnBatch.Content = on ? "退出批量" : "批量操作";
        ApplyFilter();
    }

    /// <summary>
    /// 一键去重：按归一化歌名 + 歌手（不再按时长分桶）把本地曲目分组，
    /// 仅保留重复组内的曲目并按组排列；每组按音质（格式档位优先、其次文件大小）降序，
    /// 保留音质最好的一首，其余默认勾选为低音质待删。
    /// </summary>
    private void RunDedup()
    {
        if (_all.Count == 0) return;
        if (!_batchMode) SetBatchModeUI(true);

        // 复位上一次去重标记
        foreach (var t in _all) { t.DupGroup = -1; t.DupWorse = false; t.IsChecked = false; t.AlbumOverride = null; }

        int group = 0;
        var groups = _all.Where(t => t.IsLocal)
            .GroupBy(t => $"{Norm(t.Title)}|{Norm(t.Artist)}");

        foreach (var g in groups)
        {
            if (g.Count() < 2) continue;
            var ordered = g.OrderByDescending(QualityScore).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var t = ordered[i];
                t.DupGroup = group;
                // 去重态专辑列显示真实文件名（不含扩展名）
                t.AlbumOverride = t.FileName;
                // 音质最好的一首保留，其余勾选待删
                t.DupWorse = i != 0;
                t.IsChecked = t.DupWorse;
            }
            group++;
        }

        _dedupOnly = true;
        ApplyFilter();
        _detailView.PreCheck(_all.Where(t => t.DupWorse).ToHashSet());
        _folderDetail.PreCheck(_all.Where(t => t.DupWorse).ToHashSet());
    }

    /// <summary>批量移除当前勾选的本地曲目：只从 local-songs.json 摘除（磁盘文件保留）。</summary>
    private void DeleteChecked()
    {
        var checkedTracks = _detailView.CheckedItems()
            .Concat(_folderDetail.CheckedItems())
            .Distinct()
            .ToList();
        if (checkedTracks.Count == 0) return;
        RemoveTracks(checkedTracks);
    }

    /// <summary>
    /// 批量删除勾选并可同时删除磁盘文件（与单曲“删除(包含文件)”口径一致）。
    /// 确认框默认勾选“删除文件”，用户可取消改为仅从列表移除；文件被占用/无权限时仍摘除列表。
    /// </summary>
    private async Task DeleteCheckedWithFilesAsync()
    {
        var checkedTracks = _detailView.CheckedItems()
            .Concat(_folderDetail.CheckedItems())
            .Distinct()
            .ToList();
        if (checkedTracks.Count == 0) return;

        int fileCount = checkedTracks.Count(t =>
            !string.IsNullOrEmpty(t.FilePath) && System.IO.File.Exists(t.FilePath));

        var (ok, deleteFiles) = await ConfirmDialog.ShowAsync(
            TopLevel.GetTopLevel(this) as Window,
            "批量删除勾选",
            $"共勾选 {checkedTracks.Count} 首（其中 {fileCount} 个本地文件）。\n" +
            "默认同时删除磁盘文件且不可恢复；取消勾选则仅从列表移除（文件保留）。",
            "删除",
            "同时删除磁盘上的文件（不可恢复）",
            checkboxDefault: true,
            danger: true);
        if (!ok) return;

        if (deleteFiles)
        {
            foreach (var t in checkedTracks)
            {
                if (string.IsNullOrEmpty(t.FilePath)) continue;
                try
                {
                    if (System.IO.File.Exists(t.FilePath)) System.IO.File.Delete(t.FilePath);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("批量删除磁盘文件失败：" + t.FilePath, ex);
                }
            }
        }
        RemoveTracks(checkedTracks);
    }

    /// <summary>
    /// 按显式曲目列表移除：从 local-songs.json 与内存列表摘除（不删除磁盘文件），然后刷新。
    /// 以磁盘 JSON 最新内容为基准移除，避免与下载线程并发入库互相覆盖。
    /// </summary>
    private void RemoveTracks(IEnumerable<SongTrack> removed)
    {
        var removedPaths = removed
            .Where(t => !string.IsNullOrEmpty(t.FilePath))
            .Select(t => t.FilePath!)
            .ToList();

        // 原子移除（锁内读-改-写），避免与下载线程并发入库互相覆盖。
        _all = LocalSongStore.RemovePaths(removedPaths);
        ApplyFilter();
    }

    /// <summary>音质评分：格式档位优先，其次文件大小；分越高音质越好。</summary>
    private static long QualityScore(SongTrack t) =>
        FormatRank(t.Format) * 10_000_000_000L + (t.SizeBytes ?? 0);

    /// <summary>格式档位：无损 &gt; 有损压缩 &gt; 常规压缩；未知格式最低。</summary>
    private static int FormatRank(string f) => (f ?? "").ToLowerInvariant() switch
    {
        "flac" or "ape" or "wav" or "alac" or "aiff" or "aif" => 3,
        "m4a" or "aac" or "opus" => 2,
        "mp3" or "ogg" or "wma" => 1,
        _ => 0
    };

    /// <summary>归一化文本：去空白、转小写，用于去重分组比较。</summary>
    private static string Norm(string s) =>
        new string((s ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();

    /// <summary>设置过滤关键词并刷新。</summary>
    public void ApplyFilter(string text)
    {
        _filter = text?.Trim() ?? "";
        ApplyFilter();
    }

    /// <summary>按指定字段排序并刷新（保持当前过滤）。</summary>
    public void SortBy(SongSortKey key)
    {
        _sortKey = key;
        ApplySort();
        ApplyFilter();
    }

    /// <summary>
    /// 启动 / 设置保存后刷新：先确保首次一次性迁移完成，再以 local-songs.json 为准重新加载。
    /// 启动本身绝不扫描目录；仅当歌曲库文件不存在（首次升级）时做一次固化迁移，之后只读 JSON。
    /// </summary>
    public async Task RefreshFromSettings()
    {
        await EnsureInitialLoadedAsync();
        _all = LocalSongStore.LoadTracks();
        ResetDedupAndBatch();
        ApplySort();
        ApplyFilter();
    }

    /// <summary>下载完成等后台已写入 JSON 后，静默重载并刷新（不主动退出批量/去重临时态）。</summary>
    public async Task ReloadFromStoreAsync()
    {
        await EnsureInitialLoadedAsync();
        _all = LocalSongStore.LoadTracks();
        ApplySort();
        ApplyFilter();
    }

    /// <summary>保证首次迁移只执行一次（并发调用共用同一个任务）。</summary>
    private Task EnsureInitialLoadedAsync() => _initialLoadTask ??= LoadInitialAsync();

    /// <summary>
    /// 首次加载：local-songs.json 已存在则直接读取；不存在时（旧版本升级）把当前扫描目录与
    /// 旧“手动文件”一次性扫描、合并并固化到 JSON。旧“忽略文件”黑名单已废弃，迁移时不再应用。
    /// </summary>
    private async Task LoadInitialAsync()
    {
        if (LocalSongStore.Exists())
        {
            _all = LocalSongStore.LoadTracks();
        }
        else
        {
            var settings = SettingsStore.Load();
            var dirs = LocalDirsStore.Load();
            var manualFiles = settings.手动文件.Split(
                '|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var filter = LocalLibrary.BuildFilter(settings.扫描时长, settings.扫描格式);

            int encryptedScan = 0, encryptedManual = 0;
            var scanned = await Task.Run(() => LocalLibrary.Scan(dirs, filter, out encryptedScan));
            var manual = await Task.Run(() => LocalLibrary.ReadFiles(manualFiles, out encryptedManual));
            LastEncryptedSkipped = encryptedScan + encryptedManual;

            // 锁内“首次判断 + 合并 + 落盘”原子完成：保留迁移期间并发下载/外部命令入库的歌曲；
            // 即使扫描为空也写入 [] 标记，避免以后每次启动重复扫描。绝不用旧快照整体覆盖。
            _all = LocalSongStore.InitializeAndMerge(scanned.Concat(manual), out int added, out int updated);
            AppLog.Info($"[本地歌曲] 首次升级固化到 local-songs.json：扫描目录 {dirs.Count} 个，新增 {added}，更新 {updated}，共 {_all.Count} 首，加密跳过 {LastEncryptedSkipped}");
        }

        ResetDedupAndBatch();
        ApplySort();
        ApplyFilter();
    }

    /// <summary>双击/回车激活：只把该首加入队列并播放（不清空队列）。</summary>
    private void OnActivated(SongTrack track)
    {
        VlcPlayer.Instance.PlayOnlyThis(track);
        PlaybackStarted?.Invoke();
    }

    /// <summary>播放全部：把当前过滤结果整组入队，从第一首开始播放。</summary>
    private void PlayAll()
    {
        if (_filtered.Count == 0) return;
        VlcPlayer.Instance.SetQueueAndPlay(_filtered, 0);
        PlaybackStarted?.Invoke();
    }

    /// <summary>把选中歌曲加入指定歌单。</summary>
    private static void AddToPlaylist(SongTrack track, string playlistId)
    {
        PlaylistManager.AddTracks(playlistId, new[] { track });
    }

    /// <summary>在资源管理器中定位并选中该文件。</summary>
    private static void OpenLocation(SongTrack track)
    {
        if (string.IsNullOrEmpty(track.FilePath) || !System.IO.File.Exists(track.FilePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"/select,\"{track.FilePath}\"",
            UseShellExecute = true
        });
    }

    /// <summary>按当前排序字段对全量列表排序。</summary>
    private void ApplySort()
    {
        var cmp = _sortKey switch
        {
            SongSortKey.Artist => CompareText(a => a.Artist),
            SongSortKey.Album => CompareText(a => a.Album),
            SongSortKey.Duration => CompareNum(a => a.Duration.Ticks),
            SongSortKey.Size => CompareNum(a => a.SizeBytes ?? 0),
            SongSortKey.Format => CompareText(a => a.Format),
            SongSortKey.Folder => CompareFolder,
            _ => CompareText(a => a.Title)
        };
        _all.Sort(cmp);
    }

    /// <summary>
    /// 按文件夹排序：先比文件所在目录完整路径（同文件夹聚拢），
    /// 目录相同再比歌曲名，保证同文件夹内有序。
    /// </summary>
    private static int CompareFolder(SongTrack a, SongTrack b)
    {
        string da = string.IsNullOrEmpty(a.FilePath) ? "" : Path.GetDirectoryName(a.FilePath) ?? "";
        string db = string.IsNullOrEmpty(b.FilePath) ? "" : Path.GetDirectoryName(b.FilePath) ?? "";
        int c = string.Compare(da, db, StringComparison.OrdinalIgnoreCase);
        if (c != 0) return c;
        return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
    }

    private static Comparison<SongTrack> CompareText(Func<SongTrack, string> key) =>
        (a, b) => string.Compare(key(a), key(b), StringComparison.OrdinalIgnoreCase);

    private static Comparison<SongTrack> CompareNum(Func<SongTrack, long> key) =>
        (a, b) => key(a).CompareTo(key(b));

    private void ApplyFilter()
    {
        // 防御：去重分组只在“一键去重”时计算；重新扫描/数据重建后 DupGroup 全部回到 -1。
        // 若仍停留在去重筛选态，会把列表过滤成空白，此时自动退出该临时筛选（批量勾选态由 Scan/退出按钮负责）。
        if (_dedupOnly && !_all.Any(t => t.DupGroup >= 0))
            _dedupOnly = false;

        IEnumerable<SongTrack> pool = _all;

        // 去重筛选模式：只列重复组内曲目（按组号相邻排列）
        if (_dedupOnly) pool = pool.Where(t => t.DupGroup >= 0);

        if (!string.IsNullOrWhiteSpace(_filter))
            pool = pool.Where(t =>
                t.Title.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                t.Artist.Contains(_filter, StringComparison.OrdinalIgnoreCase) ||
                t.Album.Contains(_filter, StringComparison.OrdinalIgnoreCase));

        _filtered = pool.ToList();

        // 同步三个视图
        _detailView.SetItems(_filtered);
        _tileList.ItemsSource = _filtered.ToList();
        RefreshFolderGroups();

        // 二级目录保持过滤同步；若当前目录已无匹配，回落到一级网格
        if (_folderNav.Length > 0)
        {
            bool stillHere = _filtered.Any(t =>
                string.Equals(Path.GetDirectoryName(t.FilePath) ?? "",
                    _folderNav, StringComparison.OrdinalIgnoreCase));
            if (stillHere) ShowFolderDetail();
            else _folderNav = "";
        }

        // 去重态下“专辑”列表头改为“歌曲文件名”，退出筛选恢复“专辑”
        _detailView.SetAlbumHeader(_dedupOnly);
        _folderDetail.SetAlbumHeader(_dedupOnly);

        ApplyViewVisibility();

        // 诊断：有数据却被滤成 0 行时记录完整状态，便于区分“搜索词/去重/文件夹导航/视图可见性”。
        if (_all.Count > 0 && _filtered.Count == 0)
        {
            int detailItems = _detailView.AllItems().Count;
            AppLog.Warn($"[本地过滤] 有数据但结果为 0：_all={_all.Count} 搜索词='{_filter}' 去重={_dedupOnly} 批量={_batchMode} 视图={_currentView} 文件夹导航='{_folderNav}'；可见 detail={_detailView.IsVisible} tile={_tileList.IsVisible} folderGrid={_folderGrid.IsVisible} folderDetailHost={_folderDetailHost.IsVisible}；detailItems={detailItems}");
        }
    }

    // ---------- 通用辅助 ----------

    private static TextBlock BuildCenterHint(string text) => new()
    {
        Text = text,
        FontSize = 13,
        Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    /// <summary>把 ListBox 与居中提示包进一个 Grid。</summary>
    private static Grid WrapInGrid(Control list, Control hint)
    {
        var g = new Grid();
        g.Children.Add(hint);
        g.Children.Add(list);
        return g;
    }

    /// <summary>
    /// 为普通 ListBox 挂载右键菜单：右键选中所在行，空白区 Opening 时取消。
    /// 与 SongListView 内部逻辑一致（handledEventsToo=true 才能收到被内部处理的右键）。
    /// </summary>
    private static void AttachPlainListBoxMenu(ListBox listBox, ContextMenu menu)
    {
        bool rightOnItem = false;
        listBox.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(listBox).Properties.IsRightButtonPressed) return;
            rightOnItem = false;
            if (e.Source is Visual src)
            {
                var row = src.FindAncestorOfType<ListBoxItem>();
                if (row?.DataContext is SongTrack track)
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
}
