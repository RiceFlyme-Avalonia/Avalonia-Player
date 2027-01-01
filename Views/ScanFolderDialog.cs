using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Player.Core;
using Player.Core.Local;
using Player.Core.Skin;
using System.Collections.ObjectModel;

namespace Player.Views;

/// <summary>
/// 自动扫描添加弹窗（对照参考图）：维护多个扫描文件夹，选择时长/格式过滤规则，
/// 确认后写回设置并由调用方立即扫描。文件夹支持右键“移除”和 Delete 键删除。
/// 用 ShowDialog(true/false) 判定确认还是取消。
/// </summary>
public sealed class ScanFolderDialog : Window
{
    private const string FolderIcon = "\uE8B7"; // Segoe Fluent Icons 文件夹

    /// <summary>确认后的文件夹列表。</summary>
    public List<string> Folders { get; private set; } = new();
    /// <summary>确认后的时长规则：2分钟以上 / 30秒以上 / 全部时长。</summary>
    public string DurationRule { get; private set; } = "2分钟以上";
    /// <summary>确认后的格式规则：常见格式 / 全部音频格式。</summary>
    public string FormatRule { get; private set; } = "常见格式";

    private readonly ObservableCollection<string> _folders = new();
    private readonly ListBox _folderList;
    private readonly RadioButton _dur2Min, _dur30Sec, _durAll;
    private readonly RadioButton _fmtCommon, _fmtAll;

    public ScanFolderDialog(PlayerSettings settings)
    {
        Title = "自动扫描添加";
        Width = 520;
        Height = 520;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
        FontFamily = new FontFamily("Microsoft YaHei");

        // 初始化文件夹（来自独立扫描目录库）与规则
        foreach (var d in LocalDirsStore.Load())
            _folders.Add(d);

        // ---------- 顶部标题行：标题 + 添加文件夹 ----------
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var title = new TextBlock
        {
            Text = "自动扫描添加", FontSize = 18, FontWeight = FontWeight.Bold,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var addBtn = new Button
        {
            Content = "添加文件夹", Classes = { "FlatButton" },
            Height = 32, MinWidth = 96, Padding = new Thickness(12, 0),
        };
        addBtn.Click += async (_, _) => await PickFoldersAsync();
        Grid.SetColumn(addBtn, 1);
        head.Children.Add(title);
        head.Children.Add(addBtn);

        // ---------- 副标题 ----------
        var subTitle = new TextBlock
        {
            Text = "仅在点击“确认并立即扫描”时扫描下列文件夹，把新歌合并到本地歌曲库（已有的歌曲保留，不会删除）；启动播放器不会自动扫描。",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 6),
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };

        // ---------- 文件夹列表 ----------
        _folderList = new ListBox
        {
            Height = 200,
            Background = ThemePalette.GetBrush(ThemeToken.GroupBack),
            BorderBrush = ThemePalette.GetBrush(ThemeToken.Border),
            BorderThickness = new Thickness(1),
            ItemsSource = _folders,
            ItemTemplate = new FuncDataTemplate<string>((path, _) => BuildFolderRow(path)),
        };
        // 右键移除菜单：直接订阅菜单项 Click
        var removeItem = new MenuItem { Header = "移除" };
        removeItem.Click += (_, _) => RemoveSelected();
        var removeMenu = new ContextMenu();
        removeMenu.Items.Add(removeItem);
        _folderList.ContextMenu = removeMenu;
        // Delete 键移除
        _folderList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete) RemoveSelected();
        };

        // ---------- 扫描规则 ----------
        var ruleHead = new TextBlock
        {
            Text = "扫描规则：", FontSize = 13, FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 14, 0, 8),
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
        };

        _dur2Min = MakeRadio("2分钟以上");
        _dur30Sec = MakeRadio("30秒以上");
        _durAll = MakeRadio("全部时长");
        SelectByValue(_dur2Min, _dur30Sec, _durAll, settings.扫描时长, "2分钟以上");
        var durRow = MakeRuleRow("文件时长：", _dur2Min, _dur30Sec, _durAll);

        _fmtCommon = MakeRadio("常见格式（.mp3 .flac .ape .m4a .ogg）");
        _fmtAll = MakeRadio("全部音频格式");
        SelectByValue(_fmtCommon, _fmtAll, null, settings.扫描格式, "常见格式");
        var fmtRow = MakeRuleRow("文件格式：", _fmtCommon, _fmtAll);

        // ---------- 确认按钮 ----------
        var confirm = new Button
        {
            Content = "确认并立即扫描", Classes = { "AccentButton" },
            Height = 38, Width = 220,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0),
        };
        confirm.Click += (_, _) => Confirm();

        // ---------- 组装 ----------
        var panel = new StackPanel { Margin = new Thickness(22, 20) };
        panel.Children.Add(head);
        panel.Children.Add(subTitle);
        panel.Children.Add(_folderList);
        panel.Children.Add(ruleHead);
        panel.Children.Add(durRow);
        panel.Children.Add(fmtRow);
        panel.Children.Add(confirm);
        Content = panel;
    }

    /// <summary>文件夹行：文件夹图标 + 路径。</summary>
    private static Control BuildFolderRow(string? path)
    {
        var icon = new TextBlock
        {
            Text = FolderIcon, FontFamily = new FontFamily("Segoe Fluent Icons"),
            FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        var name = new TextBlock
        {
            Text = path, FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(10, 7),
            Children = { icon, name },
        };
    }

    /// <summary>选择多个文件夹加入列表（去重、去已不存在）。</summary>
    private async Task PickFoldersAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            AllowMultiple = true,
            Title = "选择音乐文件夹",
        });
        foreach (var f in picked)
        {
            string path = f.Path.LocalPath;
            if (!_folders.Contains(path, StringComparer.OrdinalIgnoreCase))
                _folders.Add(path);
        }
    }

    /// <summary>移除当前选中文件夹。</summary>
    private void RemoveSelected()
    {
        if (_folderList.SelectedIndex >= 0)
            _folders.RemoveAt(_folderList.SelectedIndex);
    }

    /// <summary>确认：收集结果并以 true 关闭。</summary>
    private void Confirm()
    {
        Folders = _folders.ToList();
        DurationRule = _dur2Min.IsChecked == true ? "2分钟以上"
            : _dur30Sec.IsChecked == true ? "30秒以上" : "全部时长";
        FormatRule = _fmtCommon.IsChecked == true ? "常见格式" : "全部音频格式";
        Close(true);
    }

    /// <summary>创建同组单选按钮。</summary>
    private static RadioButton MakeRadio(string text) => new()
    {
        Content = text, FontSize = 12, Margin = new Thickness(0, 0, 18, 0),
        Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>构建“标签 + 一组单选”行。</summary>
    private static Grid MakeRuleRow(string label, params RadioButton[] radios)
    {
        var grid = new Grid { Margin = new Thickness(0, 6), ColumnDefinitions = new ColumnDefinitions("72,*") };
        var lab = new TextBlock
        {
            Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
        };
        var group = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        foreach (var r in radios) group.Children.Add(r);
        Grid.SetColumn(group, 1);
        grid.Children.Add(lab);
        grid.Children.Add(group);
        return grid;
    }

    /// <summary>按当前值勾选对应单选（fallback 为默认值对应的按钮）。</summary>
    private static void SelectByValue(RadioButton a, RadioButton b, RadioButton? c,
        string value, string defaultValue)
    {
        string target = string.IsNullOrWhiteSpace(value) ? defaultValue : value;
        if (a.Content?.ToString()?.StartsWith(target, StringComparison.Ordinal) == true) a.IsChecked = true;
        else if (b.Content?.ToString()?.StartsWith(target, StringComparison.Ordinal) == true) b.IsChecked = true;
        else if (c is not null) c.IsChecked = true;
        else a.IsChecked = true;
    }

    /// <summary>
    /// 弹出对话框；确认时把文件夹与规则写回设置并保存，返回是否确认。
    /// </summary>
    public static async Task<bool> ShowAsync(Window owner, PlayerSettings settings)
    {
        var dlg = new ScanFolderDialog(settings);
        bool confirmed = await dlg.ShowDialog<bool>(owner);
        if (!confirmed) return false;

        LocalDirsStore.Save(dlg.Folders);
        settings.扫描时长 = dlg.DurationRule;
        settings.扫描格式 = dlg.FormatRule;
        SettingsStore.Save(settings);
        return true;
    }
}
