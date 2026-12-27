using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Player.Core;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 皮肤预览选择弹窗：卡片按背景类别（纯色 / 渐变 / 图案 / 纹理 / 图片）分组，
/// 各卡片按自身令牌渲染小窗预览；点击卡片即时套用，「✓ 当前」标记立即跟随刷新到新卡片。
/// 弹窗保持打开，便于连续点选对比。
/// </summary>
public static class SkinPickerDialog
{
    /// <summary>类别分组顺序与显示名。</summary>
    private static readonly (string Kind, string Title)[] Groups =
    {
        ("solid", "纯色"),
        ("gradient", "渐变"),
        ("pattern", "图案"),
        ("texture", "纹理"),
        ("image", "图片"),
    };

    /// <summary>打开选择弹窗。<paramref name="currentId"/> 当前生效皮肤 id；<paramref name="onApply"/> 点击卡片时回调套用。</summary>
    public static async Task Show(Control? host, string currentId, Action<SkinTheme> onApply)
    {
        var owner = host as Window
            ?? TopLevel.GetTopLevel(host) as Window
            ?? (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        var win = new Window
        {
            Title = "选择皮肤",
            Width = 780,
            Height = 580,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemePalette.GetBrush(ThemeToken.WindowBack),
            FontFamily = new FontFamily("Microsoft YaHei"),
            Padding = new Thickness(16),
        };

        // 卡片记录：边框、当前标记、皮肤 id；点击后整体刷新选中态。
        var cards = new List<(Border Card, TextBlock Check, string Id)>();
        var body = new StackPanel { Spacing = 10 };

        // 顶部分类导航：有皮肤的类别才出现，点击滚动定位到对应分组。
        var navBar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
            ItemSpacing = 8,
        };
        var anchors = new Dictionary<string, Control>();
        var navButtons = new List<(Border Btn, TextBlock Label, string Kind)>();

        foreach (var (kind, groupLabel) in Groups)
        {
            var skins = SkinManager.All
                .Where(s => string.Equals(s.BackKind, kind, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (skins.Count == 0) continue;

            var groupTitle = new TextBlock
            {
                Text = groupLabel,
                Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
                FontWeight = FontWeight.Bold,
                FontSize = 13,
                Margin = new Thickness(2, 4, 0, 0),
            };

            var wrap = new WrapPanel { Margin = new Thickness(-6, -6, -6, 0) };
            foreach (var skin in skins)
            {
                var selected = string.Equals(skin.Id, currentId, StringComparison.OrdinalIgnoreCase);
                var card = BuildCard(skin, selected, out var check);
                card.PointerPressed += (_, e) =>
                {
                    ApplySelection(skin.Id);
                    onApply(skin);
                    e.Handled = true;
                };
                cards.Add((card, check, skin.Id));
                wrap.Children.Add(card);
            }

            body.Children.Add(groupTitle);
            body.Children.Add(wrap);
            anchors[kind] = groupTitle;

            // 分类导航标签按钮
            var navLabel = new TextBlock
            {
                Text = groupLabel,
                Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var navBtn = new Border
            {
                Padding = new Thickness(12, 6, 12, 6),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Child = navLabel,
            };
            navBtn.PointerPressed += (_, e) =>
            {
                SelectNav(kind);
                e.Handled = true;
            };
            navBar.Children.Add(navBtn);
            navButtons.Add((navBtn, navLabel, kind));
        }

        void SelectNav(string kind)
        {
            foreach (var (btn, label, k) in navButtons)
            {
                bool sel = string.Equals(k, kind, StringComparison.OrdinalIgnoreCase);
                btn.Background = new SolidColorBrush(sel
                    ? ThemePalette.GetColor(ThemeToken.Accent)
                    : ThemePalette.GetColor(ThemeToken.PanelBack));
                btn.BorderBrush = new SolidColorBrush(sel
                    ? ThemePalette.GetColor(ThemeToken.Accent)
                    : ThemePalette.GetColor(ThemeToken.Border));
                label.Foreground = new SolidColorBrush(
                    sel ? ContrastOnAccent() : ThemePalette.GetColor(ThemeToken.TextPrimary));
            }
            if (anchors.TryGetValue(kind, out var anchor))
                anchor.BringIntoView();
        }

        void ApplySelection(string selectedId)
        {
            foreach (var (card, check, id) in cards)
            {
                var isSel = string.Equals(id, selectedId, StringComparison.OrdinalIgnoreCase);
                check.Text = isSel ? "✓ 当前" : "";
                card.BorderThickness = new Thickness(isSel ? 3 : 1);
                card.BorderBrush = new SolidColorBrush(isSel
                    ? ThemePalette.GetColor(ThemeToken.Accent)
                    : ThemePalette.GetColor(ThemeToken.Border));
            }
        }

        // 默认高亮第一个有皮肤的分类并定位到其顶部
        if (navButtons.Count > 0) SelectNav(navButtons[0].Kind);

        var title = new TextBlock
        {
            Text = "选择皮肤",
            Foreground = ThemePalette.GetBrush(ThemeToken.TextPrimary),
            FontWeight = FontWeight.Bold,
            FontSize = 16,
            Margin = new Thickness(2, 0, 0, 4),
        };

        // 用 Grid 而非 StackPanel：滚动区位于中间 * 行，获得受限视口高度，内容超出时可上下滚动。
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body };
        Grid.SetRow(title, 0);
        Grid.SetRow(navBar, 1);
        Grid.SetRow(scroll, 2);
        root.Children.Add(title);
        root.Children.Add(navBar);
        root.Children.Add(scroll);
        win.Content = root;

        await win.ShowDialog(owner!);
    }

    /// <summary>当前强调色上的字色：亮底黑字、暗底白字（与卡片主按钮同一口径）。</summary>
    private static Color ContrastOnAccent()
    {
        var accent = ThemePalette.GetColor(ThemeToken.Accent);
        return accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114 > 140 ? Colors.Black : Colors.White;
    }

    /// <summary>取皮肤令牌颜色：普通皮肤用自身令牌；system 皮肤走 ThemePalette 的系统基线解析。</summary>
    private static Color C(SkinTheme skin, string token) =>
        string.Equals(skin.Id, "system", StringComparison.OrdinalIgnoreCase)
            ? ThemePalette.GetColor(token)
            : ThemePalette.ParseHex(skin[token]);

    /// <summary>构建单张皮肤预览卡片（颜色全部取该皮肤自身令牌，不跟随当前主题；system 除外）。</summary>
    private static Border BuildCard(SkinTheme skin, bool selected, out TextBlock check)
    {
        // 标题条
        var head = new Border
        {
            CornerRadius = new CornerRadius(6, 6, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            Background = new SolidColorBrush(C(skin, ThemeToken.HeadBack)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = skin.Name,
                        Foreground = new SolidColorBrush(C(skin, ThemeToken.HeadText)),
                        FontWeight = FontWeight.SemiBold,
                        FontSize = 13,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    new TextBlock
                    {
                        Text = skin.Material == "system" ? "Auto" : "",
                        Foreground = new SolidColorBrush(C(skin, ThemeToken.TextSecondary)),
                        FontSize = 9,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    (check = new TextBlock
                    {
                        Text = selected ? "✓ 当前" : "",
                        Foreground = new SolidColorBrush(C(skin, ThemeToken.Accent)),
                        FontWeight = FontWeight.Bold,
                        FontSize = 10,
                        Margin = new Thickness(6, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    }),
                },
            },
        };

        // 主按钮（强调底 + 自适应字色）
        var primaryBtn = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5),
            Background = new SolidColorBrush(C(skin, ThemeToken.Accent)),
            Child = new TextBlock
            {
                Text = "主按钮",
                Foreground = new SolidColorBrush(ContrastOn(skin, ThemeToken.Accent)),
                FontWeight = FontWeight.SemiBold,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };

        // 次按钮（面板底 + 边框）
        var secondaryBtn = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5),
            Background = new SolidColorBrush(C(skin, ThemeToken.PanelBack)),
            BorderBrush = new SolidColorBrush(C(skin, ThemeToken.Border)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "次要按钮",
                Foreground = new SolidColorBrush(C(skin, ThemeToken.TextPrimary)),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };

        // 输入框示意
        var inputBox = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5),
            Background = new SolidColorBrush(C(skin, ThemeToken.PanelBack)),
            BorderBrush = new SolidColorBrush(C(skin, ThemeToken.Border)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = "输入框",
                Foreground = new SolidColorBrush(C(skin, ThemeToken.TextSecondary)),
                FontSize = 10,
            },
        };

        // 复选框行
        var checkRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(C(skin, ThemeToken.PanelBack)),
                    BorderBrush = new SolidColorBrush(C(skin, ThemeToken.Border)),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = "复选选项",
                    Foreground = new SolidColorBrush(C(skin, ThemeToken.TextPrimary)),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        // 开关示意：开启轨道 + 关闭轨道
        var toggleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                ToggleTrack(skin, true),
                ToggleTrack(skin, false),
                new TextBlock
                {
                    Text = "开关",
                    Foreground = new SolidColorBrush(C(skin, ThemeToken.TextSecondary)),
                    FontSize = 10,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        // 列表行两条
        var listRow1 = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 4),
            Background = new SolidColorBrush(C(skin, ThemeToken.GroupBack)),
            Child = new TextBlock
            {
                Text = "列表条目一",
                Foreground = new SolidColorBrush(C(skin, ThemeToken.TextPrimary)),
                FontSize = 11,
            },
        };
        var listRow2 = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 4),
            Background = new SolidColorBrush(C(skin, ThemeToken.GroupBack)),
            Child = new TextBlock
            {
                Text = "辅助说明文字",
                Foreground = new SolidColorBrush(C(skin, ThemeToken.TextSecondary)),
                FontSize = 10,
            },
        };

        var body = new Border
        {
            CornerRadius = new CornerRadius(0, 0, 6, 6),
            Padding = new Thickness(8, 8, 8, 8),
            Background = new SolidColorBrush(C(skin, ThemeToken.GroupBack)),
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { primaryBtn, secondaryBtn, inputBox, checkRow, toggleRow, listRow1, listRow2 },
            },
        };

        // 底部强调色条
        var foot = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(8, 6, 8, 8),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    Width = 40, Height = 10, CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(C(skin, ThemeToken.Accent)),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                new TextBlock
                {
                    Text = "强调色",
                    Foreground = new SolidColorBrush(C(skin, ThemeToken.TextSecondary)),
                    FontSize = 9,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            },
        };

        var card = new Border
        {
            Width = 220,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(C(skin, ThemeToken.PanelBack)),
            BorderBrush = new SolidColorBrush(selected ? C(skin, ThemeToken.Accent) : C(skin, ThemeToken.Border)),
            BorderThickness = new Thickness(selected ? 3 : 1),
            Child = new StackPanel { Spacing = 0, Children = { head, body, foot } },
        };

        return card;
    }

    /// <summary>单个开关轨道示意（白圆点落在轨道色上）。</summary>
    private static Border ToggleTrack(SkinTheme skin, bool on)
    {
        var track = C(skin, on ? ThemeToken.ToggleOn : ThemeToken.ToggleOff);
        return new Border
        {
            Width = 26, Height = 14, CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(track),
            Child = new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Colors.White),
                HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Margin = new Thickness(2),
            },
        };
    }

    /// <summary>强调底上的字色：按强调色亮度翻黑/白（与 App.axaml AccentText 同一口径）。</summary>
    private static Color ContrastOn(SkinTheme skin, string accentToken)
    {
        var accent = C(skin, accentToken);
        return accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114 > 140 ? Colors.Black : Colors.White;
    }
}
