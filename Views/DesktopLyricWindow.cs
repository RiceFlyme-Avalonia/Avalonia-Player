using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Player.Core;
using Player.Core.Models;
using Player.Core.NetEase;
using Player.Core.Player;

namespace Player.Views;

/// <summary>
/// 桌面歌词悬浮窗（酷狗式）：无边框纯透明、可置顶、可拖动。
/// 多行上下文排列：当前句高亮居中，前后句半透明依次上下排列，随播放顺序滚动，不串位。
/// 顶部控制条：锁定 / 上一曲 / 播放暂停 / 下一曲；锁定后折叠为小锁图标并禁止拖动。
/// 支持字体 / 字号 / 渐变颜色 / 透明度 / 置顶，以及 ±0.5 秒歌词时间微调；全部持久化到 settings.json。
/// 仅歌词文字与按钮区域响应鼠标，镂空背景通过 Win32 命中测试穿透到下层窗口。
/// </summary>
public sealed class DesktopLyricWindow : Window
{
    private readonly VlcPlayer _player = VlcPlayer.Instance;

    // 两句歌词：A 位 / B 位，按当前句奇偶交替上下（横向）或左右（竖向）
    private readonly TextBlock _lineA;
    private readonly TextBlock _lineB;
    private readonly Grid _lineGrid;
    // 竖向模式下，含外文（字母/数字）的句子整体顺时针旋转 90°；纯中文逐字竖排
    private bool _rotateA, _rotateB;
    // 悬停时显示的细轮廓（不拦截鼠标、不压字）
    private readonly Border _outline;

    // 未锁定时的两套控制按钮条：横向水平排（上方中间）/ 竖向垂直排（右侧中间）
    private readonly StackPanel _barH;
    private readonly StackPanel _barV;
    private readonly Button _hLock, _hPrev, _hPlay, _hNext, _hDec, _hInc, _hSet, _hExit;
    private readonly Button _vLock, _vPrev, _vPlay, _vNext, _vDec, _vInc, _vSet, _vExit;
    // 锁定后仅保留的小锁按钮（点击解锁）
    private readonly Button _lockOnlyBtn;

    private PlayerSettings _settings;
    private TimeSpan _currentPos;
    private bool _locked;
    private bool _hover;
    private ContextMenu? _menu;

    // 歌词时间微调：按钮步进 1 秒，允许范围 ±30 秒
    private const double OffsetStep = 1.0;
    private const double OffsetMax = 30.0;

    private readonly Action<TimeSpan, TimeSpan> _positionHandler;
    private readonly Action<List<LyricLine>> _lyricsHandler;
    private readonly Action<SongTrack?> _songHandler;
    private readonly Action<bool> _stateHandler;

    // ---------- Win32 鼠标穿透 ----------
    private IntPtr _hwnd;
    private SUBCLASSPROC? _subclassProc;
    private IntPtr _origWndProc;
    private DispatcherTimer? _hitTimer;
    private DateTime _lastHitLog = DateTime.MinValue;

    private const uint WM_NCHITTEST = 0x0084;
    private const int HTCLIENT = 1;
    private const int HTTRANSPARENT = -1;
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_WNDPROC = -4;
    private const long WS_EX_LAYERED = 0x00080000;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private static readonly IntPtr SubclassId = (IntPtr)1;

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SUBCLASSPROC pfnSubclass, IntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SUBCLASSPROC pfnSubclass, IntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT pt);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint flags);

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private delegate IntPtr SUBCLASSPROC(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData);

    /// <summary>请求打开设置页并定位到桌面歌词分组（由主窗订阅）。</summary>
    public event Action? RequestOpenSettings;

    /// <summary>请求关闭桌面歌词（由主窗订阅：写配置关闭歌词窗，不退程序）。</summary>
    public event Action? RequestExit;

    /// <summary>锁定状态变化（由主窗/托盘/设置页订阅同步）。</summary>
    public event Action<bool>? LockChanged;

    // 常用中文字体
    private static readonly string[] FontNames =
    {
        "黑体", "微软雅黑", "楷体", "宋体", "仿宋", "幼圆", "隶书", "华文行楷", "华文彩云",
    };

    // 常用字号（与设置页“字号”下拉档位保持一致）
    private static readonly int[] FontSizes = { 28, 32, 36, 40, 44, 48 };

    private static readonly int[] Opacities = { 100, 75, 50, 25, 0 };

    public DesktopLyricWindow(PlayerSettings settings)
    {
        _settings = settings;

        Title = "桌面歌词";
        CanResize = false;
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Manual;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        // 纯透明镂空窗：不使用亚克力/模糊，背景不随皮肤方案变化
        TransparencyLevelHint = new[]
        {
            WindowTransparencyLevel.Transparent,
        };

        // ---------- 未锁定控制按钮条：横向（水平，上方中间）/ 竖向（垂直，右侧中间） ----------
        BuildBars(out _barH, out _barV,
            out _hLock, out _hPrev, out _hPlay, out _hNext, out _hDec, out _hInc, out _hSet, out _hExit,
            out _vLock, out _vPrev, out _vPlay, out _vNext, out _vDec, out _vInc, out _vSet, out _vExit);

        // 锁定后仅保留的小锁按钮（点击解锁）
        _lockOnlyBtn = MakeButton("🔒", 30, 30, 15);
        _lockOnlyBtn.IsVisible = false;

        // ---------- 两句歌词网格（横竖布局由 ApplyOrientation 切换行列与对齐） ----------
        _lineGrid = new Grid
        {
            Margin = new Thickness(8, 4),
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("*,*"),
        };
        _lineA = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _lineB = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _lineGrid.Children.Add(_lineA);
        _lineGrid.Children.Add(_lineB);

        // 悬停细轮廓：半透明白描边、圆角、留外边距，不压住歌词文字；背景留空不参与命中
        _outline = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(4),
            IsVisible = false,
        };

        var root = new Grid();
        root.Children.Add(_outline);
        root.Children.Add(_lineGrid);
        root.Children.Add(_barH);
        root.Children.Add(_barV);
        root.Children.Add(_lockOnlyBtn);
        Content = root;

        // ---------- 交互接线 ----------
        _hLock.Click += (_, _) => SetLock(!_locked);
        _vLock.Click += (_, _) => SetLock(!_locked);
        _lockOnlyBtn.Click += (_, _) => SetLock(false);
        _hPrev.Click += (_, _) => _player.Previous();
        _vPrev.Click += (_, _) => _player.Previous();
        _hNext.Click += (_, _) => _player.Next();
        _vNext.Click += (_, _) => _player.Next();
        _hPlay.Click += (_, _) => _player.TogglePause();
        _vPlay.Click += (_, _) => _player.TogglePause();
        _hDec.Click += (_, _) => NudgeOffset(-OffsetStep);
        _hInc.Click += (_, _) => NudgeOffset(OffsetStep);
        _vDec.Click += (_, _) => NudgeOffset(-OffsetStep);
        _vInc.Click += (_, _) => NudgeOffset(OffsetStep);
        _hSet.Click += (_, _) => RequestOpenSettings?.Invoke();
        _vSet.Click += (_, _) => RequestOpenSettings?.Invoke();
        _hExit.Click += (_, _) => RequestExit?.Invoke();
        _vExit.Click += (_, _) => RequestExit?.Invoke();

        PointerPressed += OnPointerPressed;
        PointerEntered += (_, _) => { _hover = true; RefreshBarVisibility(); };
        PointerExited += (_, _) => { _hover = false; RefreshBarVisibility(); };
        PositionChanged += (_, _) => PersistPosition();

        Opened += (_, _) =>
        {
            ApplyScreenSize();
            // 未手动拖过时，按当前缩放重新定位默认位置（构造阶段 RenderScaling 可能尚未就绪）
            if (string.IsNullOrWhiteSpace(_settings.歌词位置)) RestorePosition();
            HookWindowProc();
            // 后台优先级再纠正一次，等待平台把 RenderScaling / 工作区信息交付完毕，避免高 DPI 下首帧尺寸位置错位
            Dispatcher.UIThread.Post(() =>
            {
                ApplyScreenSize();
                if (string.IsNullOrWhiteSpace(_settings.歌词位置)) RestorePosition();
                RefreshLyric();
            }, DispatcherPriority.Background);
        };

        // 系统缩放变化或跨屏拖到不同缩放显示器时，按新缩放重算窗口尺寸并防越界
        ScalingChanged += (_, _) =>
        {
            ApplyScreenSize();
            if (string.IsNullOrWhiteSpace(_settings.歌词位置)) RestorePosition();
        };

        // 引擎状态订阅（回 UI 线程刷新）
        _positionHandler = (cur, _) => Dispatcher.UIThread.Post(() =>
        {
            _currentPos = cur;
            UpdateLyric(cur);
        });
        _lyricsHandler = _ => Dispatcher.UIThread.Post(RefreshLyric);
        _songHandler = _ => Dispatcher.UIThread.Post(RefreshLyric);
        _stateHandler = _ => Dispatcher.UIThread.Post(UpdatePlayButton);
        _player.PositionChanged += _positionHandler;
        _player.LyricsLoaded += _lyricsHandler;
        _player.CurrentChanged += _songHandler;
        _player.PlayingStateChanged += _stateHandler;

        BuildContextMenu();
        ApplySettings();
        RestorePosition();

        Closed += (_, _) =>
        {
            _hitTimer?.Stop();
            _hitTimer = null;
            if (_hwnd != IntPtr.Zero)
            {
                if (_origWndProc != IntPtr.Zero)
                    SetWindowLongPtr(_hwnd, GWLP_WNDPROC, _origWndProc);
                else if (_subclassProc != null)
                    RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            }
            _player.PositionChanged -= _positionHandler;
            _player.LyricsLoaded -= _lyricsHandler;
            _player.CurrentChanged -= _songHandler;
            _player.PlayingStateChanged -= _stateHandler;
        };
    }

    // ---------- 设置应用 ----------

    /// <summary>用传入设置刷新外观与布局（主窗保存设置后调用）。</summary>
    public void ApplySettings(PlayerSettings settings)
    {
        _settings = settings;
        ApplySettings();
    }

    private void ApplySettings()
    {
        Topmost = _settings.歌词置顶 != "否";
        _locked = _settings.歌词锁定 == "是";
        // 偏移以播放器单例为唯一口径；按当前歌曲从歌曲级偏移存储恢复
        _player.LyricOffsetSec = LyricOffsetStore.Get(_player.Current);

        RefreshBarVisibility();
        UpdatePlayButton();
        if (IsLoaded) ApplyScreenSize();
        RefreshLyric();
    }

    /// <summary>当前是否处于锁定状态。</summary>
    public bool IsLocked => _locked;

    /// <summary>外部（托盘/设置页）切换锁定状态。</summary>
    public void SetLock(bool locked)
    {
        if (_locked == locked) return;
        _locked = locked;
        _settings.歌词锁定 = locked ? "是" : "否";
        Save();
        // 锁定后禁止右键菜单与拖动；解锁恢复菜单
        ContextMenu = locked ? null : _menu;
        RefreshBarVisibility();
        LockChanged?.Invoke(_locked);
    }

    /// <summary>按锁定态/悬停态/横竖布局刷新按钮条与小锁的显隐及定位。</summary>
    private void RefreshBarVisibility()
    {
        bool vertical = _settings.歌词方向 == "竖向";
        if (_locked)
        {
            _barH.IsVisible = false;
            _barV.IsVisible = false;
            _lockOnlyBtn.IsVisible = true;
            // 竖向：小锁贴歌词右侧中间；横向：贴歌词上方中间
            if (vertical)
            {
                _lockOnlyBtn.HorizontalAlignment = HorizontalAlignment.Right;
                _lockOnlyBtn.VerticalAlignment = VerticalAlignment.Center;
            }
            else
            {
                _lockOnlyBtn.HorizontalAlignment = HorizontalAlignment.Center;
                _lockOnlyBtn.VerticalAlignment = VerticalAlignment.Top;
            }
            _outline.IsVisible = false;
            return;
        }

        _lockOnlyBtn.IsVisible = false;
        _barH.IsVisible = !vertical && _hover;
        _barV.IsVisible = vertical && _hover;
        // 横向条排上方中间；竖向条排左侧中间（小锁锁定时贴右侧中间）
        _barH.HorizontalAlignment = HorizontalAlignment.Center;
        _barH.VerticalAlignment = VerticalAlignment.Top;
        _barV.HorizontalAlignment = HorizontalAlignment.Left;
        _barV.VerticalAlignment = VerticalAlignment.Center;

        // 轮廓仅在未锁定且鼠标悬停时显示
        _outline.IsVisible = _hover && !_locked;
    }

    private void UpdatePlayButton()
    {
        string glyph = _player.IsPlaying ? "⏸️" : "▶️";
        _hPlay.Content = glyph;
        _vPlay.Content = glyph;
    }

    // ---------- 歌词刷新（多行上下文） ----------

    private void RefreshLyric() => UpdateLyric(_currentPos);

    private void UpdateLyric(TimeSpan cur)
    {
        var lines = _player.Lyrics;

        // 应用用户时间偏移：正值歌词提前对齐，负值滞后
        var adjusted = cur + TimeSpan.FromSeconds(_player.LyricOffsetSec);
        int idx = lines.Count == 0 ? -1 : LyricParser.FindIndexAt(lines, adjusted);

        if (lines.Count == 0 || idx < 0)
        {
            _lineA.Text = "";
            _rotateA = false;
            SetLine(_lineB, "当前歌曲暂无歌词", highlight: true, isA: false);
            ApplyOrientation();
            return;
        }

        string current = lines[idx].Text;
        string? next = idx + 1 < lines.Count ? lines[idx + 1].Text : null;

        // 偶数句：当前句在 A 位、下一句在 B 位；奇数句：下一句在 A 位、当前句在 B 位（上下/左右交替）
        bool even = idx % 2 == 0;
        string aRaw = even ? current : (next ?? "");
        string bRaw = even ? (next ?? "") : current;
        SetLine(_lineA, aRaw, highlight: even, isA: true);
        SetLine(_lineB, bRaw, highlight: !even, isA: false);
        ApplyOrientation();
    }

    /// <summary>填充单句：横向横排；竖向纯中文逐字成列，含字母/数字的外文句整体保留横排并由 ApplyOrientation 旋转 90°。</summary>
    private void SetLine(TextBlock tb, string raw, bool highlight, bool isA)
    {
        bool vertical = _settings.歌词方向 == "竖向";
        bool rotate = vertical && HasLatinDigit(raw);
        string text = vertical && !rotate ? string.Join("\n", raw.ToCharArray()) : raw;
        tb.Text = text;
        tb.TextWrapping = vertical ? TextWrapping.NoWrap : TextWrapping.Wrap;
        if (isA) _rotateA = rotate; else _rotateB = rotate;
        StyleLine(tb, highlight);
    }

    /// <summary>是否含拉丁字母或数字（外文片段判定依据）。</summary>
    private static bool HasLatinDigit(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (char c in s)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return true;
        }
        return false;
    }


    /// <summary>按角色应用字号/字体/颜色/透明度；两句大小颜色一致，仅当前句加粗区分。</summary>
    private void StyleLine(TextBlock tb, bool highlight)
    {
        double size = double.TryParse(_settings.歌词字号, out var sz) && sz > 0 ? sz : 36;
        var family = new FontFamily(string.IsNullOrWhiteSpace(_settings.歌词字体) ? "楷体" : _settings.歌词字体);
        int tv = int.TryParse(_settings.歌词透明度, out var av) ? av : 100;
        // 新口径 0-100 百分比；兼容旧配置 0-255（大于 100 视为旧 255 口径）
        byte alpha = tv > 100
            ? (byte)Math.Clamp(tv, 0, 255)
            : (byte)Math.Round(255.0 * Math.Clamp(tv, 0, 100) / 100.0);
        var brush = MakeGradientBrush(alpha);

        tb.FontFamily = family;
        tb.FontSize = size;
        tb.FontWeight = highlight ? FontWeight.Bold : FontWeight.Normal;
        tb.Foreground = brush;
        tb.Opacity = 1.0;
    }

    /// <summary>按横/竖布局切换两句的行列位置与对齐：横向上左下右（跨满整行）；竖向左上右下（字符竖排）。</summary>
    private void ApplyOrientation()
    {
        bool vertical = _settings.歌词方向 == "竖向";
        // 竖向两句左右并排占满整高（单行），横向两句各占一行
        _lineGrid.RowDefinitions = vertical ? new RowDefinitions("*") : new RowDefinitions("*,*");
        if (vertical)
        {
            // 左右并排同一行：A 列靠左上侧，B 列靠右下侧
            Grid.SetRow(_lineA, 0);
            Grid.SetColumn(_lineA, 0);
            Grid.SetColumnSpan(_lineA, 1);
            Grid.SetRow(_lineB, 0);
            Grid.SetColumn(_lineB, 1);
            Grid.SetColumnSpan(_lineB, 1);
            _lineA.VerticalAlignment = VerticalAlignment.Top;
            _lineB.VerticalAlignment = VerticalAlignment.Bottom;
            _lineA.HorizontalAlignment = HorizontalAlignment.Left;
            _lineB.HorizontalAlignment = HorizontalAlignment.Right;
            _lineA.TextAlignment = TextAlignment.Left;
            _lineB.TextAlignment = TextAlignment.Right;
        }
        else
        {
            // 两句各占一整行：上句靠左，下句靠右
            Grid.SetRow(_lineA, 0);
            Grid.SetColumn(_lineA, 0);
            Grid.SetColumnSpan(_lineA, 2);
            Grid.SetRow(_lineB, 1);
            Grid.SetColumn(_lineB, 0);
            Grid.SetColumnSpan(_lineB, 2);
            _lineA.HorizontalAlignment = HorizontalAlignment.Left;
            _lineB.HorizontalAlignment = HorizontalAlignment.Right;
            _lineA.VerticalAlignment = VerticalAlignment.Center;
            _lineB.VerticalAlignment = VerticalAlignment.Center;
            _lineA.TextAlignment = TextAlignment.Left;
            _lineB.TextAlignment = TextAlignment.Right;
        }

        // 外文句在竖向窄条内整体顺时针旋转 90°，纯中文逐字竖排
        ApplyRotation(_lineA, vertical && _rotateA);
        ApplyRotation(_lineB, vertical && _rotateB);
        // 竖向按列高自适应压缩字号，防止长句大字号上下被裁
        FitVerticalFontSize();
        RefreshBarVisibility();
    }

    /// <summary>为外文句挂顺时针 90° 旋转变换（围绕文字中心）。</summary>
    private static void ApplyRotation(TextBlock tb, bool rotate)
    {
        tb.RenderTransform = rotate ? new RotateTransform(90) : null;
        tb.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
    }

    /// <summary>竖向模式下按列高/列宽自适应压缩字号：长句自动缩到整列能完整放下，短句保持设置字号；横向不干预。</summary>
    private void FitVerticalFontSize()
    {
        if (_settings.歌词方向 != "竖向") return;
        double baseSize = double.TryParse(_settings.歌词字号, out var bz) && bz > 0 ? bz : 36;

        // 窗口尺寸尚未就绪（NaN/0/非有限）时不压缩，保持设置字号，待布局完成后再次刷新
        bool sizeReady = double.IsFinite(Height) && Height > 0 &&
                         double.IsFinite(Width) && Width > 0;
        if (!sizeReady)
        {
            _lineA.FontSize = baseSize;
            _lineB.FontSize = baseSize;
            return;
        }

        // 网格上下 margin 各 4，再预留少量边距；左右 margin 各 4，两列平分剩余宽度
        double availH = Math.Max(40, Height - 10);
        double availW = Math.Max(20, (Width - 8) / 2.0);
        double fit = Math.Min(baseSize, FitSizeForLine(_lineA, availH, availW));
        fit = Math.Min(fit, FitSizeForLine(_lineB, availH, availW));
        // 兜底：任何一步产生 NaN/Infinity 都回退设置字号，再限制到 [14, baseSize]，杜绝非法字号
        if (!double.IsFinite(fit)) fit = baseSize;
        fit = Math.Clamp(fit, 14, baseSize);
        _lineA.FontSize = fit;
        _lineB.FontSize = fit;
    }

    /// <summary>估算单句在给定列高/列宽内允许的最大字号（不超过设置字号，放不下时按比例缩小）。</summary>
    private double FitSizeForLine(TextBlock tb, double availH, double availW)
    {
        string raw = (tb.Text ?? "").Replace("\n", "");
        if (raw.Length == 0) return double.PositiveInfinity;
        bool rot = ReferenceEquals(tb, _lineA) ? _rotateA : _rotateB;
        double baseSize = double.TryParse(_settings.歌词字号, out var bz) && bz > 0 ? bz : 36;
        double fit = baseSize;
        double perCharH = rot ? 0.55 : 1.35;
        double widthFactor = rot ? 1.1 : 1.05;
        double hUnits = raw.Length * perCharH;
        if (hUnits > 0 && double.IsFinite(availH)) fit = Math.Min(fit, availH / hUnits);
        if (double.IsFinite(availW)) fit = Math.Min(fit, availW / widthFactor);
        return double.IsFinite(fit) ? fit : baseSize;
    }

    /// <summary>构造横向渐变文字画刷，叠加不透明度。</summary>
    private IBrush MakeGradientBrush(byte alpha)
    {
        Color from = ParseColor(_settings.歌词颜色起, Color.FromRgb(0x1E, 0x90, 0xFF));
        Color to = ParseColor(_settings.歌词颜色止, Color.FromRgb(0x00, 0xBF, 0xFF));
        from = Color.FromArgb(alpha, from.R, from.G, from.B);
        to = Color.FromArgb(alpha, to.R, to.G, to.B);

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(from, 0),
                new GradientStop(to, 1),
            },
        };
    }

    private static Color ParseColor(string hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try { return Color.Parse(hex.Trim()); } catch { return fallback; }
    }

    // ---------- 歌词时间微调 ----------

    private void NudgeOffset(double delta)
    {
        double off = Math.Round(Math.Clamp(_player.LyricOffsetSec + delta, -OffsetMax, OffsetMax), 1);
        _player.LyricOffsetSec = off;
        LyricOffsetStore.Set(_player.Current, off);
        UpdateLyric(_currentPos);
    }

    private void ResetOffset()
    {
        _player.LyricOffsetSec = 0;
        LyricOffsetStore.Set(_player.Current, 0);
        UpdateLyric(_currentPos);
    }

    /// <summary>切换窗口布局（横向横条 / 竖向窄条），重算尺寸并限制在工作区内。</summary>
    private void SetOrientation(string orient)
    {
        _settings.歌词方向 = orient;
        Save();
        ApplyScreenSize();
        // 未手动拖动过时，按新方向的默认位置重新定位（横向底中 / 竖向左中）
        if (string.IsNullOrWhiteSpace(_settings.歌词位置)) RestorePosition();
        RefreshLyric();
    }

    // ---------- 窗口尺寸 / 位置持久化 ----------

    /// <summary>按布局比例设置窗口尺寸，并 clamp 到屏幕工作区，防止超出屏幕看不到歌词。</summary>
    private void ApplyScreenSize()
    {
        var screen = GetCurrentScreen();
        PixelRect area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        double scaling = GetScaling();
        double aw = area.Width / scaling;
        double ah = area.Height / scaling;

        bool vertical = _settings.歌词方向 == "竖向";
        // 横向：酷狗横条（宽扁）；竖向：窄高条。均留 12px 边距，不超出工作区。
        // 竖向：宽度略放宽，高度略收；左列靠上、右列靠下。
        double w = vertical ? aw * 0.042 : aw * 0.45;
        double h = vertical ? ah * 0.75 : ah * 0.13;
        double wMin = vertical ? 50 : 90;
        w = Math.Clamp(w, wMin, aw - 24);
        h = Math.Clamp(h, 80, ah - 24);
        Width = w;
        Height = h;
        ClampPositionToScreen(area);
        // 高度（含缩放/跨屏变化）改变后，竖向字号按新列高重新自适应
        FitVerticalFontSize();
    }

    /// <summary>取窗口当前所在显示器；未加载/已释放或查找失败时回退主屏。</summary>
    private Screen? GetCurrentScreen()
    {
        try
        {
            if (PlatformImpl != null)
                return Screens.ScreenFromWindow(this) ?? Screens.Primary ?? Screens.All.FirstOrDefault();
        }
        catch
        {
            // 平台句柄尚未就绪或已释放，按主屏兜底
        }
        return Screens.Primary ?? Screens.All.FirstOrDefault();
    }

    private double GetScaling()
    {
        if (RenderScaling > 0) return RenderScaling;
        var screen = GetCurrentScreen();
        return screen?.Scaling > 0 ? screen.Scaling : 1.0;
    }

    /// <summary>把窗口整窗限制在工作区内（按窗口物理宽高计算右/下边界，禁止越出屏幕）。</summary>
    private void ClampPositionToScreen(PixelRect area)
    {
        double sc = GetScaling();
        double physW = Width * sc;
        double physH = Height * sc;
        double x = Math.Clamp(Position.X, area.X, Math.Max(area.X, area.Right - physW - 12));
        double y = Math.Clamp(Position.Y, area.Y, Math.Max(area.Y, area.Bottom - physH - 12));
        Position = new PixelPoint((int)x, (int)y);
    }

    private void RestorePosition()
    {
        var screen = GetCurrentScreen();
        PixelRect area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);

        int x = -1, y = -1;
        var parts = (_settings.歌词位置 ?? "").Split(',');
        if (parts.Length == 2 && int.TryParse(parts[0], out var px) && int.TryParse(parts[1], out var py))
        {
            x = px; y = py;
        }

        if (x < 0 || y < 0)
        {
            bool vertical = _settings.歌词方向 == "竖向";
            double sc = GetScaling();
            double aw = area.Width / sc;
            double ah = area.Height / sc;
            // 估算窗口逻辑宽高：横向宽扁，竖向窄高
            double estW = Width > 0 ? Width : aw * (vertical ? 0.0325 : 0.45);
            double estH = Height > 0 ? Height : ah * (vertical ? 0.60 : 0.13);

            double lx, ly;
            if (vertical)
            {
                // 竖向：屏幕左侧中间，距左 12px，垂直居中
                lx = 12;
                ly = (ah - estH) / 2.0;
            }
            else
            {
                // 横向：屏幕底部居中、任务栏（工作区底边）上方留 12px
                lx = (aw - estW) / 2.0;
                ly = ah - estH - 12;
            }
            x = (int)(area.X + lx * sc);
            y = (int)(area.Y + ly * sc);
        }

        Position = new PixelPoint(x, y);
        ClampPositionToScreen(area);
    }

    private void PersistPosition()
    {
        _settings.歌词位置 = $"{Position.X},{Position.Y}";
        SettingsStore.Save(_settings);
    }

    // ---------- Win32 穿透钩子 ----------

    private void HookWindowProc()
    {
        if (_hwnd != IntPtr.Zero) return;
        var handle = TryGetPlatformHandle();
        if (handle == null) return;
        _hwnd = handle.Handle;

        long ex0 = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        AppLog.Info($"歌词窗 HWND={_hwnd} 初始 exStyle=0x{ex0:X}");

        _subclassProc = SubclassProc;
        // 优先用 comctl32 子类链挂载；若不可用则回退为直接替换窗口过程
        bool ok = SetWindowSubclass(_hwnd, _subclassProc, SubclassId, IntPtr.Zero);
        if (!ok)
        {
            _origWndProc = SetWindowLongPtr(_hwnd, GWLP_WNDPROC,
                Marshal.GetFunctionPointerForDelegate(_subclassProc));
            AppLog.Warn("SetWindowSubclass 失败，已回退为替换 WndProc");
        }
        else
        {
            AppLog.Info("歌词窗穿透子类链挂载成功");
        }

        // 定时按光标位置同步 WS_EX_TRANSPARENT：仅歌词文字/按钮区可交互，其余区域整窗穿透到下层桌面
        _hitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _hitTimer.Tick += (_, _) => SyncTransparency();
        _hitTimer.Start();
    }

    /// <summary>按当前光标是否落在交互区（文字/按钮），同步整窗鼠标穿透扩展样式。</summary>
    private void SyncTransparency()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!GetCursorPos(out var pt)) return;
        ScreenToClient(_hwnd, ref pt);
        double sc = GetScaling();
        Point p = new(pt.X / sc, pt.Y / sc);
        bool hit = HitTestLyric(p);

        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        long desired = hit ? (ex & ~WS_EX_TRANSPARENT) : (ex | WS_EX_TRANSPARENT);
        if ((ex & WS_EX_TRANSPARENT) != (desired & WS_EX_TRANSPARENT))
        {
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(desired));
            // 扩展样式变更后必须触发帧刷新，系统才按新样式重新做命中测试
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
    }

    private IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uId, IntPtr refData)
    {
        if (msg == WM_NCHITTEST)
        {
            var pt = new POINT
            {
                X = (short)(lParam.ToInt32() & 0xFFFF),
                Y = (short)((lParam.ToInt32() >> 16) & 0xFFFF),
            };
            int sx = pt.X, sy = pt.Y;
            ScreenToClient(hWnd, ref pt);
            // ScreenToClient 返回物理像素；Avalonia 的 Bounds/TranslatePoint 为逻辑像素，
            // 高 DPI 下必须除以缩放比，否则命中矩形被放大，镂空区被误判为命中而无法穿透
            double sc = GetScaling();
            Point p = new Point(pt.X / sc, pt.Y / sc);
            bool hit = HitTestLyric(p);
            // 限频诊断：1.5 秒内只记一条，避免刷屏；定位穿透是否真正到达子类及命中判定
            if (DateTime.UtcNow - _lastHitLog > TimeSpan.FromMilliseconds(1500))
            {
                _lastHitLog = DateTime.UtcNow;
                AppLog.Info($"NCHITTEST screen=({sx},{sy}) client=({p.X:F1},{p.Y:F1}) hit={hit} -> {(hit ? "CLIENT" : "TRANSPARENT")}");
            }
            return hit ? (IntPtr)HTCLIENT : (IntPtr)HTTRANSPARENT;
        }
        if (_origWndProc != IntPtr.Zero)
            return CallWindowProc(_origWndProc, hWnd, msg, wParam, lParam);
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>判断窗口坐标点是否落在任一歌词文字或控制按钮矩形内（留 2px 边距）。锁定态文字区不参与命中，整窗仅小锁可点。</summary>
    private bool HitTestLyric(Point p)
    {
        // 文字按文本尺寸估算命中矩形，避免 TextBlock 整格槽位拦截镂空穿透
        if (!_locked && (TextHit(_lineA, p) || TextHit(_lineB, p))) return true;

        var buttons = new Visual[]
        {
            _lockOnlyBtn,
            _hLock, _hPrev, _hPlay, _hNext, _hDec, _hInc, _hSet, _hExit,
            _vLock, _vPrev, _vPlay, _vNext, _vDec, _vInc, _vSet, _vExit,
        };
        foreach (var v in buttons)
        {
            if (!v.IsVisible || v.Bounds.Width <= 0) continue;
            Point? origin = v.TranslatePoint(new Point(0, 0), this);
            if (origin is null) continue;
            var r = new Rect(origin.Value.X - 2, origin.Value.Y - 2,
                v.Bounds.Width + 4, v.Bounds.Height + 4);
            if (r.Contains(p)) return true;
        }
        return false;
    }

    /// <summary>按文本字数与字号估算单句歌词的命中矩形（横排/竖排分别处理对齐）。</summary>
    private bool TextHit(TextBlock tb, Point p)
    {
        string raw = (tb.Text ?? "").Replace("\n", "");
        if (raw.Length == 0) return false;
        double size = tb.FontSize;
        Point? origin = tb.TranslatePoint(new Point(0, 0), this);
        if (origin is null) return false;

        bool vertical = _settings.歌词方向 == "竖向";
        bool rot = ReferenceEquals(tb, _lineA) ? _rotateA : _rotateB;
        double x, y, w, h;
        if (vertical && rot)
        {
            // 外文句旋转 90°：厚度=字号，纵向长度按字母窄宽估算
            w = size * 1.1;
            h = raw.Length * size * 0.55;
            bool top = ReferenceEquals(tb, _lineA);
            x = top ? origin.Value.X : origin.Value.X + tb.Bounds.Width - w;
            y = top ? origin.Value.Y : origin.Value.Y + tb.Bounds.Height - h;
        }
        else if (vertical)
        {
            w = size * 1.05;
            h = raw.Length * size * 1.1;
            bool top = ReferenceEquals(tb, _lineA);
            x = top ? origin.Value.X : origin.Value.X + tb.Bounds.Width - w;
            y = top ? origin.Value.Y : origin.Value.Y + tb.Bounds.Height - h;
        }
        else
        {
            w = raw.Length * size * 0.9;
            h = size * 1.15;
            bool left = tb.HorizontalAlignment == HorizontalAlignment.Left;
            x = left ? origin.Value.X : origin.Value.X + tb.Bounds.Width - w;
            y = origin.Value.Y + (tb.Bounds.Height - h) / 2.0;
        }
        var r = new Rect(x - 2, y - 2, w + 4, h + 4);
        return r.Contains(p);
    }

    // ---------- 拖动 ----------

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 锁定后禁止拖动；点击菜单按钮时不拦截
        if (_locked) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual v && v.FindAncestorOfType<MenuItem>() is not null) return;
        BeginMoveDrag(e);
    }

    // ---------- 右键菜单（精简） ----------

    private void BuildContextMenu()
    {
        var menu = new ContextMenu();

        // 锁定 / 解锁
        var lockItem = MakeItem("锁定歌词", () => SetLock(!_locked));

        // 时间微调（按钮步进 1 秒；菜单提供 0.5 / 1 / 2 秒档位，范围 ±30 秒）
        var offsetMenu = new MenuItem { Header = "歌词时间" };
        offsetMenu.Items.Add(MakeItem("提前 0.5 秒", () => NudgeOffset(0.5)));
        offsetMenu.Items.Add(MakeItem("滞后 0.5 秒", () => NudgeOffset(-0.5)));
        offsetMenu.Items.Add(MakeItem("提前 1 秒", () => NudgeOffset(1.0)));
        offsetMenu.Items.Add(MakeItem("滞后 1 秒", () => NudgeOffset(-1.0)));
        offsetMenu.Items.Add(MakeItem("提前 2 秒", () => NudgeOffset(2.0)));
        offsetMenu.Items.Add(MakeItem("滞后 2 秒", () => NudgeOffset(-2.0)));
        offsetMenu.Items.Add(MakeItem("归零", ResetOffset));

        // 置顶
        var topmost = MakeItem("窗口置顶", () =>
        {
            _settings.歌词置顶 = _settings.歌词置顶 == "否" ? "是" : "否";
            Topmost = _settings.歌词置顶 != "否";
            Save();
        });

        // 窗口布局：横向横条 / 竖向窄条
        var layoutMenu = new MenuItem { Header = "窗口布局" };
        var horizItem = MakeItem("横向横条", () => SetOrientation("横向"));
        var vertItem = MakeItem("竖向窄条", () => SetOrientation("竖向"));
        layoutMenu.Items.Add(horizItem);
        layoutMenu.Items.Add(vertItem);

        // 字号
        var sizeMenu = new MenuItem { Header = "字号" };
        var sizeItems = new List<(MenuItem Item, int Value)>();
        foreach (var fs in FontSizes)
        {
            var captured = fs;
            var item = MakeItem($"{fs} 号", () =>
            {
                _settings.歌词字号 = captured.ToString();
                ApplySettings();
                Save();
            });
            sizeItems.Add((item, captured));
            sizeMenu.Items.Add(item);
        }

        // 字体
        var fontMenu = new MenuItem { Header = "字体" };
        var fontItems = new List<(MenuItem Item, string Value)>();
        foreach (var fn in FontNames)
        {
            var captured = fn;
            var item = MakeItem(fn, () =>
            {
                _settings.歌词字体 = captured;
                ApplySettings();
                Save();
            });
            fontItems.Add((item, captured));
            fontMenu.Items.Add(item);
        }

        // 颜色套餐
        var colorMenu = new MenuItem { Header = "颜色" };
        var colorItems = new List<(MenuItem Item, string From, string To)>();
        foreach (var scheme in PlayerSettings.LyricColorSchemes)
        {
            var captured = scheme;
            var item = MakeItem(scheme.Name, () =>
            {
                _settings.歌词颜色起 = captured.From;
                _settings.歌词颜色止 = captured.To;
                ApplySettings();
                Save();
            });
            colorItems.Add((item, captured.From, captured.To));
            colorMenu.Items.Add(item);
        }

        // 透明度
        var opacityMenu = new MenuItem { Header = "透明度" };
        var opacityItems = new List<(MenuItem Item, int Value)>();
        foreach (var op in Opacities)
        {
            var captured = op;
            var item = MakeItem($"{op}%", () =>
            {
                _settings.歌词透明度 = captured.ToString();
                ApplySettings();
                Save();
            });
            opacityItems.Add((item, captured));
            opacityMenu.Items.Add(item);
        }

        var more = MakeItem("更多设置…", () => RequestOpenSettings?.Invoke());

        menu.Items.Add(lockItem);
        menu.Items.Add(offsetMenu);
        menu.Items.Add(layoutMenu);
        menu.Items.Add(topmost);
        menu.Items.Add(new Separator());
        menu.Items.Add(sizeMenu);
        menu.Items.Add(fontMenu);
        menu.Items.Add(colorMenu);
        menu.Items.Add(opacityMenu);
        menu.Items.Add(new Separator());
        menu.Items.Add(more);

        // 菜单打开时按当前设置刷新打勾标识
        menu.Opening += (_, _) =>
        {
            lockItem.Icon = _locked ? CheckGlyph() : null;
            horizItem.Icon = _settings.歌词方向 != "竖向" ? CheckGlyph() : null;
            vertItem.Icon = _settings.歌词方向 == "竖向" ? CheckGlyph() : null;
            topmost.Icon = _settings.歌词置顶 != "否" ? CheckGlyph() : null;
            foreach (var (mi, v) in sizeItems) mi.Icon = _settings.歌词字号 == v.ToString() ? CheckGlyph() : null;
            foreach (var (mi, v) in fontItems) mi.Icon = _settings.歌词字体 == v ? CheckGlyph() : null;
            foreach (var (mi, f, t) in colorItems)
                mi.Icon = _settings.歌词颜色起 == f && _settings.歌词颜色止 == t ? CheckGlyph() : null;
            foreach (var (mi, v) in opacityItems) mi.Icon = _settings.歌词透明度 == v.ToString() ? CheckGlyph() : null;
        };

        _menu = menu;
        ContextMenu = _locked ? null : menu;
    }

    /// <summary>构造横向（水平）与竖向（垂直）两套控制按钮条，复用同一组事件处理器。</summary>
    private void BuildBars(
        out StackPanel barH, out StackPanel barV,
        out Button hLock, out Button hPrev, out Button hPlay, out Button hNext, out Button hDec, out Button hInc, out Button hSet, out Button hExit,
        out Button vLock, out Button vPrev, out Button vPlay, out Button vNext, out Button vDec, out Button vInc, out Button vSet, out Button vExit)
    {
        barH = MakeBar(Orientation.Horizontal, "⬅️", "➡️",
            out hLock, out hPrev, out hPlay, out hNext, out hDec, out hInc, out hSet, out hExit);
        barV = MakeBar(Orientation.Vertical, "⬆️", "⬇️",
            out vLock, out vPrev, out vPlay, out vNext, out vDec, out vInc, out vSet, out vExit);
    }

    private StackPanel MakeBar(Orientation orient, string decGlyph, string incGlyph,
        out Button lockBtn, out Button prevBtn, out Button playBtn, out Button nextBtn,
        out Button decBtn, out Button incBtn, out Button setBtn, out Button exitBtn)
    {
        lockBtn = MakeButton("🔓", 34, 34, 16, "锁定歌词");
        prevBtn = MakeButton("⏮", 34, 34, 16, "上一曲");
        playBtn = MakeButton("▶️", 38, 38, 19, "播放 / 暂停");
        nextBtn = MakeButton("⏭", 34, 34, 16, "下一曲");
        decBtn = MakeButton(decGlyph, 34, 34, 16, "滞后 1 秒");
        incBtn = MakeButton(incGlyph, 34, 34, 16, "提前 1 秒");
        setBtn = MakeButton("⚙️", 34, 34, 16, "歌词设置");
        exitBtn = MakeButton("✖️", 34, 34, 16, "关闭桌面歌词");
        return new StackPanel
        {
            Orientation = orient,
            Spacing = 8,
            Children = { lockBtn, prevBtn, playBtn, nextBtn, decBtn, incBtn, setBtn, exitBtn },
        };
    }

    private static Button MakeButton(string glyph, double width, double height, double fontSize, string? tip = null)
    {
        // 文字加黑色描边阴影，浅色背景上也清晰；按钮本身透明、悬停/按下均不变色
        var icon = new TextBlock
        {
            Text = glyph,
            FontSize = fontSize,
            Foreground = Brushes.White,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 1.2,
                OffsetX = 0,
                OffsetY = 0,
                Opacity = 0.9,
            },
        };
        var btn = new Button
        {
            Content = icon,
            Classes = { "LyricCtrlButton" },
            Width = width,
            Height = height,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        if (!string.IsNullOrWhiteSpace(tip)) ToolTip.SetTip(btn, tip);
        return btn;
    }

    private static MenuItem MakeItem(string header, Action? onClick = null)
    {
        var mi = new MenuItem { Header = header };
        if (onClick is not null) mi.Click += (_, _) => onClick();
        return mi;
    }

    private static TextBlock CheckGlyph() => new()
    {
        Text = "✓",
        FontSize = 12,
        FontWeight = FontWeight.SemiBold,
        // 固定中性色，不随皮肤方案变化
        Foreground = Brushes.Gray,
    };

    private void Save() => SettingsStore.Save(_settings);
}
