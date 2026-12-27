using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Player.Views;

/// <summary>
/// 启动欢迎窗口：XP 风格蓝底 + 上下深蓝条 + 白色「欢迎使用媒体播放器」。
/// 无边框居中置顶，宽高为主屏的一半；文字位于中间浅蓝区域，斜体加粗、字号随窗口宽高自适应。
/// 本窗口仅负责展示，关闭时机由启动流程按「主窗就绪 + 音乐播完」双条件汇合后控制。
/// </summary>
public sealed class WelcomeWindow : Window
{
    private const string TitleText = "欢迎使用媒体播放器 ";

    private bool _closed;

    public WelcomeWindow()
    {
        var screen = Screens.Primary;
        double scale = screen?.Scaling ?? 1.0;
        var bounds = screen?.Bounds ?? new PixelRect(0, 0, 1280, 720);

        // 宽高均为屏幕的一半（物理像素按缩放换算为逻辑单位）
        Width = bounds.Width / scale / 2;
        Height = bounds.Height / scale / 2;

        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        CanResize = false;
        Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x7F, 0xD6));

        var barBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x38, 0x64));
        double barHeight = Math.Max(18, Height * 0.07);

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions($"{barHeight},*,{barHeight}")
        };

        var topBar = new Border { Background = barBrush };
        Grid.SetRow(topBar, 0);
        var bottomBar = new Border { Background = barBrush };
        Grid.SetRow(bottomBar, 2);

        // 字号同时受宽度（单行容纳整句）与高度约束，取较小值；左右留内边距，避免斜体加粗外伸被裁切。
        double padX = 36;
        double byWidth = (Width - padX * 2) / (TitleText.Length * 1.25);
        double byHeight = Height * 0.10;
        double fontSize = Math.Max(20, Math.Min(byWidth, byHeight));

        var title = new TextBlock
        {
            Text = TitleText,
            Foreground = Brushes.White,
            FontSize = fontSize,
            FontWeight = FontWeight.Bold,
            FontStyle = FontStyle.Italic,
            Margin = new Thickness(padX, 0, padX, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
        };
        Grid.SetRow(title, 1);

        root.Children.Add(topBar);
        root.Children.Add(title);
        root.Children.Add(bottomBar);
        Content = root;
    }

    /// <summary>由启动流程汇合条件满足后调用，关闭欢迎窗。</summary>
    public void CloseWelcome()
    {
        if (_closed) return;
        _closed = true;
        Close();
    }
}
