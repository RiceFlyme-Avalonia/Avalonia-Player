using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core.Models;
using Player.Core.Player;
using Player.Core.Playlist;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 我的歌单页：左侧歌单侧栏（新建/重命名/删除/清空），右侧当前歌单曲目列表。
/// 双击曲目播放；右键支持下一首、从歌单移除、播放全部。歌单数据由 <see cref="PlaylistManager"/> 持久化。
/// </summary>
public class PlaylistPage : UserControl
{
    private readonly ListBox _sideList;
    private readonly SongListView _trackView;
    private readonly TextBlock _sideEmpty;
    private readonly TextBlock _trackEmpty;
    private readonly Button _btnRename, _btnDelete, _btnClear;
    private string? _currentId;

    /// <summary>开始播放时触发（无参），供主窗切换到播放页。</summary>
    public event Action? PlaybackStarted;

    /// <summary>当前歌单曲目数量文本（状态栏用）。</summary>
    public string CountText => CurrentPlaylist is { } p && p.Items.Count > 0 ? $"共 {p.Items.Count} 首" : "";

    private PlaylistItem? CurrentPlaylist => PlaylistManager.Get(_currentId ?? "");

    public PlaylistPage()
    {
        // ---------- 左侧歌单侧栏 ----------
        _sideList = new ListBox
        {
            Background = ThemePalette.GetBrush(ThemeToken.GroupBack),
            BorderThickness = new Thickness(0),
            SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<PlaylistItem>((p, _) => p is null ? null : BuildSideRow(p)),
        };
        _sideList.SelectionChanged += (_, _) =>
        {
            if (_sideList.SelectedItem is PlaylistItem p)
            {
                _currentId = p.Id;
                LoadTracks();
            }
        };
        _sideEmpty = new TextBlock
        {
            Text = "还没有歌单",
            FontSize = 12,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var sideHost = new Grid { Background = ThemePalette.GetBrush(ThemeToken.GroupBack) };
        sideHost.Children.Add(_sideEmpty);
        sideHost.Children.Add(_sideList);

        // ---------- 右侧曲目 ----------
        _trackView = new SongListView();
        _trackView.ItemActivated += OnActivated;
        _trackEmpty = new TextBlock
        {
            Text = "当前歌单为空，可从在线搜索、本地歌曲或播放列表右键“添加到歌单”",
            FontSize = 13,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var trackHost = new Grid();
        trackHost.Children.Add(_trackEmpty);
        trackHost.Children.Add(_trackView);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*"), Background = ThemePalette.GetBrush(ThemeToken.WindowBack) };
        Grid.SetColumn(sideHost, 0);
        Grid.SetColumn(trackHost, 1);
        body.Children.Add(sideHost);
        body.Children.Add(trackHost);

        // ---------- 顶部工具行 ----------
        var bar = new DockPanel { Height = 44, Margin = new Thickness(12, 6, 12, 4) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var btnNew = new Button { Content = "新建歌单", Classes = { "FlatButton" }, Height = 30, MinWidth = 88, Padding = new Thickness(12, 0) };
        btnNew.Click += (_, _) => NewPlaylistAsync();
        _btnRename = new Button { Content = "重命名", Classes = { "FlatButton" }, Height = 30, MinWidth = 76, Padding = new Thickness(12, 0) };
        _btnRename.Click += (_, _) => RenameSelectedAsync();
        _btnDelete = new Button { Content = "删除歌单", Classes = { "FlatButton" }, Height = 30, MinWidth = 88, Padding = new Thickness(12, 0) };
        _btnDelete.Click += (_, _) => DeleteSelected();
        _btnClear = new Button { Content = "清空曲目", Classes = { "FlatButton" }, Height = 30, MinWidth = 88, Padding = new Thickness(12, 0) };
        _btnClear.Click += (_, _) => ClearSelected();
        left.Children.Add(btnNew);
        left.Children.Add(_btnRename);
        left.Children.Add(_btnDelete);
        left.Children.Add(_btnClear);
        DockPanel.SetDock(left, Dock.Left);
        bar.Children.Add(left);

        // 右侧曲目右键菜单
        _trackView.AttachContextMenu(BuildTrackMenu());

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;

        PlaylistManager.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RebuildSidebar);
        RebuildSidebar();
    }

    // ---------- 侧栏刷新 ----------

    private void RebuildSidebar()
    {
        var list = PlaylistManager.All.ToList();
        _sideList.ItemsSource = list;
        _sideEmpty.IsVisible = list.Count == 0;

        // 保留当前选中；歌单被删或为空时复位
        if (_currentId is null || list.All(p => p.Id != _currentId))
        {
            _currentId = list.Count > 0 ? list[0].Id : null;
            _sideList.SelectedItem = CurrentPlaylist;
        }
        UpdateToolbarState();
        LoadTracks();
    }

    private void LoadTracks()
    {
        var pl = CurrentPlaylist;
        var items = pl?.Items ?? new List<SongTrack>();
        _trackView.SetItems(items);
        _trackEmpty.IsVisible = items.Count == 0;
        _trackView.IsVisible = items.Count > 0;
        UpdateToolbarState();
    }

    private void UpdateToolbarState()
    {
        bool has = CurrentPlaylist is not null;
        _btnRename.IsEnabled = has;
        _btnDelete.IsEnabled = has;
        _btnClear.IsEnabled = has && CurrentPlaylist!.Items.Count > 0;
    }

    /// <summary>侧栏歌单行：音符图标 + 歌单名称（过长省略）。</summary>
    private static Control BuildSideRow(PlaylistItem pl)
    {
        var icon = new TextBlock
        {
            Text = "♪",
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        var name = new TextBlock
        {
            Text = pl.Name,
            FontSize = 12,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(10, 7),
            Children = { icon, name },
        };
    }

    // ---------- 歌单操作 ----------

    private async void NewPlaylistAsync()
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        var name = await NamePromptDialog.ShowAsync(owner!, "新建歌单", "歌单名称", "例如：我喜欢的歌");
        if (string.IsNullOrEmpty(name)) return;
        var pl = PlaylistManager.Create(name);
        _currentId = pl.Id;
        _sideList.SelectedItem = pl;
    }

    private async void RenameSelectedAsync()
    {
        var pl = CurrentPlaylist;
        if (pl is null) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var name = await NamePromptDialog.ShowAsync(owner!, "重命名歌单", "歌单名称", "新的名称", pl.Name);
        if (string.IsNullOrEmpty(name)) return;
        PlaylistManager.Rename(pl.Id, name);
    }

    private void DeleteSelected()
    {
        var pl = CurrentPlaylist;
        if (pl is null) return;
        PlaylistManager.Delete(pl.Id);
    }

    private void ClearSelected()
    {
        var pl = CurrentPlaylist;
        if (pl is null) return;
        PlaylistManager.Clear(pl.Id);
    }

    private void RemoveTrack(SongTrack track)
    {
        var pl = CurrentPlaylist;
        if (pl is null) return;
        PlaylistManager.RemoveTrack(pl.Id, track);
    }

    // ---------- 曲目菜单 / 播放 ----------

    private ContextMenu BuildTrackMenu()
    {
        SongTrack? Current() => _trackView.SelectedItem;
        var menu = new ContextMenu();
        menu.Items.Add(SongMenus.Item("播放", () => With(Current, OnActivated)));
        menu.Items.Add(SongMenus.Item("下一首播放", () => With(Current, t => VlcPlayer.Instance.PlayNext(t))));
        menu.Items.Add(SongMenus.Item("从歌单移除", () => With(Current, RemoveTrack)));
        menu.Items.Add(new Separator());
        menu.Items.Add(SongMenus.Item("播放全部", PlayAll));
        return menu;
    }

    private void OnActivated(SongTrack track)
    {
        VlcPlayer.Instance.PlayOnlyThis(track);
        PlaybackStarted?.Invoke();
    }

    private void PlayAll()
    {
        var pl = CurrentPlaylist;
        if (pl is null || pl.Items.Count == 0) return;
        VlcPlayer.Instance.SetQueueAndPlay(pl.Items, 0);
        PlaybackStarted?.Invoke();
    }

    private static void With(Func<SongTrack?> current, Action<SongTrack> action)
    {
        if (current() is { } t) action(t);
    }
}
