using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Player.Core;
using Player.Core.Download;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 下载页：以列表展示每个下载任务的进度条、状态、速度、大小与操作按钮，
/// 可直观看到下载进度。顶部支持打开下载目录、清空已完成。
/// 数据绑定 DownloadManager 的可观察任务集合，进度由下载引擎实时更新。
/// </summary>
public sealed class DownloadPage : UserControl
{
    private readonly DownloadManager _manager = DownloadManager.Instance;
    private readonly ListBox _list;
    private readonly TextBlock _emptyHint;

    /// <summary>当前任务数量文本（状态栏用）。</summary>
    public string CountText => _manager.Items.Count > 0 ? $"共 {_manager.Items.Count} 个任务" : "";

    /// <summary>任务集合变化时触发（状态栏刷新用）。</summary>
    public event Action? Changed;

    public DownloadPage()
    {
        _emptyHint = new TextBlock
        {
            Text = "还没有下载任务，可在在线搜索页右键选择“下载”",
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Fg(_emptyHint, ThemeToken.TextSecondary);

        var root = new DockPanel();

        var toolBar = BuildToolBar();
        DockPanel.SetDock(toolBar, Dock.Top);
        root.Children.Add(toolBar);

        _list = new ListBox
        {
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderThickness = new Thickness(0),
            ItemTemplate = BuildTemplate(),
        };
        _list.ItemsSource = _manager.Items;

        var content = new Grid { Background = ThemePalette.GetBrush(ThemeToken.WindowBack) };
        content.Children.Add(_emptyHint);
        content.Children.Add(_list);
        root.Children.Add(content);

        Content = root;

        _manager.Changed += OnManagerChanged;
        UpdateEmpty();
    }

    /// <summary>构建顶部工具行：打开下载目录 / 清空已完成。</summary>
    private Grid BuildToolBar()
    {
        var bar = new Grid { Height = 44 };
        bar.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        bar.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Pixel)));

        var group = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0),
            Spacing = 8,
        };

        var openBtn = MakeButton("打开下载目录", IconFont.Folder);
        openBtn.Click += (_, _) => OpenDownloadDir();

        var clearBtn = MakeButton("清空已完成", IconFont.Delete);
        clearBtn.Click += (_, _) =>
        {
            _manager.ClearCompletedOnly();
        };

        group.Children.Add(openBtn);
        group.Children.Add(clearBtn);

        Grid.SetRow(group, 0);
        var line = new Border
        {
            Background = ThemePalette.GetBrush(ThemeToken.Border),
            IsHitTestVisible = false,
        };
        Grid.SetRow(line, 1);

        bar.Children.Add(group);
        bar.Children.Add(line);
        return bar;
    }

    /// <summary>构建任务行模板。</summary>
    private FuncDataTemplate<DownloadItem> BuildTemplate() =>
        new((item, _) => item is null ? null : BuildRow(item));

    /// <summary>构建单个任务行：歌曲信息 / 进度 / 状态速度 / 大小 / 操作。</summary>
    private Control BuildRow(DownloadItem item)
    {
        var grid = new Grid
        {
            MinHeight = 56,
            ColumnDefinitions = new ColumnDefinitions("*,240,100,90,Auto"),
            Margin = new Thickness(4, 4),
        };

        // 列0：歌名 + 歌手
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
        var titleTb = new TextBlock
        {
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            [!TextBlock.TextProperty] = new Binding(nameof(DownloadItem.Title)),
        };
        Fg(titleTb, ThemeToken.TextPrimary);
        info.Children.Add(titleTb);
        var artistTb = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            [!TextBlock.TextProperty] = new Binding(nameof(DownloadItem.Artist)),
        };
        Fg(artistTb, ThemeToken.TextSecondary);
        info.Children.Add(artistTb);
        Grid.SetColumn(info, 0);
        grid.Children.Add(info);

        // 列1：进度条 + 进度文本
        var progPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        var bar = new ProgressBar { Height = 8, MinHeight = 0 };
        bar.Classes.Add("DownloadBar");
        bar[!ProgressBar.ValueProperty] = new Binding(nameof(DownloadItem.ProgressValue));
        bar[!ProgressBar.IsIndeterminateProperty] = new Binding(nameof(DownloadItem.IsIndeterminate));
        var progText = new TextBlock { FontSize = 10 };
        Fg(progText, ThemeToken.TextSecondary);
        progText[!TextBlock.TextProperty] = new Binding
        {
            Path = nameof(DownloadItem.Progress),
            StringFormat = "{0:F0}%",
        };
        progPanel.Children.Add(bar);
        progPanel.Children.Add(progText);
        Grid.SetColumn(progPanel, 1);
        grid.Children.Add(progPanel);

        // 列2：状态 + 速度
        var statePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var status = new TextBlock { FontSize = 12 };
        Fg(status, ThemeToken.TextPrimary);
        status[!TextBlock.TextProperty] = new Binding(nameof(DownloadItem.StatusText));
        var speed = new TextBlock { FontSize = 10 };
        Fg(speed, ThemeToken.TextSecondary);
        speed[!TextBlock.TextProperty] = new Binding(nameof(DownloadItem.SpeedText));
        statePanel.Children.Add(status);
        statePanel.Children.Add(speed);
        Grid.SetColumn(statePanel, 2);
        grid.Children.Add(statePanel);

        // 列3：已下载/总大小
        var sizePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var recv = new TextBlock { FontSize = 11 };
        Fg(recv, ThemeToken.TextSecondary);
        recv[!TextBlock.TextProperty] = new Binding(nameof(DownloadItem.ReceivedText));
        var total = new TextBlock { FontSize = 10 };
        Fg(total, ThemeToken.TextSecondary);
        total[!TextBlock.TextProperty] = new Binding(nameof(DownloadItem.TotalText));
        sizePanel.Children.Add(recv);
        sizePanel.Children.Add(total);
        Grid.SetColumn(sizePanel, 3);
        grid.Children.Add(sizePanel);

        // 列4：操作按钮组
        var actions = BuildActions(item);
        Grid.SetColumn(actions, 4);
        grid.Children.Add(actions);

        // 行分隔线（底部 1px）
        var wrap = new StackPanel();
        wrap.Children.Add(grid);
        var sep = new Border
        {
            Height = 1,
            Background = ThemePalette.GetBrush(ThemeToken.Border),
            IsHitTestVisible = false,
            Margin = new Thickness(8, 0),
        };
        wrap.Children.Add(sep);
        return wrap;
    }

    /// <summary>根据任务状态构建对应的操作按钮（暂停/继续/取消/重试/打开）。</summary>
    private Control BuildActions(DownloadItem item)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
            Margin = new Thickness(4, 0),
        };

        // 暂停（下载中）
        var pause = IconButton(IconFont.Pause, "暂停", () => _manager.Pause(item));
        pause[!IsVisibleProperty] = new Binding(nameof(DownloadItem.CanPause));
        // 继续（暂停/失败中的暂停态）
        var resume = IconButton(IconFont.Play, "继续", () => _manager.Resume(item));
        resume[!IsVisibleProperty] = new Binding
        {
            Path = nameof(DownloadItem.Status),
            Converter = new FuncValueConverter<DownloadStatus, bool>(s => s == DownloadStatus.Paused),
        };
        // 重试（失败）
        var retry = IconButton(IconFont.Refresh, "重试", () => _manager.Retry(item));
        retry[!IsVisibleProperty] = new Binding
        {
            Path = nameof(DownloadItem.Status),
            Converter = new FuncValueConverter<DownloadStatus, bool>(s => s == DownloadStatus.Failed),
        };
        // 取消（活动/暂停）
        var cancel = IconButton(IconFont.Close, "取消", () => _manager.Cancel(item));
        cancel[!IsVisibleProperty] = new Binding
        {
            Path = nameof(DownloadItem.Status),
            Converter = new FuncValueConverter<DownloadStatus, bool>(s =>
                s is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Paused),
        };
        // 打开文件所在位置（完成）
        var open = IconButton(IconFont.Folder, "打开文件所在位置", () => OpenLocation(item));
        open[!IsVisibleProperty] = new Binding
        {
            Path = nameof(DownloadItem.Status),
            Converter = new FuncValueConverter<DownloadStatus, bool>(s => s == DownloadStatus.Completed),
        };

        panel.Children.Add(pause);
        panel.Children.Add(resume);
        panel.Children.Add(retry);
        panel.Children.Add(cancel);
        panel.Children.Add(open);
        return panel;
    }

    // ---------- 辅助 ----------

    /// <summary>把文本前景绑定到皮肤资源（DynamicResource），换肤即时跟随，避免静态画刷定格。</summary>
    private static void Fg(TextBlock tb, string token) =>
        tb[!TextBlock.ForegroundProperty] =
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Skin." + token);

    private void OnManagerChanged()
    {
        // 下载引擎事件可能在后台线程触发，统一切到 UI 线程再更新控件
        Dispatcher.UIThread.Post(() =>
        {
            UpdateEmpty();
            Changed?.Invoke();
        });
    }

    private void UpdateEmpty()
    {
        bool has = _manager.Items.Count > 0;
        _emptyHint.IsVisible = !has;
        _list.IsVisible = has;
    }

    /// <summary>打开下载目录（系统音乐文件夹或自定义目录）。</summary>
    private static void OpenDownloadDir()
    {
        string dir = SettingsStore.Load().ResolveDownloadDir();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"\"{dir}\"",
            UseShellExecute = true,
        });
    }

    /// <summary>在资源管理器中定位已下载文件。</summary>
    private static void OpenLocation(DownloadItem item)
    {
        if (!System.IO.File.Exists(item.FilePath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe")
        {
            Arguments = $"/select,\"{item.FilePath}\"",
            UseShellExecute = true,
        });
    }

    /// <summary>创建带文字的工具行按钮。</summary>
    private static Button MakeButton(string text, string glyph)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 6,
        };
        sp.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily(IconFont.Family),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });

        return new Button
        {
            Content = sp,
            Classes = { "FlatButton" },
            Height = 30,
            Padding = new Thickness(10, 0),
        };
    }

    /// <summary>创建仅图标的小操作按钮。</summary>
    private static Button IconButton(string glyph, string tip, Action onClick)
    {
        var btn = new Button
        {
            Content = glyph,
            FontFamily = new FontFamily(IconFont.Family),
            FontSize = 15,
            Classes = { "GhostButton" },
            Width = 32,
            Height = 30,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, tip);
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
