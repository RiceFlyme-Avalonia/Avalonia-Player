using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core.Models;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 歌曲信息弹窗：只读展示歌名 / 歌手 / 专辑 / 时长 / 大小 / 格式 / 音源 / 文件路径。
/// 批量操作状态下仍可对单个歌曲右键打开，便于核对重复项与文件位置。
/// </summary>
public sealed class TrackInfoDialog : Window
{
    public TrackInfoDialog(SongTrack t)
    {
        Title = "歌曲信息";
        Width = 420;
        Height = 380;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
        FontFamily = new FontFamily("Microsoft YaHei");

        var rows = new List<(string Label, string Value)>
        {
            ("歌曲名", t.Title),
            ("歌手", t.Artist),
            ("专辑", t.Album),
            ("时长", t.DurationText),
            ("大小", t.SizeText),
            ("格式", t.Format),
            ("音源", t.Source),
        };
        if (!string.IsNullOrEmpty(t.FilePath)) rows.Add(("路径", t.FilePath));

        var panel = new StackPanel { Margin = new Thickness(22, 20), Spacing = 10 };
        foreach (var (label, value) in rows)
            panel.Children.Add(BuildRow(label, string.IsNullOrWhiteSpace(value) ? "—" : value));

        var ok = new Button
        {
            Content = "关闭", Classes = { "AccentButton" }, Height = 32, MinWidth = 88,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0),
        };
        ok.Click += (_, _) => Close();
        panel.Children.Add(ok);

        Content = new ScrollViewer { Content = panel };
    }

    private static Control BuildRow(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*") };
        var lab = new TextBlock
        {
            Text = label, FontSize = 12,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var val = new TextBlock
        {
            Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(lab, 0);
        Grid.SetColumn(val, 1);
        grid.Children.Add(lab);
        grid.Children.Add(val);
        return grid;
    }

    /// <summary>弹出歌曲信息框。</summary>
    public static async Task ShowAsync(Window? owner, SongTrack t)
    {
        var dlg = new TrackInfoDialog(t);
        await dlg.ShowDialog(owner!);
    }
}
