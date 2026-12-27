using System.Runtime.InteropServices;
using Avalonia.Platform;

namespace Player.Core.Win32;

/// <summary>
/// 自托管 Win32 通知区图标：绕过 Avalonia TrayIcon 公开 API 仅暴露左键点击、
/// 右键只开原生菜单的限制，分别响应左键与右键回调，供自定义弹窗使用。
/// 消息窗口为消息专用隐藏窗口，消息由主线程标准消息循环派发。
/// </summary>
public sealed class NativeTrayIcon : IDisposable
{
    private const int NIM_ADD = 0;
    private const int NIM_DELETE = 2;

    private const uint NIF_ICON = 1;
    private const uint NIF_MESSAGE = 2;
    private const uint NIF_TIP = 4;

    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_APP = 0x8000;

    private const int IMAGE_ICON = 1;
    private const int LR_DEFAULTCOLOR = 0x00000000;
    private const int LR_LOADFROMFILE = 0x00000010;
    private const string ClassName = "PlayerTrayWindow";

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly IntPtr _hwnd;
    private readonly WndProcDelegate _wndProc;
    private IntPtr _hIcon;
    private readonly uint _callbackMessage;
    private bool _disposed;

    /// <summary>左键松开。</summary>
    public event Action? LeftClicked;
    /// <summary>左键双击。</summary>
    public event Action? LeftDoubleClicked;
    /// <summary>右键松开。</summary>
    public event Action? RightClicked;

    public NativeTrayIcon(string tooltip)
    {
        _callbackMessage = WM_APP + 1;
        _wndProc = WndProc;

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = _wndProc,
            hInstance = GetModuleHandleW(null),
            lpszClassName = ClassName,
        };
        RegisterClassExW(ref wc);

        _hwnd = CreateWindowExW(
            0, ClassName, string.Empty, 0,
            0, 0, 0, 0,
            new IntPtr(-3), // HWND_MESSAGE
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        _hIcon = LoadAppIcon();

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP,
            uCallbackMessage = _callbackMessage,
            hIcon = _hIcon,
            szTip = tooltip ?? string.Empty,
        };
        Shell_NotifyIconW(NIM_ADD, ref data);
    }

    /// <summary>从嵌入资源 logo.ico 落地到临时文件后加载为 16×16 图标；失败返回零句柄。</summary>
    private IntPtr LoadAppIcon()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Player/Assets/logo.ico"));
            string tmp = Path.Combine(Path.GetTempPath(), "player-tray.ico");
            using (var fs = File.OpenWrite(tmp))
                stream.CopyTo(fs);
            // 必须带 LR_LOADFROMFILE：否则 hInst 为 0 时 LoadImage 按模块资源名解析，路径不被识别 → 图标句柄为空
            return LoadImageW(IntPtr.Zero, tmp, IMAGE_ICON, 16, 16, LR_DEFAULTCOLOR | LR_LOADFROMFILE);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _callbackMessage)
        {
            uint mouse = unchecked((uint)lParam.ToInt32());
            switch (mouse)
            {
                case WM_LBUTTONUP:
                    LeftClicked?.Invoke();
                    break;
                case WM_LBUTTONDBLCLK:
                    LeftDoubleClicked?.Invoke();
                    break;
                case WM_RBUTTONUP:
                    RightClicked?.Invoke();
                    break;
            }
            return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
        };
        Shell_NotifyIconW(NIM_DELETE, ref data);

        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
        DestroyWindow(_hwnd);
    }

    // ---------- Win32 互译声明 ----------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImageW(
        IntPtr hInst, string lpszName, int uType, int cx, int cy, uint fuLoad);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
}
