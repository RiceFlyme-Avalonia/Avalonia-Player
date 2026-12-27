using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// Avalonia 皮肤适配层：把 Core 令牌解析为 Color/SolidColorBrush，
/// 并注入应用资源（键前缀 Skin.），供 AXAML 用 {DynamicResource Skin.Accent} 引用。
/// </summary>
public static class ThemePalette
{
    private static readonly Dictionary<string, SolidColorBrush> _brushCache = new(StringComparer.Ordinal);

    static ThemePalette()
    {
        // 换肤后清空画笔缓存，资源字典由 App 订阅 Changed 后刷新。
        SkinManager.Changed += _ =>
        {
            _brushCache.Clear();
        };
    }

    /// <summary>当前皮肤是否为玻璃/亚克力材质（窗口/面板半透明磨砂叠层）。</summary>
    public static bool IsGlass =>
        string.Equals(SkinManager.Current?.Material, "glass", StringComparison.OrdinalIgnoreCase);

    /// <summary>当前皮肤是否为“跟随系统”模式（令牌随系统亮/暗变体取经典浅/深基线）。</summary>
    private static bool IsSystemSkin =>
        string.Equals(SkinManager.Current?.Id, "system", StringComparison.OrdinalIgnoreCase);

    /// <summary>系统当前是否为深色主题变体（RequestedThemeVariant 为 Default 时 ActualThemeVariant 即系统主题）。</summary>
    private static bool IsSystemDark
    {
        get
        {
            var tv = Application.Current?.ActualThemeVariant;
            return tv is not null && tv == ThemeVariant.Dark;
        }
    }

    /// <summary>文字令牌 → 所在底色令牌组；对比度兜底按这些底色评估文字是否可读。</summary>
    private static readonly Dictionary<string, string[]> TextPair = new(StringComparer.Ordinal)
    {
        [ThemeToken.TextPrimary] = new[] { ThemeToken.GroupBack, ThemeToken.PanelBack, ThemeToken.WindowBack },
        [ThemeToken.TextSecondary] = new[] { ThemeToken.GroupBack, ThemeToken.PanelBack, ThemeToken.WindowBack },
        [ThemeToken.HeadText] = new[] { ThemeToken.HeadBack, ThemeToken.GroupBack },
    };

    /// <summary>“跟随系统”模式对应的基线皮肤（亮=经典浅色，暗=经典深色）。</summary>
    private static SkinTheme? SystemBaselineSkin() =>
        SkinManager.Find(IsSystemDark ? "classic-dark" : "classic-light");

    /// <summary>解析令牌原始十六进制；system 模式按系统变体取经典浅/深基线，缺键回退默认基线。</summary>
    private static string ResolveTokenHex(string token)
    {
        if (IsSystemSkin)
        {
            var baseSkin = SystemBaselineSkin();
            if (baseSkin is not null && baseSkin.Tokens.TryGetValue(token, out var v) && !string.IsNullOrWhiteSpace(v))
                return v;
            return ThemeToken.Defaults.TryGetValue(token, out var d) ? d : "#000000";
        }
        return SkinManager.Current[token];
    }

    /// <summary>取令牌颜色（system 模式按系统变体解析；文字令牌经过对比度兜底）。</summary>
    public static Color GetColor(string token)
    {
        var color = ParseHex(ResolveTokenHex(token));
        if (TextPair.TryGetValue(token, out var bgTokens))
        {
            var bgs = bgTokens.Select(b => ParseHex(ResolveTokenHex(b))).ToArray();
            color = EnsureContrast(color, bgs);
        }
        return color;
    }

    /// <summary>相对亮度（0-255 感知亮度）。</summary>
    private static double Luminance(Color c) => c.R * 0.299 + c.G * 0.587 + c.B * 0.114;

    /// <summary>Color → 32 位 ARGB 整数（瓦片缓存键）。</summary>
    private static int Argb(Color c) => (c.A << 24) | (c.R << 16) | (c.G << 8) | c.B;

    /// <summary>文字-底色对比度兜底：亮度差不足时按底色翻成纯黑/纯白，避免底色字接近不可读。</summary>
    private static Color EnsureContrast(Color text, params Color[] bgs)
    {
        if (bgs.Length == 0) return text;
        double bgLum = bgs.Average(Luminance);
        double textLum = Luminance(text);
        if (Math.Abs(textLum - bgLum) >= 96) return text;
        return bgLum > 128 ? Colors.Black : Colors.White;
    }

    /// <summary>取令牌画笔（带缓存，换肤时清空重建）。</summary>
    public static SolidColorBrush GetBrush(string token)
    {
        if (_brushCache.TryGetValue(token, out var cached)) return cached;
        var brush = new SolidColorBrush(GetColor(token));
        _brushCache[token] = brush;
        return brush;
    }

    /// <summary>窗口背景画笔：按皮肤类别输出纯色 / 渐变 / 图案 / 纹理 / 图片壁纸。</summary>
    public static IBrush GetWindowBackBrush()
    {
        var from = ParseHex(ResolveTokenHex(ThemeToken.WindowBack));
        var toHex = ResolveTokenHex(ThemeToken.WindowBackGradTo);
        var kind = SkinManager.Current?.BackKind ?? "solid";

        // 图片壁纸：令牌指向的文件存在则 ImageBrush 拉伸，否则回退纯色。
        if (string.Equals(kind, "image", StringComparison.OrdinalIgnoreCase))
        {
            var img = ResolveTokenHex(ThemeToken.WindowBackImage);
            if (!string.IsNullOrWhiteSpace(img) && File.Exists(img))
            {
                try
                {
                    return new ImageBrush(new Avalonia.Media.Imaging.Bitmap(img))
                    {
                        Stretch = Stretch.UniformToFill,
                        AlignmentX = AlignmentX.Center,
                        AlignmentY = AlignmentY.Center,
                    };
                }
                catch { /* 图片解码失败回退纯色 */ }
            }
            return new SolidColorBrush(from);
        }

        // 渐变目标色：纵向渐变。
        if (!string.IsNullOrWhiteSpace(toHex))
        {
            var to = ParseHex(toHex);
            return new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(from, 0),
                    new GradientStop(to, 1),
                },
            };
        }

        // 图案 / 纹理：纯色底上平铺 DrawingBrush 瓦片。
        if (string.Equals(kind, "pattern", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(kind, "texture", StringComparison.OrdinalIgnoreCase))
        {
            return BuildPatternBrush(from, ResolveTokenHex(ThemeToken.WindowBackPattern),
                ResolveTokenHex(ThemeToken.WindowBackPatternColor),
                string.Equals(kind, "texture", StringComparison.OrdinalIgnoreCase));
        }

        return new SolidColorBrush(from);
    }

    /// <summary>生成平铺图案 / 纹理画笔：dots 点阵 / stripes 斜纹 / checker 棋盘格 / grid 网格；纹理为细横纹。
    /// 采用矢量 DrawingBrush 平铺，底色矩形强制不透明，避免位图栅格化丢失底色导致窗口背景透明。</summary>
    private static IBrush BuildPatternBrush(Color baseColor, string pattern, string patternHex, bool texture)
    {
        var lineColor = ParseHex(patternHex);
        // 底色强制 alpha=255：窗口背景整块不透明，不透出桌面/黑色
        var opaqueBase = Color.FromArgb(255, baseColor.R, baseColor.G, baseColor.B);

        var group = new DrawingGroup();
        // 不透明底色铺满整个平铺单元
        group.Children.Add(new GeometryDrawing
        {
            Brush = new SolidColorBrush(opaqueBase),
            Geometry = new RectangleGeometry(new Rect(0, 0, 1, 1)),
        });

        if (texture)
        {
            for (double y = 0.125; y < 1; y += 0.25)
                group.Children.Add(new GeometryDrawing
                {
                    Brush = new SolidColorBrush(lineColor),
                    Geometry = new RectangleGeometry(new Rect(0, y - 0.012, 1, 0.024)),
                });
        }
        else switch (pattern)
        {
            case "dots":
                group.Children.Add(new GeometryDrawing
                {
                    Brush = new SolidColorBrush(lineColor),
                    Geometry = new EllipseGeometry(new Rect(0.44, 0.44, 0.12, 0.12)),
                });
                break;
            case "checker":
                group.Children.Add(new GeometryDrawing
                {
                    Brush = new SolidColorBrush(lineColor),
                    Geometry = new RectangleGeometry(new Rect(0, 0, 0.5, 0.5)),
                });
                break;
            case "grid":
                group.Children.Add(new GeometryDrawing
                {
                    Brush = new SolidColorBrush(lineColor),
                    Geometry = new RectangleGeometry(new Rect(0, 0.49, 1, 0.02)),
                });
                group.Children.Add(new GeometryDrawing
                {
                    Brush = new SolidColorBrush(lineColor),
                    Geometry = new RectangleGeometry(new Rect(0.49, 0, 0.02, 1)),
                });
                break;
            default: // stripes 斜纹：PathGeometry 斜带填充（禁用 Geometry.Transform，避免破坏底色铺满）
                group.Children.Add(new GeometryDrawing
                {
                    Brush = new SolidColorBrush(lineColor),
                    Geometry = StripeBand(0.15, 0.07),
                });
                break;
        }

        return new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.Fill,
            SourceRect = new RelativeRect(0, 0, 1, 1, RelativeUnit.Relative),
            // 固定尺寸瓦片平铺：每块约占输出区域 8%，底色矩形铺满每块瓦片，避免整块拉伸。
            DestinationRect = new RelativeRect(0, 0, 0.08, 0.08, RelativeUnit.Relative),
        };
    }

    /// <summary>构造一条沿 -45° 的平行斜带多边形（纯 PathGeometry，无 Transform），供斜丝皮肤平铺。</summary>
    private static Geometry StripeBand(double offset, double thick)
    {
        var fig = new PathFigure
        {
            StartPoint = new Point(0, 1 - offset),
            IsClosed = true,
            IsFilled = true,
        };
        fig.Segments?.Add(new LineSegment { Point = new Point(1, offset) });
        fig.Segments?.Add(new LineSegment { Point = new Point(1, offset + thick) });
        fig.Segments?.Add(new LineSegment { Point = new Point(0, 1 - offset + thick) });
        var geo = new PathGeometry();
        geo.Figures?.Add(fig);
        return geo;
    }

    /// <summary>把全部令牌写入应用资源，供 AXAML DynamicResource 绑定；换肤后再次调用即刷新。</summary>
    public static void ApplyToResources(Application app)
    {
        var res = app.Resources;
        foreach (var key in ThemeToken.AllKeys)
        {
            // 数值型令牌（如玻璃不透明度）不是颜色，不注入画笔资源
            if (ThemeToken.IsNumericToken(key)) continue;
            // 窗口背景支持纯色/渐变，单独输出画笔
            res["Skin." + key] = key == ThemeToken.WindowBack
                ? GetWindowBackBrush() : GetBrush(key);
        }

        // 锁定 Fluent 主题变体：深色皮肤走 Dark、浅色皮肤走 Light，使未被令牌覆盖的主题控件
        // （菜单项前景、滚动区背景、下拉/开关默认态）跟随皮肤深浅，而不是跟随系统浅色模式——
        // 否则深色菜单底上会回落到系统浅色变体的深色前景，造成文字看不清。
        var dark = IsSystemSkin ? IsSystemDark : Luminance(GetColor(ThemeToken.WindowBack)) < 128;
        app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

        // 主按钮（AccentButton）文字色：按强调色相对亮度自适应——亮底深字、暗底白字，
        // 避免玛瑙黑这类强调色为白的皮肤主按钮落白底白字。
        var accent = GetColor(ThemeToken.Accent);
        var accentLum = accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114;
        res["Skin.AccentText"] = new SolidColorBrush(accentLum > 140 ? Colors.Black : Colors.White);

        // 覆盖 Fluent 主题资源键：模板内部用 DynamicResource 引用这些键，外部 /template/ Setter
        // 优先级压不住，必须直接覆盖同名资源才能改色（与工具箱复选框同一口径）。
        OverrideThemeBrushes(res);
    }

    /// <summary>覆盖下拉框 / 开关在 Fluent 主题内的颜色资源键，杜绝白板白字、透明轨道与浅灰箭头看不清。</summary>
    private static void OverrideThemeBrushes(IResourceDictionary res)
    {
        // (主题资源键, 绑定令牌, 固定颜色；二者取其一)
        var map = new (string Key, string? Token, string? Fixed)[]
        {
            // 下拉框主框：基态/失焦/禁用面板底，悬停浅灰不跳深灰，按下浅深灰；前景主文字色
            ("ComboBoxBackground", ThemeToken.PanelBack, null),
            ("ComboBoxBackgroundUnfocused", ThemeToken.PanelBack, null),
            ("ComboBoxBackgroundDisabled", ThemeToken.PanelBack, null),
            ("ComboBoxBackgroundPointerOver", ThemeToken.Hover, null),
            ("ComboBoxBackgroundPressed", ThemeToken.Pressed, null),
            ("ComboBoxForeground", ThemeToken.TextPrimary, null),
            ("ComboBoxForegroundFocused", ThemeToken.TextPrimary, null),
            // 下拉箭头（弹出 glyph）：主文字深色，白底可见
            ("ComboBoxDropDownGlyphForeground", ThemeToken.TextPrimary, null),
            ("ComboBoxDropDownGlyphForegroundFocused", ThemeToken.TextPrimary, null),
            // 弹出层底色与边框
            ("ComboBoxDropDownBackground", ThemeToken.PanelBack, null),
            ("ComboBoxDropDownBorderBrush", ThemeToken.Border, null),

            // 开关关闭态：实色中灰轨道（默认 Fluent 为透明，白圆点落透明上无法辨别），白圆点
            ("ToggleSwitchFillOff", ThemeToken.ToggleOff, null),
            ("ToggleSwitchFillOffPointerOver", ThemeToken.ToggleOff, null),
            ("ToggleSwitchFillOffPressed", ThemeToken.ToggleOff, null),
            ("ToggleSwitchStrokeOff", ThemeToken.ToggleOff, null),
            ("ToggleSwitchStrokeOffPointerOver", ThemeToken.ToggleOff, null),
            ("ToggleSwitchKnobFillOff", null, "#FFFFFF"),
            // 开关开启态：强调蓝轨道，白圆点
            ("ToggleSwitchFillOn", ThemeToken.ToggleOn, null),
            ("ToggleSwitchStrokeOn", ThemeToken.ToggleOn, null),
            ("ToggleSwitchKnobFillOn", null, "#FFFFFF"),
            // On/Off 文字跟随主文字色
            ("ToggleSwitchContentForeground", ThemeToken.TextPrimary, null),

            // 右键菜单弹层面板：底/边框跟随皮肤令牌（Fluent 12 真实资源键为 MenuFlyoutPresenter*），
            // 避免默认透明导致菜单隐身。
            ("MenuFlyoutPresenterBackground", ThemeToken.PanelBack, null),
            ("MenuFlyoutPresenterBorderBrush", ThemeToken.Border, null),
            // 菜单项：基态/悬停/按下/禁用底色与前景，箭头与快捷键文字跟随皮肤次要文字色
            ("MenuFlyoutItemBackground", ThemeToken.MenuBack, null),
            ("MenuFlyoutItemBackgroundPointerOver", ThemeToken.Hover, null),
            ("MenuFlyoutItemBackgroundPressed", ThemeToken.Pressed, null),
            ("MenuFlyoutItemBackgroundDisabled", ThemeToken.PanelBack, null),
            ("MenuFlyoutItemForeground", ThemeToken.TextPrimary, null),
            ("MenuFlyoutItemForegroundPointerOver", ThemeToken.TextPrimary, null),
            ("MenuFlyoutItemForegroundPressed", ThemeToken.TextPrimary, null),
            ("MenuFlyoutItemForegroundDisabled", ThemeToken.TextSecondary, null),
            ("MenuFlyoutSubItemChevron", ThemeToken.TextSecondary, null),
            ("MenuFlyoutSubItemChevronPointerOver", ThemeToken.TextSecondary, null),
            ("MenuFlyoutSubItemChevronPressed", ThemeToken.TextSecondary, null),
            ("MenuFlyoutSubItemChevronDisabled", ThemeToken.TextSecondary, null),
            ("MenuFlyoutSubItemChevronSubMenuOpened", ThemeToken.TextSecondary, null),
            ("MenuFlyoutItemKeyboardAcceleratorTextForeground", ThemeToken.TextSecondary, null),
            ("MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver", ThemeToken.TextSecondary, null),
            ("MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed", ThemeToken.TextSecondary, null),
            ("MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled", ThemeToken.TextSecondary, null),
            // 悬浮提示窗：面板底/前景/边框跟随皮肤
            ("ToolTipBackground", ThemeToken.PanelBack, null),
            ("ToolTipForeground", ThemeToken.TextPrimary, null),
            ("ToolTipBorderBrush", ThemeToken.Border, null),
        };

        foreach (var (key, token, fixedColor) in map)
        {
            res[key] = token is not null ? GetBrush(token) : ParseFixedBrush(fixedColor!);
        }
    }

    private static SolidColorBrush ParseFixedBrush(string hex) => new(ParseHex(hex));

    /// <summary>把 #RRGGBB / #RRGGBBAA 解析为颜色；无法解析回退黑色。</summary>
    public static Color ParseHex(string hex)
    {
        var s = (hex ?? string.Empty).Trim().TrimStart('#');
        if (s.Length == 6 && s.All(Uri.IsHexDigit))
        {
            byte r = Convert.ToByte(s.Substring(0, 2), 16);
            byte g = Convert.ToByte(s.Substring(2, 2), 16);
            byte b = Convert.ToByte(s.Substring(4, 2), 16);
            return Color.FromRgb(r, g, b);
        }
        if (s.Length == 8 && s.All(Uri.IsHexDigit))
        {
            byte r = Convert.ToByte(s.Substring(0, 2), 16);
            byte g = Convert.ToByte(s.Substring(2, 2), 16);
            byte b = Convert.ToByte(s.Substring(4, 2), 16);
            byte a = Convert.ToByte(s.Substring(6, 2), 16);
            return Color.FromArgb(a, r, g, b);
        }
        return Colors.Black;
    }
}
