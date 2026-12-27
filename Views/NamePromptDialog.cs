using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 单行文本输入弹窗：用于新建/重命名歌单等场景。确认返回输入文本（已去首尾空白），
/// 取消返回 null。
/// </summary>
public sealed class NamePromptDialog : Window
{
    private readonly TextBox _input;

    /// <summary>确认后的文本；取消为 null。</summary>
    public string? Result { get; private set; }

    public NamePromptDialog(string title, string label, string placeholder, string initial = "")
    {
        Title = title;
        Width = 380;
        Height = 200;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
        FontFamily = new FontFamily("Microsoft YaHei");

        var head = new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            Margin = new Thickness(0, 0, 0, 8),
        };

        _input = new TextBox
        {
            Width = 320,
            Height = 32,
            Text = initial,
            PlaceholderText = placeholder,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
        };
        _input.SelectAll();

        var ok = new Button
        {
            Content = "确定", Classes = { "AccentButton" },
            Height = 32, MinWidth = 88, Margin = new Thickness(0, 18, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        ok.Click += (_, _) => Confirm();
        var cancel = new Button
        {
            Content = "取消", Classes = { "FlatButton" },
            Height = 32, MinWidth = 88, Margin = new Thickness(0, 18, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        cancel.Click += (_, _) => Close(false);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel },
        };

        var panel = new StackPanel { Margin = new Thickness(22, 20) };
        panel.Children.Add(head);
        panel.Children.Add(_input);
        panel.Children.Add(btnRow);
        Content = panel;

        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter) Confirm(); };
    }

    private void Confirm()
    {
        Result = (_input.Text ?? "").Trim();
        if (string.IsNullOrEmpty(Result)) { Close(false); return; }
        Close(true);
    }

    /// <summary>弹出输入框；确认返回输入文本，取消返回 null。</summary>
    public static async Task<string?> ShowAsync(Window? owner, string title, string label, string placeholder, string initial = "")
    {
        var dlg = new NamePromptDialog(title, label, placeholder, initial);
        bool ok = await dlg.ShowDialog<bool>(owner!);
        return ok ? dlg.Result : null;
    }
}
