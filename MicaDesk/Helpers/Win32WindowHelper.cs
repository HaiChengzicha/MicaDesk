using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MicaDesk.Helpers;

public static class Win32WindowHelper
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int GWLP_HWNDPARENT = -8;
    public const int WS_SYSMENU = 0x00080000;
    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_CAPTION = 0x00C00000;
    private const int WS_THICKFRAME = 0x00040000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const uint LWA_ALPHA = 0x00000002;
    private const uint GW_HWNDPREV = 3;
    private const int DWMWA_CLOAKED = 14;

    private static readonly HashSet<string> IgnoredOcclusionWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "SHELLDLL_DefView",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "EdgeUiInputTopWndClass",
        "DummyDWMListenerWindow",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame",
        "TaskListThumbnailWnd",
        "Internet Explorer_Hidden"
    };

    public const int WM_HOTKEY = 0x0312;
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_NCCALCSIZE = 0x0083;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_DPICHANGED = 0x02E0;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;      // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    private const int WCA_ACCENT_POLICY = 19;

    private enum AccentState
    {
        ACCENT_DISABLED = 0,
        ACCENT_ENABLE_BLURBEHIND = 3,
        ACCENT_ENABLE_ACRYLICBLURBEHIND = 4
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public AccentState AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, [MarshalAs(UnmanagedType.Bool)] bool bRedraw);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int VK_LBUTTON = 0x01;

    public static bool IsLeftMouseButtonDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    public static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

    public static bool IsWindows1122H2OrGreater => Environment.OSVersion.Version.Build >= 22621;

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    public static void ApplyToolWindowStyle(Window window, bool noActivate = false, bool stripSystemButtons = false)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (stripSystemButtons)
        {
            long style = GetWindowLongPtr(handle, GWL_STYLE).ToInt64();
            style &= ~(WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
            SetWindowLongPtr(handle, GWL_STYLE, new IntPtr(style));
        }

        long exStyle = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
        exStyle &= ~WS_EX_APPWINDOW;

        if (noActivate)
        {
            exStyle |= WS_EX_NOACTIVATE;
        }

        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static bool ApplyWin11DrawerVisuals(Window window, bool isDark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        // Make WPF's DirectX composition target transparent so DWM backdrop shows through
        var hwndSource = HwndSource.FromHwnd(handle);
        if (hwndSource?.CompositionTarget != null)
        {
            hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        window.Background = Brushes.Transparent;

        int darkFlag = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));

        if (!IsWindows11)
        {
            return false;
        }

        // Extend DWM glass sheet across the full client area
        var margins = new MARGINS
        {
            cxLeftWidth = -1,
            cxRightWidth = -1,
            cyTopHeight = -1,
            cyBottomHeight = -1
        };
        _ = DwmExtendFrameIntoClientArea(handle, ref margins);

        int cornerPref = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        // Keep Win11 native subtle 1px DWM border (DWMWA_COLOR_DEFAULT) so corners never double-stroke
        int borderColor = unchecked((int)0xFFFFFFFF); // DWMWA_COLOR_DEFAULT
        _ = DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

        if (IsWindows1122H2OrGreater)
        {
            int backdropType = DWMSBT_TRANSIENTWINDOW; // Win11 native Acrylic blur
            int hr = DwmSetWindowAttribute(handle, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
            return hr == 0;
        }

        return false;
    }

    public static void UpdateImmersiveDarkMode(Window window, bool isDark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        int darkFlag = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));
    }

    public static Rect GetWorkAreaForWindowInDips(Window? window)
    {
        var handle = window != null ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
        if (handle == IntPtr.Zero)
        {
            return GetPrimaryWorkAreaInDips(window);
        }

        var monitor = MonitorFromWindow(handle, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return GetPrimaryWorkAreaInDips(window);
        }

        var dpi = VisualTreeHelper.GetDpi(window!);
        double scaleX = dpi.DpiScaleX;
        double scaleY = dpi.DpiScaleY;

        return new Rect(
            info.rcWork.Left / scaleX,
            info.rcWork.Top / scaleY,
            (info.rcWork.Right - info.rcWork.Left) / scaleX,
            (info.rcWork.Bottom - info.rcWork.Top) / scaleY);
    }

    public static Rect GetPrimaryWorkAreaInDips(Visual? referenceVisual = null)
    {
        var primaryPoint = new POINT { X = 0, Y = 0 };
        var monitor = MonitorFromPoint(primaryPoint, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };

        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return SystemParameters.WorkArea;
        }

        double scaleX = 1.0;
        double scaleY = 1.0;

        if (referenceVisual != null)
        {
            var dpi = VisualTreeHelper.GetDpi(referenceVisual);
            scaleX = dpi.DpiScaleX;
            scaleY = dpi.DpiScaleY;
        }

        return new Rect(
            info.rcWork.Left / scaleX,
            info.rcWork.Top / scaleY,
            (info.rcWork.Right - info.rcWork.Left) / scaleX,
            (info.rcWork.Bottom - info.rcWork.Top) / scaleY);
    }

    public static bool HasMonitorToTheRightOfPrimary()
    {
        var primaryPoint = new POINT { X = 0, Y = 0 };
        var primary = MonitorFromPoint(primaryPoint, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (primary == IntPtr.Zero || !GetMonitorInfo(primary, ref info))
        {
            return false;
        }

        var probe = new POINT
        {
            X = info.rcMonitor.Right + 20,
            Y = (info.rcMonitor.Top + info.rcMonitor.Bottom) / 2
        };

        var rightMonitor = MonitorFromPoint(probe, 0);
        return rightMonitor != IntPtr.Zero && rightMonitor != primary;
    }

    public static void MoveWindowFastDips(Window window, double leftDip, double topDip)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        var dpi = VisualTreeHelper.GetDpi(window);
        int pxX = (int)Math.Round(leftDip * dpi.DpiScaleX);
        int pxY = (int)Math.Round(topDip * dpi.DpiScaleY);
        SetWindowPos(handle, IntPtr.Zero, pxX, pxY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static bool ResizeWindowFastDips(
        Window window,
        double leftDip,
        double topDip,
        double widthDip,
        double heightDip,
        ref int lastPxY,
        ref int lastPxH)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return false;

        var dpi = VisualTreeHelper.GetDpi(window);
        int pxX = (int)Math.Round(leftDip * dpi.DpiScaleX);
        int pxY = (int)Math.Round(topDip * dpi.DpiScaleY);
        int pxW = Math.Max(1, (int)Math.Round(widthDip * dpi.DpiScaleX));
        int pxH = Math.Max(1, (int)Math.Round(heightDip * dpi.DpiScaleY));

        if (pxY == lastPxY && pxH == lastPxH)
        {
            return false;
        }

        lastPxY = pxY;
        lastPxH = pxH;
        SetWindowPos(handle, IntPtr.Zero, pxX, pxY, pxW, pxH, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        return true;
    }

    public static IntPtr FindDesktopOwnerHwnd()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
        {
            return progman;
        }

        IntPtr foundOwner = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            if (FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                foundOwner = hWnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        return foundOwner != IntPtr.Zero ? foundOwner : progman;
    }

    public static void SetDesktopCardZOrderMode(Window window, bool elevatedTopmost, bool activate = false)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        long style = GetWindowLongPtr(handle, GWL_STYLE).ToInt64();
        long desiredStyle = style & ~(WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        if (desiredStyle != style)
        {
            SetWindowLongPtr(handle, GWL_STYLE, new IntPtr(desiredStyle));
        }

        // Never toggle WS_EX_TOPMOST via SetWindowLongPtr (Win32 requires SetWindowPos for topmost changes)
        long exStyle = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        long desiredExStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        if (desiredExStyle != exStyle)
        {
            SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(desiredExStyle));
        }

        if (elevatedTopmost)
        {
            if (GetWindowLongPtr(handle, GWLP_HWNDPARENT) != IntPtr.Zero)
            {
                SetWindowLongPtr(handle, GWLP_HWNDPARENT, IntPtr.Zero);
            }

            if (!window.Topmost)
            {
                window.Topmost = true;
            }

            uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW | (activate ? 0u : SWP_NOACTIVATE);
            SetWindowPos(handle, HWND_TOPMOST, 0, 0, 0, 0, flags);
        }
        else
        {
            if (window.Topmost)
            {
                window.Topmost = false;
            }

            SetWindowPos(handle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);

            IntPtr owner = FindDesktopOwnerHwnd();
            if (owner != IntPtr.Zero && GetWindowLongPtr(handle, GWLP_HWNDPARENT) != owner)
            {
                SetWindowLongPtr(handle, GWLP_HWNDPARENT, owner);
            }

            SetWindowPos(handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }
    }

    public static uint GetAcrylicTintAbgr(string glassTheme, string opacityPreset)
    {
        bool isLight = string.Equals(glassTheme, "Light", StringComparison.OrdinalIgnoreCase);
        return (isLight, opacityPreset?.ToLowerInvariant()) switch
        {
            // Format is 0xAABBGGRR — clean high-translucency glass (no muddy grain)
            (true, "crystal") => 0x32FAF8F6u,   // ~20% crisp icy light
            (true, "deep") => 0x84F2F0EEu,      // ~52% milky light
            (true, _) => 0x54F6F4F2u,           // ~33% balanced light
            (false, "crystal") => 0x1024201Cu,  // ~6% crystal dark
            (false, "deep") => 0x461E1A16u,     // ~27% deep smoked dark
            _ => 0x1C24201Cu                    // ~11% clean v2.0 balanced dark
        };
    }

    public static bool ApplyLayeredTranslucentGlass(Window window, uint gradientAbgr = 0x1C24201Cu)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        if (IsWindows11)
        {
            int cornerPref = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }

        // Always keep ACCENT_ENABLE_ACRYLICBLURBEHIND (never toggle to BLURBEHIND during drag, which flashes black/white on Build 26300)
        var policy = new AccentPolicy
        {
            AccentState = AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND,
            AccentFlags = 2,
            GradientColor = gradientAbgr,
            AnimationId = 0
        };

        int policySize = Marshal.SizeOf<AccentPolicy>();
        IntPtr policyPtr = Marshal.AllocHGlobal(policySize);
        try
        {
            Marshal.StructureToPtr(policy, policyPtr, fDeleteOld: false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = policyPtr,
                SizeOfData = policySize
            };
            int result = SetWindowCompositionAttribute(handle, ref data);
            return result != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(policyPtr);
        }
    }

    public static void ApplyRoundedWindowRegion(Window window, double radiusDip = 10.0)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect))
        {
            return;
        }

        int width = rect.Right - rect.Left;
        int height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(window);
        int ellipse = Math.Max(2, (int)Math.Round(radiusDip * 2 * dpi.DpiScaleX));
        IntPtr rgn = CreateRoundRectRgn(0, 0, width + 1, height + 1, ellipse, ellipse);
        if (rgn != IntPtr.Zero && SetWindowRgn(handle, rgn, true) == 0)
        {
            DeleteObject(rgn);
        }
    }

    public static bool ApplyDarkTranslucentGlass(Window window, bool isDragging = false)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        var hwndSource = HwndSource.FromHwnd(handle);
        if (hwndSource?.CompositionTarget != null)
        {
            hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
        }

        window.Background = Brushes.Transparent;

        int darkFlag = 1;
        _ = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));

        if (IsWindows11)
        {
            var margins = new MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1
            };
            _ = DwmExtendFrameIntoClientArea(handle, ref margins);

            int cornerPref = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            int borderColor = unchecked((int)0xFFFFFFFF);
            _ = DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }

        // Leave DWMWA_SYSTEMBACKDROP_TYPE untouched (DWMSBT_AUTO) so Win11 DWM does not cancel AccentPolicy into solid black

        var policy = new AccentPolicy
        {
            AccentState = isDragging
                ? AccentState.ACCENT_ENABLE_BLURBEHIND
                : AccentState.ACCENT_ENABLE_ACRYLICBLURBEHIND,
            AccentFlags = 2,
            GradientColor = 0x2E28221E, // ~18% cool smoked tint ABGR
            AnimationId = 0
        };

        int policySize = Marshal.SizeOf<AccentPolicy>();
        IntPtr policyPtr = Marshal.AllocHGlobal(policySize);
        try
        {
            Marshal.StructureToPtr(policy, policyPtr, fDeleteOld: false);
            var data = new WindowCompositionAttributeData
            {
                Attribute = WCA_ACCENT_POLICY,
                Data = policyPtr,
                SizeOfData = policySize
            };
            int result = SetWindowCompositionAttribute(handle, ref data);
            return result != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(policyPtr);
        }
    }

    public static bool ApplyStudioWindowVisuals(Window window, bool isDark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        int darkFlag = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkFlag, sizeof(int));

        if (!IsWindows11)
        {
            return false;
        }

        int cornerPref = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

        if (IsWindows1122H2OrGreater)
        {
            var hwndSource = HwndSource.FromHwnd(handle);
            if (hwndSource?.CompositionTarget != null)
            {
                hwndSource.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            window.Background = Brushes.Transparent;

            var margins = new MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1
            };
            _ = DwmExtendFrameIntoClientArea(handle, ref margins);

            int backdropType = DWMSBT_MAINWINDOW; // Mica
            int hr = DwmSetWindowAttribute(handle, DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType, sizeof(int));
            return hr == 0;
        }

        return false;
    }

    public static void ApplyDesktopWidgetStyle(Window window, bool topmost)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        long style = GetWindowLongPtr(handle, GWL_STYLE).ToInt64();
        style &= ~(WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        SetWindowLongPtr(handle, GWL_STYLE, new IntPtr(style));

        long exStyle = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW;
        exStyle &= ~WS_EX_APPWINDOW;
        if (topmost)
        {
            exStyle |= WS_EX_TOPMOST;
        }
        else
        {
            exStyle &= ~WS_EX_TOPMOST;
        }
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(exStyle));

        window.Topmost = topmost;
        SetWindowPos(
            handle,
            topmost ? HWND_TOPMOST : HWND_BOTTOM,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void SendWindowToBottom(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        SetWindowPos(handle, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public static void KeepWindowAtBottomOnPosChanging(IntPtr lParam)
    {
        if (lParam == IntPtr.Zero) return;
        var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
        // Only intercept explicit Z-order changes; never hijack move/resize/animation frames
        if ((pos.flags & SWP_NOZORDER) != 0) return;
        if (pos.hwndInsertAfter == HWND_BOTTOM) return;
        pos.hwndInsertAfter = HWND_BOTTOM;
        Marshal.StructureToPtr(pos, lParam, fDeleteOld: false);
    }

    public static void BringWindowToFront(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            SetForegroundWindow(handle);
        }

        window.Activate();
    }

    public static bool IsCursorInsideWindow(Window window, int paddingPx = 0)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect) || !GetCursorPos(out var pt))
        {
            return false;
        }

        return pt.X >= rect.Left - paddingPx
            && pt.X <= rect.Right + paddingPx
            && pt.Y >= rect.Top - paddingPx
            && pt.Y <= rect.Bottom + paddingPx;
    }

    /// <summary>
    /// Checks whether other visible, uncloaked windows above this window in Z-order cover
    /// at least <paramref name="thresholdRatio"/> of the window's area (via 4x4 grid sampling).
    /// </summary>
    public static bool IsWindowOccluded(Window window, double thresholdRatio = 0.45)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !IsWindowVisible(handle) || IsIconic(handle))
        {
            return true;
        }

        if (!GetWindowRect(handle, out var targetRect))
        {
            return false;
        }

        int width = targetRect.Right - targetRect.Left;
        int height = targetRect.Bottom - targetRect.Top;
        if (width <= 0 || height <= 0)
        {
            return true;
        }

        // 4x4 sample grid (16 points) inside the window bounds to avoid double-counting overlapping windows
        const int gridN = 4;
        const int totalPoints = gridN * gridN;
        int requiredCovered = Math.Max(1, (int)Math.Ceiling(totalPoints * Math.Clamp(thresholdRatio, 0.1, 1.0)));
        uint coveredMask = 0;
        int coveredCount = 0;

        IntPtr cur = GetWindow(handle, GW_HWNDPREV);
        var classBuf = new StringBuilder(128);
        int safety = 0;
        while (cur != IntPtr.Zero && safety++ < 100)
        {
            if (IsWindowVisible(cur) && !IsIconic(cur))
            {
                // Skip DWM-cloaked windows (e.g. UWP background apps / other virtual desktops)
                if (DwmGetWindowAttribute(cur, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                {
                    cur = GetWindow(cur, GW_HWNDPREV);
                    continue;
                }

                // Skip tool windows, non-activating overlays, and click-through layered windows
                long exStyle = GetWindowLongPtr(cur, GWL_EXSTYLE).ToInt64();
                if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0 ||
                    (exStyle & (WS_EX_TRANSPARENT | WS_EX_LAYERED)) == (WS_EX_TRANSPARENT | WS_EX_LAYERED))
                {
                    cur = GetWindow(cur, GW_HWNDPREV);
                    continue;
                }

                // Skip fully transparent layered windows
                if ((exStyle & WS_EX_LAYERED) != 0 &&
                    GetLayeredWindowAttributes(cur, out _, out byte alpha, out uint flags) &&
                    (flags & LWA_ALPHA) != 0 && alpha < 20)
                {
                    cur = GetWindow(cur, GW_HWNDPREV);
                    continue;
                }

                // Skip desktop shell / system host windows (WorkerW, Progman, CoreWindow, etc.)
                classBuf.Clear();
                if (GetClassName(cur, classBuf, classBuf.Capacity) > 0 &&
                    IgnoredOcclusionWindowClasses.Contains(classBuf.ToString()))
                {
                    cur = GetWindow(cur, GW_HWNDPREV);
                    continue;
                }

                // Require a real window title or standard window frame so invisible helper windows are ignored
                long style = GetWindowLongPtr(cur, GWL_STYLE).ToInt64();
                if (GetWindowTextLength(cur) == 0 && (style & (WS_CAPTION | WS_THICKFRAME)) == 0)
                {
                    cur = GetWindow(cur, GW_HWNDPREV);
                    continue;
                }

                if (GetWindowRect(cur, out var r) &&
                    r.Right > r.Left && r.Bottom > r.Top &&
                    r.Left < targetRect.Right && r.Right > targetRect.Left &&
                    r.Top < targetRect.Bottom && r.Bottom > targetRect.Top)
                {
                    for (int gy = 0; gy < gridN; gy++)
                    {
                        int py = targetRect.Top + (int)((gy + 0.5) * height / gridN);
                        if (py < r.Top || py >= r.Bottom) continue;

                        for (int gx = 0; gx < gridN; gx++)
                        {
                            int bit = gy * gridN + gx;
                            if ((coveredMask & (1u << bit)) != 0) continue;

                            int px = targetRect.Left + (int)((gx + 0.5) * width / gridN);
                            if (px >= r.Left && px < r.Right)
                            {
                                coveredMask |= 1u << bit;
                                coveredCount++;
                                if (coveredCount >= requiredCovered)
                                {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }

            cur = GetWindow(cur, GW_HWNDPREV);
        }

        return false;
    }
}
