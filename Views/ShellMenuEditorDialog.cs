using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core;
using Player.Core.Playlist;
using Player.Core.Shell;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 资源管理器右键菜单编辑弹窗：
/// 顶层名称、三个固定项显隐、歌单子菜单总开关 + 每个歌单勾选/排序。
/// 确定后写回 <see cref="PlayerSettings"/>、落盘并立即重建注册表菜单。
/// </summary>
public sealed class ShellMenuEditorDialog : Window
{
    private readonly PlayerSettings _s;
    private readonly TextBox _nameBox;
    private readonly CheckBox _playCheck;
    private readonly CheckBox _localCheck;
    private readonly CheckBox _newCheck;
    private readonly CheckBox _playlistCheck;
    private readonly StackPanel _playlistList;
    private readonly List<PlaylistRow> _rows = new();

    /// <summary>是否点击“保存并生效”。</summary>
    public bool Confirmed { get; private set; }

    private sealed class PlaylistRow
    {
        public required PlaylistItem Playlist { get; init; }
        public required CheckBox Check { get; init; }
        public required Button Up { get; init; }
        public required Button Down { get; init; }
    }

    public ShellMenuEditorDialog(PlayerSettings settings)
    {
        _s = settings;

        Title = "编辑资源管理器右键菜单";
        Width = 480;
        MaxHeight = 700;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
        FontFamily = new FontFamily("Microsoft YaHei");

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 16), Spacing = 14 };

        // ---- 顶层名称 ----
        _nameBox = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(_s.右键菜单名称) ? "媒体播放器" : _s.右键菜单名称,
            Height = 30,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        root.Children.Add(Labeled("顶层菜单名称", _nameBox));

        // ---- 固定项 ----
        _playCheck = MakeCheck("播放", _s.右键显示播放 != "否");
        _localCheck = MakeCheck("添加到本地歌曲", _s.右键显示本地 != "否");
        _newCheck = MakeCheck("新建歌单…", _s.右键显示新建歌单 != "否");
        var fixedPanel = new StackPanel { Spacing = 8 };
        fixedPanel.Children.Add(_playCheck);
        fixedPanel.Children.Add(_localCheck);
        fixedPanel.Children.Add(_newCheck);
        root.Children.Add(Section("固定菜单项", fixedPanel));

        // ---- 歌单子菜单 ----
        _playlistCheck = MakeCheck("", _s.右键显示歌单 != "否");
        _playlistCheck.Content = new TextBlock
        {
            Text = "显示“歌单”子菜单（勾选的歌单会出现在右键菜单）",
            TextWrapping = TextWrapping.Wrap,
        };
        _playlistList = new StackPanel { Spacing = 6, Margin = new Thickness(22, 2, 0, 0) };
        BuildPlaylistRows();

        var scroll = new ScrollViewer
        {
            Content = _playlistList,
            MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var playlistPanel = new StackPanel { Spacing = 8 };
        playlistPanel.Children.Add(_playlistCheck);
        playlistPanel.Children.Add(scroll);
        root.Children.Add(Section("歌单子菜单（勾选显示，↑↓ 调整顺序）", playlistPanel));

        root.Children.Add(new TextBlock
        {
            Text = "提示：Windows 11 需在音频文件上点“显示更多选项”（或选中后按 Shift+F10）才能看到本菜单；" +
                   "菜单改动立即写入系统注册表，无需重启资源管理器。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        });

        // ---- 底部按钮 ----
        var ok = new Button
        {
            Content = "保存并生效",
            Classes = { "AccentButton" },
            Height = 32,
            MinWidth = 104,
            Margin = new Thickness(0, 2, 8, 0),
        };
        ok.Click += (_, _) => Confirm();

        var cancel = new Button
        {
            Content = "取消",
            Classes = { "FlatButton" },
            Height = 32,
            MinWidth = 88,
        };
        cancel.Click += (_, _) => Close(false);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel },
        };
        root.Children.Add(btnRow);

        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) Close(false);
            else if (e.Key == Avalonia.Input.Key.Enter) Confirm();
        };
    }

    /// <summary>按当前设置的顺序构建歌单勾选行（含已隐藏歌单，便于重新勾选）。</summary>
    private void BuildPlaylistRows()
    {
        _playlistList.Children.Clear();
        _rows.Clear();

        var hidden = ShellContextMenu.ParseIdSet(_s.右键隐藏歌单);
        var ordered = ShellContextMenu.OrderedPlaylists(_s);

        if (ordered.Count == 0)
        {
            _playlistList.Children.Add(new TextBlock
            {
                Text = "暂无歌单，可在主界面“歌单”页创建后再设置。",
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 2),
                Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            });
            return;
        }

        foreach (var pl in ordered)
        {
            var check = MakeCheck(pl.Name, !hidden.Contains(pl.Id));
            check.MinWidth = 160;
            check.HorizontalAlignment = HorizontalAlignment.Stretch;

            var up = new Button
            {
                Content = "↑",
                Width = 30,
                Height = 26,
                Classes = { "FlatButton" },
                Padding = new Thickness(0),
            };
            var down = new Button
            {
                Content = "↓",
                Width = 30,
                Height = 26,
                Classes = { "FlatButton" },
                Padding = new Thickness(0),
            };

            var row = new PlaylistRow { Playlist = pl, Check = check, Up = up, Down = down };
            up.Click += (_, _) => MoveRow(row, -1);
            down.Click += (_, _) => MoveRow(row, 1);

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                ColumnSpacing = 6,
                Margin = new Thickness(0, 1, 0, 1),
            };
            Grid.SetColumn(check, 0);
            Grid.SetColumn(up, 1);
            Grid.SetColumn(down, 2);
            grid.Children.Add(check);
            grid.Children.Add(up);
            grid.Children.Add(down);

            _playlistList.Children.Add(grid);
            _rows.Add(row);
        }

        UpdateMoveButtons();
    }

    /// <summary>上移/下移一行，同步数据顺序与视觉顺序。</summary>
    private void MoveRow(PlaylistRow row, int delta)
    {
        int i = _rows.IndexOf(row);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= _rows.Count) return;

        (_rows[i], _rows[j]) = (_rows[j], _rows[i]);

        var visual = _playlistList.Children[i];
        _playlistList.Children.RemoveAt(i);
        _playlistList.Children.Insert(j, visual);

        UpdateMoveButtons();
    }

    private void UpdateMoveButtons()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].Up.IsEnabled = i > 0;
            _rows[i].Down.IsEnabled = i < _rows.Count - 1;
        }
    }

    private void Confirm()
    {
        _s.右键菜单名称 = string.IsNullOrWhiteSpace(_nameBox.Text)
            ? "媒体播放器"
            : _nameBox.Text.Trim();
        _s.右键显示播放 = _playCheck.IsChecked == true ? "是" : "否";
        _s.右键显示本地 = _localCheck.IsChecked == true ? "是" : "否";
        _s.右键显示新建歌单 = _newCheck.IsChecked == true ? "是" : "否";
        _s.右键显示歌单 = _playlistCheck.IsChecked == true ? "是" : "否";

        var hidden = new List<string>();
        var order = new List<string>();
        foreach (var r in _rows)
        {
            order.Add(r.Playlist.Id);
            if (r.Check.IsChecked != true) hidden.Add(r.Playlist.Id);
        }

        _s.右键隐藏歌单 = string.Join("|", hidden);
        _s.右键歌单顺序 = string.Join("|", order);

        SettingsStore.Save(_s);
        ShellContextMenu.Sync(_s);

        Confirmed = true;
        Close(true);
    }

    private static CheckBox MakeCheck(string content, bool isChecked) => new()
    {
        Content = content,
        IsChecked = isChecked,
        FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
    };

    private static StackPanel Section(string title, Control content)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        });
        panel.Children.Add(content);
        return panel;
    }

    private static Grid Labeled(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*") };
        var lab = new TextBlock
        {
            Text = label,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        Grid.SetColumn(control, 1);
        grid.Children.Add(lab);
        grid.Children.Add(control);
        return grid;
    }
}
