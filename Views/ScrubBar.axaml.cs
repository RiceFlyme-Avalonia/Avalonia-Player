using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Player.Views;

/// <summary>
/// 轻量进度/音量条：点击轨道即跳到点击点，按住可拖动。
/// <see cref="Value"/> 为 0..1 归一化值，程序回写（如播放进度）直接赋值即可，不会触发用户事件；
/// 用户交互仅通过 <see cref="SeekStarted"/>/<see cref="SeekDelta"/>/<see cref="SeekCompleted"/> 通知。
/// </summary>
public sealed partial class ScrubBar : UserControl
{
    /// <summary>归一化值（0..1）。</summary>
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ScrubBar, double>(nameof(Value), 0.0,
            coerce: (_, v) => Math.Clamp(v, 0.0, 1.0));

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>用户按下（点击/拖动开始），参数为当前 ratio。</summary>
    public event Action<double>? SeekStarted;
    /// <summary>用户拖动中（含点击瞬间），参数为当前 ratio。</summary>
    public event Action<double>? SeekDelta;
    /// <summary>用户释放，参数为最终 ratio。</summary>
    public event Action<double>? SeekCompleted;

    private bool _dragging;
    private const double ThumbWidth = 12.0;

    public ScrubBar()
    {
        InitializeComponent();

        Root.PointerPressed += OnPointerPressed;
        Root.PointerMoved += OnPointerMoved;
        Root.PointerReleased += OnPointerReleased;
        Root.SizeChanged += (_, _) => UpdateVisual();
        // 首次布局完成后刷新一次定位
        Root.AttachedToVisualTree += (_, _) => UpdateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty)
            UpdateVisual();
    }

    /// <summary>按下：捕获指针、立即跳到点击位置（点击即跳转）。</summary>
    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragging = true;
        e.Pointer.Capture(Root);
        double ratio = RatioFromX(e.GetPosition(Root).X);
        Value = ratio;
        SeekStarted?.Invoke(ratio);
        SeekDelta?.Invoke(ratio);
        e.Handled = true;
    }

    /// <summary>拖动：实时更新值。</summary>
    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        double ratio = RatioFromX(e.GetPosition(Root).X);
        Value = ratio;
        SeekDelta?.Invoke(ratio);
        e.Handled = true;
    }

    /// <summary>释放：通知最终位置并释放捕获。</summary>
    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        double ratio = RatioFromX(e.GetPosition(Root).X);
        Value = ratio;
        SeekCompleted?.Invoke(ratio);
        e.Pointer.Capture(null); // 释放捕获
        e.Handled = true;
    }

    /// <summary>把鼠标 x 换算为 0..1：让滑块中心对齐鼠标，并在两端 clamp。</summary>
    private double RatioFromX(double x)
    {
        double width = Root.Bounds.Width;
        double travel = width - ThumbWidth;
        if (travel <= 0) return 0;
        return Math.Clamp((x - ThumbWidth / 2.0) / travel, 0.0, 1.0);
    }

    /// <summary>按当前 Value 与实际宽度定位滑块、设置填充宽度。</summary>
    private void UpdateVisual()
    {
        double width = Root.Bounds.Width;
        if (width <= 0) return;

        double travel = width - ThumbWidth;
        double left = Value * travel;
        Thumb.Margin = new Thickness(left, 0, 0, 0);
        Fill.Width = left + ThumbWidth / 2.0;
    }
}
