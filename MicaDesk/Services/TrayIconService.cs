using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace MicaDesk.Services;

public sealed class TrayIconService : IDisposable
{
    private const int WM_TRAYICON = 0x8000 + 0x101;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIM_SETVERSION = 0x00000004;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint TrayIconId = 1001;

    private readonly uint _taskbarCreatedMessage;
    private HwndSource? _hwndSource;
    private IntPtr _iconHandle;
    private bool _isAdded;
    private bool _isV4;
    private bool _isDisposed;
    private ContextMenu? _contextMenu;
    private string _tooltip = "MicaDesk";

    public event Action? LeftClicked;
    public event Action? BeforeMenuOpen;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFOHEADER pbmi,
        uint iUsage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    public TrayIconService()
    {
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
    }

    public void Initialize(ContextMenu contextMenu, string tooltip = "MicaDesk")
    {
        if (_hwndSource != null)
        {
            Dispose();
            _isDisposed = false;
        }

        _contextMenu = contextMenu;
        _tooltip = tooltip;

        var parameters = new HwndSourceParameters("MicaDesk_TrayMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        _iconHandle = CreateMinimalSidebarIcon();
        AddTrayIcon();
    }

    public void UpdateTooltip(string tooltip)
    {
        _tooltip = tooltip;
        if (!_isAdded || _hwndSource == null)
        {
            return;
        }

        var data = CreateNotifyIconData();
        data.uFlags = NIF_TIP;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void AddTrayIcon()
    {
        if (_hwndSource == null)
        {
            return;
        }

        var data = CreateNotifyIconData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        _isAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        if (_isAdded)
        {
            _isV4 = Shell_NotifyIcon(NIM_SETVERSION, ref data);
        }
    }

    private NOTIFYICONDATA CreateNotifyIconData()
    {
        return new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwndSource?.Handle ?? IntPtr.Zero,
            uID = TrayIconId,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _iconHandle,
            szTip = _tooltip,
            uTimeoutOrVersion = NOTIFYICON_VERSION_4
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!_isDisposed && _taskbarCreatedMessage != 0 && msg == (int)_taskbarCreatedMessage)
        {
            AddTrayIcon();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON)
        {
            int mouseMsg = unchecked((int)lParam.ToInt64()) & 0xFFFF;
            if (mouseMsg == WM_LBUTTONUP)
            {
                LeftClicked?.Invoke();
                handled = true;
            }
            else if (mouseMsg == WM_CONTEXTMENU || (!_isV4 && mouseMsg == WM_RBUTTONUP))
            {
                ShowContextMenu();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_contextMenu == null || _hwndSource == null)
        {
            return;
        }

        BeforeMenuOpen?.Invoke();
        SetForegroundWindow(_hwndSource.Handle);
        _contextMenu.IsOpen = true;
    }

    /// <summary>
    /// Generates a crisp 32x32 minimalist tray icon representing a docked right-edge drawer.
    /// Zero external icon asset dependency so single-file publishing stays clean.
    /// </summary>
    private static IntPtr CreateMinimalSidebarIcon()
    {
        const int size = 32;
        var pixels = new byte[size * size * 4]; // BGRA

        static void SetPixel(byte[] buf, int x, int y, byte r, byte g, byte b, byte a)
        {
            if (x < 0 || x >= size || y < 0 || y >= size) return;
            // Top-down DIB
            int idx = (y * size + x) * 4;
            buf[idx] = b;
            buf[idx + 1] = g;
            buf[idx + 2] = r;
            buf[idx + 3] = a;
        }

        static bool InRoundedRect(int x, int y, int left, int top, int right, int bottom, int radius)
        {
            if (x < left || x > right || y < top || y > bottom) return false;
            int dx = 0;
            int dy = 0;
            if (x < left + radius) dx = left + radius - x;
            else if (x > right - radius) dx = x - (right - radius);
            if (y < top + radius) dy = top + radius - y;
            else if (y > bottom - radius) dy = y - (bottom - radius);
            return dx * dx + dy * dy <= radius * radius;
        }

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // Outer crisp rounded window frame
                bool inOuter = InRoundedRect(x, y, 2, 4, 29, 27, 5);
                bool inInner = InRoundedRect(x, y, 5, 7, 26, 24, 3);
                if (inOuter && !inInner)
                {
                    SetPixel(pixels, x, y, 240, 244, 248, 255);
                }
                else if (inInner)
                {
                    // Subtle dark backing for readability on both light & dark taskbars
                    SetPixel(pixels, x, y, 28, 32, 38, 215);
                }

                // Right-side docked drawer accent bar
                if (InRoundedRect(x, y, 18, 8, 25, 23, 2))
                {
                    SetPixel(pixels, x, y, 76, 194, 255, 255);
                }
            }
        }

        var bmi = new BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size, // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0 // BI_RGB
        };

        IntPtr hColor = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hColor == IntPtr.Zero || bits == IntPtr.Zero)
        {
            if (hColor != IntPtr.Zero) DeleteObject(hColor);
            return IntPtr.Zero;
        }

        Marshal.Copy(pixels, 0, bits, pixels.Length);
        var zeroMask = new byte[((size + 15) / 16) * 2 * size];
        var maskPin = GCHandle.Alloc(zeroMask, GCHandleType.Pinned);
        IntPtr hMask;
        try
        {
            hMask = CreateBitmap(size, size, 1, 1, maskPin.AddrOfPinnedObject());
        }
        finally
        {
            maskPin.Free();
        }

        var iconInfo = new ICONINFO
        {
            fIcon = true,
            hbmColor = hColor,
            hbmMask = hMask
        };

        IntPtr hIcon = CreateIconIndirect(ref iconInfo);
        DeleteObject(hColor);
        if (hMask != IntPtr.Zero)
        {
            DeleteObject(hMask);
        }

        return hIcon;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;

        if (_isAdded && _hwndSource != null)
        {
            var data = CreateNotifyIconData();
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _isAdded = false;
        }

        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource?.Dispose();
        _hwndSource = null;
    }
}
