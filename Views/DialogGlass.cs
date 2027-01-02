using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Player.Core.Skin;

namespace Player.Views;

/// <summary>
/// 普通对话框的玻璃材质统一处理。
/// 玻璃皮肤下启用窗口级亚克力/模糊降级链，并叠加高不透明的 <see cref="ThemeToken.MenuBack"/> 玻璃底色，
/// 避免原来直接使用半透明 WindowBack（如 #FFFFFF59）却未开透明级别，导致弹窗“裸透明”、文字穿透；
/// 非玻璃皮肤保持实色 WindowBack，行为与旧版完全一致。
/// 注意：右键菜单 / 下拉 / ToolTip 等独立 Popup 不是 Window，无法挂窗口亚克力，统一在样式里用不透明 MenuBack。
/// </summary>
public static class DialogGlass
{
    /// <summary>亚克力/模糊实际生效时的玻璃底色 alpha（约 78%，保留磨砂通透感同时保证文字可读）。</summary>
    private const byte BlurredAlpha = 200;

    /// <summary>平台不支持模糊（实际级别降级为 Transparent/None）时完全不透明，杜绝背后内容重影。</summary>
    private const byte OpaqueAlpha = 255;

    /// <summary>在对话框构造、Content 赋值后调用：按当前皮肤决定是否启用玻璃材质。</summary>
    public static void Apply(Window win)
    {
        if (!ThemePalette.IsGlass)
        {
            win.Background = ThemePalette.GetBrush(ThemeToken.WindowBack);
            return;
        }

        win.TransparencyLevelHint = new[]
        {
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.Transparent,
        };

        // 构造期先给保守的高不透明底色；窗口打开、实际透明级别确定后，再按是否真有模糊调整通透度。
        win.Background = BuildTint(OpaqueAlpha);
        win.Opened += (_, _) =>
        {
            // Avalonia 12 中 WindowTransparencyLevel 为值类型（静态属性而非枚举常量），用相等比较。
            var actual = win.ActualTransparencyLevel;
            bool blurred = actual == WindowTransparencyLevel.AcrylicBlur
                        || actual == WindowTransparencyLevel.Blur;
            win.Background = BuildTint(blurred ? BlurredAlpha : OpaqueAlpha);
        };
    }

    /// <summary>以 MenuBack（与右键菜单/弹出层同色）为基色，叠加指定 alpha 生成玻璃底色。</summary>
    private static IBrush BuildTint(byte alpha)
    {
        var c = ThemePalette.GetColor(ThemeToken.MenuBack);
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }
}
