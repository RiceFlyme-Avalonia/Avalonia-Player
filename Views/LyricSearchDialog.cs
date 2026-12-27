using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core.Models;
using Player.Core.NetEase;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 歌词搜索弹窗：按关键词检索候选曲目（已拉取歌词），按与当前歌曲的匹配程度排序；
/// 选中后返回对应候选，由页面拉取歌词并替换当前歌词。取消返回 null。
/// </summary>
public sealed class LyricSearchDialog : Window
{
    private readonly SongTrack _current;
    private readonly TextBox _keywordBox;
    private readonly Button _searchBtn;
    private readonly ListBox _list;
    private readonly TextBlock _status;
    private readonly Button _okBtn;
    private List<LyricCandidate> _candidates = new();

    /// <summary>确认后选中的候选；取消为 null。</summary>
    public LyricCandidate? Result { get; private set; }

    public LyricSearchDialog(SongTrack current, string initialKeyword)
    {
        _current = current;
        Title = "搜索歌词";
        Width = 480;
        Height = 440;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
        FontFamily = new FontFamily("Microsoft YaHei");

        _keywordBox = new TextBox
        {
            Height = 32,
            Text = initialKeyword,
            PlaceholderText = "输入歌曲名 / 歌手",
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
        };
        _searchBtn = new Button
        {
            Content = "搜索", Classes = { "AccentButton" },
            Height = 32, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0),
        };
        _searchBtn.Click += (_, _) => _ = SearchAsync();
        _keywordBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) _ = SearchAsync();
        };

        var searchRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _keywordBox, _searchBtn },
        };

        _status = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(2, 6, 0, 0),
            Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
            Text = "",
        };

        _list = new ListBox
        {
            Margin = new Thickness(0, 8, 0, 0),
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            BorderThickness = new Thickness(0),
        };
        _list.ItemTemplate = BuildItemTemplate();
        _list.DoubleTapped += (_, _) => Confirm();

        _okBtn = new Button
        {
            Content = "使用此歌词", Classes = { "AccentButton" },
            Height = 32, MinWidth = 100, IsEnabled = false, Margin = new Thickness(0, 10, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        _okBtn.Click += (_, _) => Confirm();
        _list.SelectionChanged += (_, _) => _okBtn.IsEnabled = _list.SelectedItem is not null;
        var cancelBtn = new Button
        {
            Content = "取消", Classes = { "FlatButton" },
            Height = 32, MinWidth = 88, Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        cancelBtn.Click += (_, _) => Close(false);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { _okBtn, cancelBtn },
        };

        var panel = new StackPanel { Margin = new Thickness(22, 20) };
        panel.Children.Add(searchRow);
        panel.Children.Add(_status);
        panel.Children.Add(_list);
        panel.Children.Add(btnRow);
        Content = panel;

        _ = SearchAsync();
    }

    /// <summary>候选行模板：第一行歌名 - 歌手，第二行专辑 · 歌词行数 / 首句。</summary>
    private static FuncDataTemplate<LyricCandidate> BuildItemTemplate()
    {
        return new FuncDataTemplate<LyricCandidate>((c, _) =>
        {
            var title = new TextBlock
            {
                Text = c.Track.Title,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var sub = new TextBlock
            {
                FontSize = 11,
                Foreground = ThemePalette.GetBrush(ThemeToken.TextSecondary),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0),
            };
            sub.Text = string.IsNullOrWhiteSpace(c.FirstLine)
                ? $"{c.Album} · {c.LineCount} 行"
                : $"{c.Album} · {c.FirstLine}";

            var panel = new StackPanel { Margin = new Thickness(4, 5) };
            panel.Children.Add(title);
            panel.Children.Add(sub);
            return panel;
        });
    }

    /// <summary>按当前关键词搜索并填充候选列表。</summary>
    private async Task SearchAsync()
    {
        var keyword = (_keywordBox.Text ?? "").Trim();
        _searchBtn.IsEnabled = false;
        _status.Text = "正在搜索…";
        _list.ItemsSource = null;
        try
        {
            _candidates = await LyricSearch.SearchAsync(keyword, _current).ConfigureAwait(true);
            _list.ItemsSource = _candidates;
            _status.Text = _candidates.Count > 0 ? $"找到 {_candidates.Count} 个结果" : "未找到可用歌词";
        }
        catch
        {
            _status.Text = "搜索失败，音源可能不可用";
        }
        finally
        {
            _searchBtn.IsEnabled = true;
        }
    }

    private void Confirm()
    {
        if (_list.SelectedItem is not LyricCandidate c) return;
        Result = c;
        Close(true);
    }

    /// <summary>弹出歌词搜索窗；确认返回选中候选，取消返回 null。</summary>
    public static async Task<LyricCandidate?> ShowAsync(Window? owner, SongTrack current, string initialKeyword)
    {
        var dlg = new LyricSearchDialog(current, initialKeyword);
        bool ok = await dlg.ShowDialog<bool>(owner!);
        return ok ? dlg.Result : null;
    }
}
