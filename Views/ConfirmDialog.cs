using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 通用确认弹窗：提示文本 + 可选复选框（如“同时删除磁盘文件”）。
/// 确认返回 (Ok=true, Checked=复选框状态)；取消/关闭返回 (false, false)。
/// </summary>
public sealed class ConfirmDialog : Window
{
    private readonly CheckBox? _check;

    /// <summary>是否点击“确定”。</summary>
    public bool Confirmed { get; private set; }

    /// <summary>复选框最终状态（未提供复选框时恒为 false）。</summary>
    public bool Checked { get; private set; }

    public ConfirmDialog(
        string title,
        string message,
        string confirmText = "确定",
        string? checkboxText = null,
        bool checkboxDefault = false,
        bool danger = false)
    {
        Title = title;
        Width = 430;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
        FontFamily = new FontFamily("Microsoft YaHei");

        var msg = new TextBlock
        {
            Text = message,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            Margin = new Thickness(0, 0, 0, 14),
        };

        var panel = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };
        panel.Children.Add(msg);

        if (!string.IsNullOrWhiteSpace(checkboxText))
        {
            _check = new CheckBox
            {
                Content = checkboxText,
                IsChecked = checkboxDefault,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 14),
                Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            };
            panel.Children.Add(_check);
        }

        var ok = new Button
        {
            Content = confirmText,
            Classes = { danger ? "DangerButton" : "AccentButton" },
            Height = 32,
            MinWidth = 92,
            Margin = new Thickness(0, 4, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        ok.Click += (_, _) => Confirm();

        var cancel = new Button
        {
            Content = "取消",
            Classes = { "FlatButton" },
            Height = 32,
            MinWidth = 88,
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        cancel.Click += (_, _) => Close(false);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel },
        };
        panel.Children.Add(btnRow);

        Content = panel;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close(false);
            else if (e.Key == Key.Enter) Confirm();
        };
    }

    private void Confirm()
    {
        Confirmed = true;
        Checked = _check?.IsChecked == true;
        Close(true);
    }

    /// <summary>弹出确认框；返回是否确定与复选框状态。</summary>
    public static async Task<(bool Ok, bool Checked)> ShowAsync(
        Window? owner,
        string title,
        string message,
        string confirmText = "确定",
        string? checkboxText = null,
        bool checkboxDefault = false,
        bool danger = false)
    {
        var dlg = new ConfirmDialog(title, message, confirmText, checkboxText, checkboxDefault, danger);
        bool ok = owner is not null
            ? await dlg.ShowDialog<bool>(owner)
            : await dlg.ShowDialog<bool>(new Window());
        return (ok, dlg.Checked);
    }
}
