namespace Player.Core.Skin;

/// <summary>
/// 皮肤语义令牌键：Core 层只存 #RRGGBB 十六进制字符串，不引用 Avalonia 类型；
/// Avalonia 适配层负责把令牌解析为 Brush。复用软件工具箱的令牌体系，仅保留播放器所需令牌。
/// </summary>
public static class ThemeToken
{
    /// <summary>强调主色：主按钮、选中态、播放进度。</summary>
    public const string Accent = "Accent";
    /// <summary>品牌标题色。</summary>
    public const string Brand = "Brand";
    /// <summary>窗口/内容底色。</summary>
    public const string WindowBack = "WindowBack";
    /// <summary>窗口背景渐变目标色（可选；留空则 WindowBack 为纯色，填写后窗口背景为 WindowBack → 该色纵向渐变）。</summary>
    public const string WindowBackGradTo = "WindowBackGradTo";
    /// <summary>背景图案类型：dots 点阵 / stripes 斜纹 / checker 棋盘格 / grid 网格（仅 pattern/texture 类别生效）。</summary>
    public const string WindowBackPattern = "WindowBackPattern";
    /// <summary>背景图案线条/点色（可带 #RRGGBBAA）。</summary>
    public const string WindowBackPatternColor = "WindowBackPatternColor";
    /// <summary>图片壁纸相对路径（image 类别；外部 .skin 包 assets/ 下）。</summary>
    public const string WindowBackImage = "WindowBackImage";
    /// <summary>卡片/条目面板底色。</summary>
    public const string PanelBack = "PanelBack";
    /// <summary>右键菜单/弹出层底色（独立顶层弹层，需不透明保证文字可读，不跟随玻璃半透明叠层）。</summary>
    public const string MenuBack = "MenuBack";
    /// <summary>分组容器底色。</summary>
    public const string GroupBack = "GroupBack";
    /// <summary>列表表头底色。</summary>
    public const string HeadBack = "HeadBack";
    /// <summary>列表表头文字色。</summary>
    public const string HeadText = "HeadText";
    /// <summary>主文字色。</summary>
    public const string TextPrimary = "TextPrimary";
    /// <summary>次要/辅助文字色。</summary>
    public const string TextSecondary = "TextSecondary";
    /// <summary>常规边框/线框色。</summary>
    public const string Border = "Border";
    /// <summary>控件悬停背景。</summary>
    public const string Hover = "Hover";
    /// <summary>控件按下背景。</summary>
    public const string Pressed = "Pressed";
    /// <summary>选中/高亮浅底色。</summary>
    public const string SelectionBack = "SelectionBack";
    /// <summary>开关开启轨道色。</summary>
    public const string ToggleOn = "ToggleOn";
    /// <summary>开关关闭轨道色。</summary>
    public const string ToggleOff = "ToggleOff";
    /// <summary>警示/错误状态色。</summary>
    public const string Danger = "Danger";
    /// <summary>玻璃叠层 tint 色（玻璃材质卡片/面板的蒙层颜色，支持 #RRGGBB 或 #RRGGBBAA）。</summary>
    public const string GlassTint = "GlassTint";
    /// <summary>玻璃叠层不透明度（0-100 数值字符串；仅 glass 材质生效，纯色皮肤忽略）。</summary>
    public const string GlassTintOpacity = "GlassTintOpacity";

    /// <summary>全部令牌键（供遍历/校验）。</summary>
    public static readonly string[] AllKeys =
    {
        Accent, Brand, WindowBack, WindowBackGradTo, WindowBackPattern, WindowBackPatternColor, WindowBackImage,
        PanelBack, MenuBack, GroupBack, HeadBack, HeadText,
        TextPrimary, TextSecondary, Border, Hover, Pressed, SelectionBack,
        ToggleOn, ToggleOff, Danger, GlassTint, GlassTintOpacity,
    };

    /// <summary>非颜色数值型令牌（不走十六进制颜色校验，值按字符串直存直取）。</summary>
    private static readonly HashSet<string> NumericKeys = new(StringComparer.Ordinal)
    {
        GlassTintOpacity,
        WindowBackPattern,
        WindowBackImage,
    };

    /// <summary>是否为数值型令牌（非颜色）。</summary>
    public static bool IsNumericToken(string key) => NumericKeys.Contains(key);

    /// <summary>经典浅色基线；任何皮肤缺键都回退到此表。</summary>
    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Accent]        = "#0078D4",
        [Brand]         = "#2D8CF0",
        [WindowBack]    = "#FFFFFF",
        [WindowBackGradTo] = "",
        [WindowBackPattern] = "dots",
        [WindowBackPatternColor] = "#00000014",
        [WindowBackImage] = "",
        [PanelBack]     = "#FFFFFF",
        [MenuBack]      = "#FFFFFF",
        [GroupBack]     = "#F4F8FD",
        [HeadBack]      = "#F8F9FB",
        [HeadText]      = "#464E5A",
        [TextPrimary]   = "#28303C",
        [TextSecondary] = "#6E7887",
        [Border]        = "#CDD2DC",
        [Hover]         = "#EBEEF2",
        [Pressed]       = "#DCE0E6",
        [SelectionBack] = "#E5F3FF",
        [ToggleOn]      = "#0078D7",
        [ToggleOff]     = "#C8C8C8",
        [Danger]        = "#BE5A28",
        [GlassTint]      = "#FFFFFF",
        [GlassTintOpacity] = "0",
    };

    /// <summary>取令牌值：皮肤表优先，缺键回退经典浅色基线；数值型令牌按字符串直取。</summary>
    public static string Resolve(IReadOnlyDictionary<string, string>? skin, string key)
    {
        if (skin is not null && skin.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v))
        {
            if (IsNumericToken(key)) return v.Trim();
            return v.Trim();
        }
        return Defaults.TryGetValue(key, out var d) ? d : "#000000";
    }
}
