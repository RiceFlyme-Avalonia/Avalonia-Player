namespace Player.Core.Skin;

/// <summary>
/// 内置皮肤目录：按背景类别分组（纯色 / 渐变 / 图案 / 纹理 / 图片）。
/// 图片类皮肤由外部 .skin 包导入（包内 assets/ 壁纸），内置本轮不附位图。
/// </summary>
public static class BuiltinSkins
{
    /// <summary>默认皮肤 id（首次启动 / 外部 id 失效时回退）。</summary>
    public const string DefaultId = "classic-light";

    /// <summary>全部内置皮肤（弹窗按 <see cref="SkinTheme.BackKind"/> 分组展示）。</summary>
    public static IReadOnlyList<SkinTheme> All { get; } = Build();

    private static SkinTheme Make(string id, string name, Dictionary<string, string> tokens,
        string material = "solid", string backKind = "solid") => new()
    {
        Id = id,
        Name = name,
        Material = material,
        BackKind = backKind,
        Tokens = tokens,
    };

    private static IReadOnlyList<SkinTheme> Build() => new List<SkinTheme>
    {
        // 0. 跟随系统：令牌不在此写死，运行时按系统亮/暗变体取经典浅色/深色基线（见 ThemePalette.ResolveTokenHex）
        Make("system", "跟随系统", new Dictionary<string, string>(), "system"),

        // ===== 纯色 =====
        // 1. 经典浅色
        Make("classic-light", "经典浅色", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#0078D4",
            [ThemeToken.Brand]         = "#2D8CF0",
            [ThemeToken.WindowBack]    = "#FFFFFF",
            [ThemeToken.PanelBack]     = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]     = "#F4F8FD",
            [ThemeToken.HeadBack]      = "#F8F9FB",
            [ThemeToken.HeadText]      = "#464E5A",
            [ThemeToken.TextPrimary]   = "#28303C",
            [ThemeToken.TextSecondary] = "#6E7887",
            [ThemeToken.Border]        = "#CDD2DC",
            [ThemeToken.Hover]         = "#EBEEF2",
            [ThemeToken.Pressed]       = "#DCE0E6",
            [ThemeToken.SelectionBack] = "#E5F3FF",
            [ThemeToken.ToggleOn]      = "#0078D7",
            [ThemeToken.ToggleOff]     = "#9AA3AF",
            [ThemeToken.Danger]        = "#BE5A28",
        }),

        // 2. 经典深色
        Make("classic-dark", "经典深色", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#4A9EFF",
            [ThemeToken.Brand]         = "#5BB8FF",
            [ThemeToken.WindowBack]    = "#1E1E1E",
            [ThemeToken.PanelBack]      = "#252526",
            [ThemeToken.MenuBack]       = "#252526",
            [ThemeToken.GroupBack]      = "#2D2D30",
            [ThemeToken.HeadBack]       = "#2A2A2D",
            [ThemeToken.HeadText]        = "#CCCCCC",
            [ThemeToken.TextPrimary]    = "#E8E8E8",
            [ThemeToken.TextSecondary]  = "#9D9D9D",
            [ThemeToken.Border]         = "#3F3F46",
            [ThemeToken.Hover]          = "#38383D",
            [ThemeToken.Pressed]        = "#45454B",
            [ThemeToken.SelectionBack]  = "#2D5F8F",
            [ThemeToken.ToggleOn]       = "#4A9EFF",
            [ThemeToken.ToggleOff]       = "#5A5A5A",
            [ThemeToken.Danger]          = "#FF8A65",
        }),

        // 3. 玻璃浅色（亚克力窗口模糊 + 半透明叠层，令牌带 alpha）
        Make("glass-light", "玻璃浅色", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#0078D4",
            [ThemeToken.Brand]         = "#2D8CF0",
            [ThemeToken.WindowBack]     = "#FFFFFF59",
            [ThemeToken.PanelBack]      = "#FFFFFF40",
            [ThemeToken.MenuBack]       = "#F5F8FD",
            [ThemeToken.GroupBack]      = "#FFFFFF33",
            [ThemeToken.HeadBack]       = "#FFFFFF26",
            [ThemeToken.HeadText]       = "#464E5A",
            [ThemeToken.TextPrimary]    = "#28303C",
            [ThemeToken.TextSecondary]  = "#5A6472",
            [ThemeToken.Border]         = "#D8DEE8",
            // 悬停/按下/选中用浅蓝灰实色：玻璃主窗与不透明弹层（菜单/下拉）上都有明确反馈，
            // 原来的白色低 alpha（#FFFFFF33）叠在浅白玻璃/菜单上几乎不可见。
            [ThemeToken.Hover]         = "#E6EDF6",
            [ThemeToken.Pressed]       = "#D7E1EE",
            [ThemeToken.SelectionBack] = "#D6E9FF",
            [ThemeToken.ToggleOn]      = "#0078D7",
            [ThemeToken.ToggleOff]      = "#9AA3AF",
            [ThemeToken.Danger]         = "#BE5A28",
            [ThemeToken.GlassTint]      = "#FFFFFF",
            [ThemeToken.GlassTintOpacity] = "30",
        }, "glass"),

        // 4. Mac 浅色（Material=macos：窗口按钮为左上红黄绿交通灯，隐藏右上原生三按钮）
        Make("macos", "Mac 浅色", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#007AFF",
            [ThemeToken.Brand]         = "#007AFF",
            [ThemeToken.WindowBack]    = "#F5F5F7",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]       = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#ECECEF",
            [ThemeToken.HeadBack]       = "#EBEBEE",
            [ThemeToken.HeadText]       = "#48484A",
            [ThemeToken.TextPrimary]    = "#1D1D1F",
            [ThemeToken.TextSecondary]  = "#6E6E73",
            [ThemeToken.Border]         = "#D2D2D7",
            [ThemeToken.Hover]          = "#E8E8ED",
            [ThemeToken.Pressed]         = "#DCDCE1",
            [ThemeToken.SelectionBack]  = "#D6E8FF",
            [ThemeToken.ToggleOn]       = "#007AFF",
            [ThemeToken.ToggleOff]      = "#9AA3AF",
            [ThemeToken.Danger]         = "#FF3B30",
        }, "macos"),

        // 5. Win7 Aero（Material=win7：经典 Aero 蓝灰基调，右上自绘窗口按钮）
        Make("win7", "Win7 Aero", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#1B6EB8",
            [ThemeToken.Brand]         = "#1260A6",
            [ThemeToken.WindowBack]     = "#DCE9F5",
            [ThemeToken.PanelBack]      = "#F2F7FC",
            [ThemeToken.MenuBack]       = "#F2F7FC",
            [ThemeToken.GroupBack]      = "#C9DDF0",
            [ThemeToken.HeadBack]       = "#B7D3EC",
            [ThemeToken.HeadText]       = "#2E4A63",
            [ThemeToken.TextPrimary]    = "#1B2A38",
            [ThemeToken.TextSecondary]  = "#4A6076",
            [ThemeToken.Border]         = "#9DB9D2",
            [ThemeToken.Hover]          = "#C4D9EC",
            [ThemeToken.Pressed]        = "#AFCBE4",
            [ThemeToken.SelectionBack]  = "#BBD9F2",
            [ThemeToken.ToggleOn]       = "#1B6EB8",
            [ThemeToken.ToggleOff]       = "#8FA6B8",
            [ThemeToken.Danger]          = "#B83A2E",
        }, "win7"),

        // 6. 经典 XP（Luna Blue：米灰窗口底 + 标题栏蓝渐变，深蓝选中态）
        Make("xp", "经典 XP", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#0058E6",
            [ThemeToken.Brand]         = "#1260A6",
            [ThemeToken.WindowBack]     = "#E9E4D2",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]       = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#DCE6F4",
            [ThemeToken.HeadBack]       = "#2E74C5",
            [ThemeToken.HeadText]       = "#FFFFFF",
            [ThemeToken.TextPrimary]    = "#1B1B1B",
            [ThemeToken.TextSecondary]  = "#5A5A5A",
            [ThemeToken.Border]         = "#ACA899",
            [ThemeToken.Hover]          = "#D6E5F7",
            [ThemeToken.Pressed]         = "#B9D1EE",
            [ThemeToken.SelectionBack]  = "#316AC0",
            [ThemeToken.ToggleOn]        = "#0058E6",
            [ThemeToken.ToggleOff]       = "#ACA899",
            [ThemeToken.Danger]          = "#B83A2E",
        }),


        // 8. 暗夜紫（深紫黑底 + 薰衣草紫强调，夜间 / 影音氛围）
        Make("midnight-purple", "暗夜紫", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#A78BFA",
            [ThemeToken.Brand]         = "#B39BFB",
            [ThemeToken.WindowBack]     = "#1B1726",
            [ThemeToken.PanelBack]      = "#251F33",
            [ThemeToken.MenuBack]       = "#251F33",
            [ThemeToken.GroupBack]      = "#2E2740",
            [ThemeToken.HeadBack]       = "#251F33",
            [ThemeToken.HeadText]       = "#9C93B5",
            [ThemeToken.TextPrimary]    = "#EDE7F6",
            [ThemeToken.TextSecondary]  = "#9C93B5",
            [ThemeToken.Border]         = "#3D3454",
            [ThemeToken.Hover]          = "#342C47",
            [ThemeToken.Pressed]         = "#3E3554",
            [ThemeToken.SelectionBack]   = "#3D3358",
            [ThemeToken.ToggleOn]        = "#A78BFA",
            [ThemeToken.ToggleOff]       = "#57506B",
            [ThemeToken.Danger]          = "#FF8A9E",
        }),

        // 9. 海洋蓝（浅蓝灰底，深蓝强调，办公百搭）
        Make("ocean-blue", "海洋蓝", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#2563A8",
            [ThemeToken.Brand]         = "#1F5590",
            [ThemeToken.WindowBack]     = "#EAF3FB",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#DCEBF7",
            [ThemeToken.HeadBack]       = "#D2E6F4",
            [ThemeToken.HeadText]       = "#35566F",
            [ThemeToken.TextPrimary]    = "#16324A",
            [ThemeToken.TextSecondary]  = "#4A6B86",
            [ThemeToken.Border]         = "#B9D4E8",
            [ThemeToken.Hover]          = "#D4E7F4",
            [ThemeToken.Pressed]         = "#C3DCEC",
            [ThemeToken.SelectionBack]   = "#C9E2F3",
            [ThemeToken.ToggleOn]        = "#2563A8",
            [ThemeToken.ToggleOff]       = "#9DB9CC",
            [ThemeToken.Danger]          = "#B84A36",
        }),

        // 10. 石墨灰（中灰现代风，去饱和中性强调，低调商务）
        Make("graphite", "石墨灰", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#9E9E9E",
            [ThemeToken.Brand]         = "#8E8E8E",
            [ThemeToken.WindowBack]     = "#2D2D30",
            [ThemeToken.PanelBack]      = "#38383C",
            [ThemeToken.MenuBack]       = "#38383C",
            [ThemeToken.GroupBack]      = "#404044",
            [ThemeToken.HeadBack]       = "#38383C",
            [ThemeToken.HeadText]       = "#A6A6A6",
            [ThemeToken.TextPrimary]    = "#ECECEC",
            [ThemeToken.TextSecondary]  = "#A6A6A6",
            [ThemeToken.Border]         = "#55555A",
            [ThemeToken.Hover]          = "#454549",
            [ThemeToken.Pressed]         = "#505055",
            [ThemeToken.SelectionBack]   = "#4A4A50",
            [ThemeToken.ToggleOn]        = "#9E9E9E",
            [ThemeToken.ToggleOff]       = "#5A5A5F",
            [ThemeToken.Danger]          = "#E08A6A",
        }),

        // 11. 抹茶绿（浅绿柔底 + 墨绿强调，清新护眼）
        Make("matcha", "抹茶绿", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#3D8B6A",
            [ThemeToken.Brand]         = "#337A5C",
            [ThemeToken.WindowBack]     = "#F2F7F1",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#E7F1E6",
            [ThemeToken.HeadBack]       = "#EDF4EC",
            [ThemeToken.HeadText]       = "#4E6B58",
            [ThemeToken.TextPrimary]    = "#1F3A2C",
            [ThemeToken.TextSecondary]  = "#577665",
            [ThemeToken.Border]         = "#C4DCC5",
            [ThemeToken.Hover]          = "#E4F0E3",
            [ThemeToken.Pressed]         = "#D7E8D6",
            [ThemeToken.SelectionBack]   = "#D4EAD6",
            [ThemeToken.ToggleOn]        = "#3D8B6A",
            [ThemeToken.ToggleOff]       = "#A9BFAE",
            [ThemeToken.Danger]          = "#B4553F",
        }),

        // 11b. 深海蓝（深蓝青底 + 亮蓝强调，深色海洋风，区别于浅色海洋蓝）
        Make("deep-ocean", "深海蓝", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#2FB7E8",
            [ThemeToken.Brand]         = "#3FBFF0",
            [ThemeToken.WindowBack]     = "#10263A",
            [ThemeToken.PanelBack]      = "#163047",
            [ThemeToken.MenuBack]       = "#163047",
            [ThemeToken.GroupBack]      = "#1B3A54",
            [ThemeToken.HeadBack]       = "#0E2233",
            [ThemeToken.HeadText]       = "#8FB6CC",
            [ThemeToken.TextPrimary]    = "#E6F2F8",
            [ThemeToken.TextSecondary]  = "#8FB6CC",
            [ThemeToken.Border]         = "#2A4E68",
            [ThemeToken.Hover]          = "#1C3A52",
            [ThemeToken.Pressed]         = "#22465F",
            [ThemeToken.SelectionBack]   = "#24506E",
            [ThemeToken.ToggleOn]        = "#2FB7E8",
            [ThemeToken.ToggleOff]       = "#4A6376",
            [ThemeToken.Danger]          = "#FF8A7A",
        }),

        // 11c. 森林（深绿底 + 亮绿强调，夜间护眼，区别于浅色抹茶绿）
        Make("forest", "森林", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#3FBF6A",
            [ThemeToken.Brand]         = "#46C470",
            [ThemeToken.WindowBack]     = "#0E1710",
            [ThemeToken.PanelBack]      = "#16241A",
            [ThemeToken.MenuBack]       = "#16241A",
            [ThemeToken.GroupBack]      = "#1C2E20",
            [ThemeToken.HeadBack]       = "#122016",
            [ThemeToken.HeadText]       = "#8FB99A",
            [ThemeToken.TextPrimary]    = "#E7F3EA",
            [ThemeToken.TextSecondary]  = "#8FB99A",
            [ThemeToken.Border]         = "#284A32",
            [ThemeToken.Hover]          = "#1E3324",
            [ThemeToken.Pressed]         = "#263E2C",
            [ThemeToken.SelectionBack]   = "#244A33",
            [ThemeToken.ToggleOn]        = "#3FBF6A",
            [ThemeToken.ToggleOff]       = "#4A6352",
            [ThemeToken.Danger]          = "#FF8A7A",
        }),

        // 11d. 紫罗兰（浅紫柔底 + 紫色强调，雅致清新，区别于深色暗夜紫）
        Make("violet", "紫罗兰", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#7C4DFF",
            [ThemeToken.Brand]         = "#8B5CF6",
            [ThemeToken.WindowBack]     = "#F7F2FC",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]       = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#F0E9F9",
            [ThemeToken.HeadBack]       = "#F3ECFB",
            [ThemeToken.HeadText]       = "#7A6E8A",
            [ThemeToken.TextPrimary]    = "#2E2438",
            [ThemeToken.TextSecondary]  = "#7A6E8A",
            [ThemeToken.Border]         = "#DCCFF0",
            [ThemeToken.Hover]          = "#F1EAF9",
            [ThemeToken.Pressed]         = "#E9DFF6",
            [ThemeToken.SelectionBack]   = "#E9DDFA",
            [ThemeToken.ToggleOn]        = "#7C4DFF",
            [ThemeToken.ToggleOff]       = "#B9A9CE",
            [ThemeToken.Danger]          = "#C24A5E",
        }),

        // 11e. 赛博朋克（黑紫底 + 品红霓虹强调，夜间科技氛围）
        Make("cyberpunk", "赛博朋克", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#FF2EC4",
            [ThemeToken.Brand]         = "#FF5AD6",
            [ThemeToken.WindowBack]     = "#0E0D14",
            [ThemeToken.PanelBack]      = "#16141F",
            [ThemeToken.MenuBack]       = "#16141F",
            [ThemeToken.GroupBack]      = "#1B1826",
            [ThemeToken.HeadBack]       = "#13111B",
            [ThemeToken.HeadText]       = "#A89CB5",
            [ThemeToken.TextPrimary]    = "#F0EAF5",
            [ThemeToken.TextSecondary]  = "#A89CB5",
            [ThemeToken.Border]         = "#332C42",
            [ThemeToken.Hover]          = "#231F30",
            [ThemeToken.Pressed]         = "#2C2638",
            [ThemeToken.SelectionBack]   = "#3A2444",
            [ThemeToken.ToggleOn]        = "#FF2EC4",
            [ThemeToken.ToggleOff]       = "#555060",
            [ThemeToken.Danger]          = "#FF8A7A",
        }),

        // 11f. 火凤凰（深红黑底 + 红色强调，浓烈热情）
        Make("phoenix", "火凤凰", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#F03A3A",
            [ThemeToken.Brand]         = "#FF5252",
            [ThemeToken.WindowBack]     = "#221012",
            [ThemeToken.PanelBack]      = "#2B1518",
            [ThemeToken.MenuBack]       = "#2B1518",
            [ThemeToken.GroupBack]      = "#331A1D",
            [ThemeToken.HeadBack]       = "#271215",
            [ThemeToken.HeadText]       = "#B58A8A",
            [ThemeToken.TextPrimary]    = "#F7E6E6",
            [ThemeToken.TextSecondary]  = "#B58A8A",
            [ThemeToken.Border]         = "#4A2628",
            [ThemeToken.Hover]          = "#381E21",
            [ThemeToken.Pressed]         = "#442326",
            [ThemeToken.SelectionBack]   = "#522626",
            [ThemeToken.ToggleOn]        = "#F03A3A",
            [ThemeToken.ToggleOff]       = "#6B4A4A",
            [ThemeToken.Danger]          = "#FF8A7A",
        }),

        // 11g. 龙之谷（深蓝紫底 + 青绿强调，沉稳夜间风）
        Make("dragon", "龙之谷", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#2EC4A6",
            [ThemeToken.Brand]         = "#35C9AC",
            [ThemeToken.WindowBack]     = "#2A2C42",
            [ThemeToken.PanelBack]      = "#32344E",
            [ThemeToken.MenuBack]       = "#32344E",
            [ThemeToken.GroupBack]      = "#3A3C58",
            [ThemeToken.HeadBack]       = "#26283C",
            [ThemeToken.HeadText]       = "#A69FC2",
            [ThemeToken.TextPrimary]    = "#EDEAF6",
            [ThemeToken.TextSecondary]  = "#A69FC2",
            [ThemeToken.Border]         = "#464860",
            [ThemeToken.Hover]          = "#3D3F58",
            [ThemeToken.Pressed]         = "#464862",
            [ThemeToken.SelectionBack]   = "#2C4A48",
            [ThemeToken.ToggleOn]        = "#2EC4A6",
            [ThemeToken.ToggleOff]       = "#55586E",
            [ThemeToken.Danger]          = "#FF8A7A",
        }),

        // ===== 渐变 =====
        // 12. 珊瑚暖橙（浅橙纵向渐变 + 暖橙强调，暖色活力）
        Make("coral-orange", "珊瑚暖橙", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#E8633A",
            [ThemeToken.Brand]         = "#D9542B",
            [ThemeToken.WindowBack]     = "#FFF3EC",
            [ThemeToken.WindowBackGradTo] = "#FFE0CF",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#FBE7DC",
            [ThemeToken.HeadBack]       = "#F8E3D8",
            [ThemeToken.HeadText]       = "#6B4A3A",
            [ThemeToken.TextPrimary]    = "#3A2A22",
            [ThemeToken.TextSecondary]  = "#7A5A4C",
            [ThemeToken.Border]         = "#EAC9B8",
            [ThemeToken.Hover]          = "#FBE4D8",
            [ThemeToken.Pressed]         = "#F5D6C6",
            [ThemeToken.SelectionBack]   = "#FFE0D2",
            [ThemeToken.ToggleOn]        = "#E8633A",
            [ThemeToken.ToggleOff]       = "#C9A797",
            [ThemeToken.Danger]          = "#C24A2E",
        }, "solid", "gradient"),

        // 13. 青碧（浅青纵向渐变 + 青绿强调，清爽护眼）
        Make("jade-teal", "青碧", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#1F9E8F",
            [ThemeToken.Brand]         = "#178A7C",
            [ThemeToken.WindowBack]     = "#EEF7F6",
            [ThemeToken.WindowBackGradTo] = "#DCEFEC",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#E2F1EE",
            [ThemeToken.HeadBack]       = "#E7F3F1",
            [ThemeToken.HeadText]       = "#3A6B63",
            [ThemeToken.TextPrimary]    = "#1E3A36",
            [ThemeToken.TextSecondary]  = "#557872",
            [ThemeToken.Border]         = "#BBDCD6",
            [ThemeToken.Hover]          = "#E0F0ED",
            [ThemeToken.Pressed]         = "#CFE8E3",
            [ThemeToken.SelectionBack]   = "#CDEAE5",
            [ThemeToken.ToggleOn]        = "#1F9E8F",
            [ThemeToken.ToggleOff]       = "#9DBFB9",
            [ThemeToken.Danger]          = "#B84A3A",
        }, "solid", "gradient"),

        // 14. 蔷薇粉（浅粉纵向渐变 + 玫红强调，柔和甜美）
        Make("rose-pink", "蔷薇粉", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#D65A86",
            [ThemeToken.Brand]         = "#C74A76",
            [ThemeToken.WindowBack]     = "#FDF1F5",
            [ThemeToken.WindowBackGradTo] = "#FBE1EB",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#FBE6EE",
            [ThemeToken.HeadBack]       = "#F9E9EF",
            [ThemeToken.HeadText]       = "#7A4458",
            [ThemeToken.TextPrimary]    = "#3D2230",
            [ThemeToken.TextSecondary]  = "#8A5E6E",
            [ThemeToken.Border]         = "#ECC4D3",
            [ThemeToken.Hover]          = "#FBE7EE",
            [ThemeToken.Pressed]         = "#F5D6E1",
            [ThemeToken.SelectionBack]   = "#FBD9E5",
            [ThemeToken.ToggleOn]        = "#D65A86",
            [ThemeToken.ToggleOff]       = "#C79DAD",
            [ThemeToken.Danger]          = "#C24A5E",
        }, "solid", "gradient"),

        // 15. 靛蓝夜（深蓝纵向渐变 + 亮蓝强调，夜间沉稳）
        Make("indigo-night", "靛蓝夜", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#5B9BFF",
            [ThemeToken.Brand]         = "#4A8BFF",
            [ThemeToken.WindowBack]     = "#16202E",
            [ThemeToken.WindowBackGradTo] = "#1E2E42",
            [ThemeToken.PanelBack]      = "#1F2C3D",
            [ThemeToken.MenuBack]       = "#1F2C3D",
            [ThemeToken.GroupBack]      = "#273749",
            [ThemeToken.HeadBack]       = "#1F2C3D",
            [ThemeToken.HeadText]       = "#9DB4CC",
            [ThemeToken.TextPrimary]    = "#EAF1F8",
            [ThemeToken.TextSecondary]  = "#9DB4CC",
            [ThemeToken.Border]         = "#35485E",
            [ThemeToken.Hover]          = "#2C3D50",
            [ThemeToken.Pressed]         = "#374B61",
            [ThemeToken.SelectionBack]   = "#2C4A6E",
            [ThemeToken.ToggleOn]        = "#5B9BFF",
            [ThemeToken.ToggleOff]       = "#55687E",
            [ThemeToken.Danger]          = "#FF8A7A",
        }, "solid", "gradient"),

        // 16. 琥珀金（深棕纵向渐变 + 金黄强调，复古商务）
        Make("amber-gold", "琥珀金", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#E0A63F",
            [ThemeToken.Brand]         = "#D1972F",
            [ThemeToken.WindowBack]     = "#241D12",
            [ThemeToken.WindowBackGradTo] = "#332817",
            [ThemeToken.PanelBack]      = "#2E2618",
            [ThemeToken.MenuBack]       = "#2E2618",
            [ThemeToken.GroupBack]      = "#382E1D",
            [ThemeToken.HeadBack]       = "#2E2618",
            [ThemeToken.HeadText]       = "#C9B488",
            [ThemeToken.TextPrimary]    = "#F6EEDD",
            [ThemeToken.TextSecondary]  = "#C9B488",
            [ThemeToken.Border]         = "#4A3D26",
            [ThemeToken.Hover]          = "#3A2F1E",
            [ThemeToken.Pressed]         = "#453823",
            [ThemeToken.SelectionBack]   = "#54441F",
            [ThemeToken.ToggleOn]        = "#E0A63F",
            [ThemeToken.ToggleOff]       = "#6B5B3C",
            [ThemeToken.Danger]          = "#E88A5A",
        }, "solid", "gradient"),

        // ===== 音乐主题移植（参考 MusicFreeThemePacks 的毛玻璃/晚霞/深蓝科技/纯白配色与材质；仅取色值、渐变与玻璃思路，不含其位图、布局与代码）=====
        // 21. 毛玻璃翠绿：深色亚克力窗口 + 翠绿强调。窗口底色带 alpha 透出磨砂；面板/分组用深色实色 RGB，保证文字对比度兜底按深底判定、白字不被误翻黑。
        Make("frosted-emerald", "毛玻璃翠绿", new Dictionary<string, string>
        {
            [ThemeToken.Accent]          = "#34D399",
            [ThemeToken.Brand]           = "#34D399",
            [ThemeToken.WindowBack]      = "#101014B3",
            [ThemeToken.PanelBack]       = "#1C1C22",
            [ThemeToken.MenuBack]        = "#1E1E26",
            [ThemeToken.GroupBack]       = "#23232B",
            [ThemeToken.HeadBack]        = "#26262F",
            [ThemeToken.HeadText]        = "#D8D8E2",
            [ThemeToken.TextPrimary]     = "#F2F2F6",
            [ThemeToken.TextSecondary]   = "#A7A7B5",
            [ThemeToken.Border]          = "#35353F",
            [ThemeToken.Hover]           = "#2E2E38",
            [ThemeToken.Pressed]         = "#383844",
            [ThemeToken.SelectionBack]   = "#1E463C",
            [ThemeToken.ToggleOn]        = "#34D399",
            [ThemeToken.ToggleOff]       = "#4A4A55",
            [ThemeToken.Danger]          = "#FF6B6B",
            [ThemeToken.GlassTint]       = "#101014",
            [ThemeToken.GlassTintOpacity] = "45",
        }, "glass"),

        // 22. 晚霞紫粉：深紫→玫紫纵向渐变 + 粉紫强调（参考 sunset-glow）；渐变两端均压深，保证白字可读。
        Make("sunset-glow", "晚霞紫粉", new Dictionary<string, string>
        {
            [ThemeToken.Accent]          = "#F5ABFF",
            [ThemeToken.Brand]           = "#F5ABFF",
            [ThemeToken.WindowBack]      = "#55336B",
            [ThemeToken.WindowBackGradTo] = "#94497A",
            [ThemeToken.PanelBack]       = "#734D81",
            [ThemeToken.MenuBack]        = "#6A4677",
            [ThemeToken.GroupBack]       = "#80558F",
            [ThemeToken.HeadBack]        = "#6A4677",
            [ThemeToken.HeadText]        = "#F3E6F8",
            [ThemeToken.TextPrimary]     = "#FBF3FF",
            [ThemeToken.TextSecondary]   = "#E4CFEE",
            [ThemeToken.Border]          = "#9C7BB0",
            [ThemeToken.Hover]           = "#FFFFFF1A",
            [ThemeToken.Pressed]         = "#FFFFFF26",
            [ThemeToken.SelectionBack]   = "#8E52A3",
            [ThemeToken.ToggleOn]        = "#F5ABFF",
            [ThemeToken.ToggleOff]       = "#6E5578",
            [ThemeToken.Danger]          = "#FF9A9A",
        }, "solid", "gradient"),

        // 23. 深蓝科技：深海蓝纵向渐变 + 荧光黄主强调、科技青标题（参考 blue-technology）；黄色强调按钮文字由适配层自动转黑。
        Make("blue-tech", "深蓝科技", new Dictionary<string, string>
        {
            [ThemeToken.Accent]          = "#FFEE03",
            [ThemeToken.Brand]           = "#38E1FF",
            [ThemeToken.WindowBack]      = "#04122E",
            [ThemeToken.WindowBackGradTo] = "#0A3178",
            [ThemeToken.PanelBack]       = "#062253",
            [ThemeToken.MenuBack]        = "#062253",
            [ThemeToken.GroupBack]       = "#0A2C66",
            [ThemeToken.HeadBack]        = "#08265A",
            [ThemeToken.HeadText]        = "#A9C6F2",
            [ThemeToken.TextPrimary]     = "#EAF2FF",
            [ThemeToken.TextSecondary]   = "#9DB8DE",
            [ThemeToken.Border]          = "#274B86",
            [ThemeToken.Hover]           = "#FFFFFF14",
            [ThemeToken.Pressed]         = "#FFFFFF1F",
            [ThemeToken.SelectionBack]   = "#12558C",
            [ThemeToken.ToggleOn]        = "#FFEE03",
            [ThemeToken.ToggleOff]       = "#2A4A7E",
            [ThemeToken.Danger]          = "#FF6B6B",
        }, "solid", "gradient"),

        // 24. 简约纯白：近白中性灰阶 + 沉稳红强调（参考 light-white，红色较参考值略压深以保证按钮白字对比）。
        Make("pure-white", "简约纯白", new Dictionary<string, string>
        {
            [ThemeToken.Accent]          = "#DC2C39",
            [ThemeToken.Brand]           = "#C81E2C",
            [ThemeToken.WindowBack]      = "#FDFDFD",
            [ThemeToken.PanelBack]       = "#FFFFFF",
            [ThemeToken.MenuBack]        = "#FFFFFF",
            [ThemeToken.GroupBack]       = "#F4F4F4",
            [ThemeToken.HeadBack]        = "#F4F4F4",
            [ThemeToken.HeadText]        = "#555555",
            [ThemeToken.TextPrimary]     = "#1A1A1A",
            [ThemeToken.TextSecondary]   = "#6B6B6B",
            [ThemeToken.Border]          = "#E2E2E2",
            [ThemeToken.Hover]           = "#F2F2F2",
            [ThemeToken.Pressed]         = "#E7E7E7",
            [ThemeToken.SelectionBack]   = "#FBE3E5",
            [ThemeToken.ToggleOn]        = "#DC2C39",
            [ThemeToken.ToggleOff]       = "#D0D0D0",
            [ThemeToken.Danger]          = "#C62828",
        }),

        // ===== 图案 =====
        // 17. 波点（浅色底 + 浅蓝点阵，俏皮清爽）
        Make("polka-dot", "波点", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#2B8FD6",
            [ThemeToken.Brand]         = "#1F7BC0",
            [ThemeToken.WindowBack]     = "#F4FAFF",
            [ThemeToken.WindowBackPattern] = "dots",
            [ThemeToken.WindowBackPatternColor] = "#2B8FD622",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#EAF4FC",
            [ThemeToken.HeadBack]       = "#E1F0FA",
            [ThemeToken.HeadText]       = "#35617C",
            [ThemeToken.TextPrimary]    = "#1C3546",
            [ThemeToken.TextSecondary]  = "#527388",
            [ThemeToken.Border]         = "#BBD8E8",
            [ThemeToken.Hover]          = "#E2F1FA",
            [ThemeToken.Pressed]         = "#D3E8F2",
            [ThemeToken.SelectionBack]   = "#D6EAF7",
            [ThemeToken.ToggleOn]        = "#2B8FD6",
            [ThemeToken.ToggleOff]       = "#9DB9CC",
            [ThemeToken.Danger]          = "#B84A36",
        }, "solid", "pattern"),

        // 18. 斜丝（米白底 + 淡金斜纹，雅致质感）
        Make("diagonal-silk", "斜丝", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#B8860B",
            [ThemeToken.Brand]         = "#A0760A",
            [ThemeToken.WindowBack]     = "#FBF7EE",
            [ThemeToken.WindowBackPattern] = "stripes",
            [ThemeToken.WindowBackPatternColor] = "#B8860B1E",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#F4EDDC",
            [ThemeToken.HeadBack]       = "#F1E8D2",
            [ThemeToken.HeadText]       = "#6B5A2E",
            [ThemeToken.TextPrimary]    = "#3A3118",
            [ThemeToken.TextSecondary]  = "#6E6240",
            [ThemeToken.Border]         = "#DCCFA8",
            [ThemeToken.Hover]          = "#F3ECD9",
            [ThemeToken.Pressed]         = "#EBDFC2",
            [ThemeToken.SelectionBack]   = "#F3E7C8",
            [ThemeToken.ToggleOn]        = "#B8860B",
            [ThemeToken.ToggleOff]       = "#C6B88F",
            [ThemeToken.Danger]          = "#B4553F",
        }, "solid", "pattern"),

        // 19. 棋盘格（浅灰底 + 淡灰格，简约几何）
        Make("checkerboard", "棋盘格", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#5A6472",
            [ThemeToken.Brand]         = "#4A535F",
            [ThemeToken.WindowBack]     = "#F5F6F8",
            [ThemeToken.WindowBackPattern] = "checker",
            [ThemeToken.WindowBackPatternColor] = "#5A647216",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#ECEDF1",
            [ThemeToken.HeadBack]       = "#E6E8ED",
            [ThemeToken.HeadText]       = "#464E5A",
            [ThemeToken.TextPrimary]    = "#28303C",
            [ThemeToken.TextSecondary]  = "#6E7887",
            [ThemeToken.Border]         = "#CDD2DC",
            [ThemeToken.Hover]          = "#EDEEF1",
            [ThemeToken.Pressed]         = "#E2E4E9",
            [ThemeToken.SelectionBack]   = "#E2E8F0",
            [ThemeToken.ToggleOn]        = "#5A6472",
            [ThemeToken.ToggleOff]       = "#9AA3AF",
            [ThemeToken.Danger]          = "#BE5A28",
        }, "solid", "pattern"),

        // ===== 纹理 =====
        // 20. 亚麻（细横纹织物质感，浅灰绿底，柔和护眼）
        Make("linen", "亚麻", new Dictionary<string, string>
        {
            [ThemeToken.Accent]        = "#5C8A7A",
            [ThemeToken.Brand]         = "#4D7A6B",
            [ThemeToken.WindowBack]     = "#F1F4F0",
            [ThemeToken.WindowBackPattern] = "dots",
            [ThemeToken.WindowBackPatternColor] = "#5C8A7A18",
            [ThemeToken.PanelBack]      = "#FFFFFF",
            [ThemeToken.MenuBack]      = "#FFFFFF",
            [ThemeToken.GroupBack]      = "#E8EFE7",
            [ThemeToken.HeadBack]       = "#E3ECE2",
            [ThemeToken.HeadText]       = "#4A6658",
            [ThemeToken.TextPrimary]    = "#22362C",
            [ThemeToken.TextSecondary]  = "#5A7266",
            [ThemeToken.Border]         = "#C2D3C4",
            [ThemeToken.Hover]          = "#E4EEE3",
            [ThemeToken.Pressed]         = "#D6E4D5",
            [ThemeToken.SelectionBack]   = "#D8E8D9",
            [ThemeToken.ToggleOn]        = "#5C8A7A",
            [ThemeToken.ToggleOff]       = "#A9BFAE",
            [ThemeToken.Danger]          = "#B4553F",
        }, "solid", "texture"),
    };
}
