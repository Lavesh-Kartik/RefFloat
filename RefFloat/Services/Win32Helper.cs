using System.Runtime.InteropServices;

namespace RefFloat.Services;

public static class Win32Helper
{
    public const int WmHotkey = 0x0312;

    private const int GwlExStyle = -20;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExLayered = 0x00080000;
    private const uint LwaAlpha = 0x00000002;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private static readonly IntPtr HwndTopmost = new(-1);
    private static readonly IntPtr HwndNoTopmost = new(-2);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkT = 0x54;
    private const uint VkG = 0x47;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    public static bool IsControlOnlyPressed() =>
        (GetAsyncKeyState(VkControl) & 0x8000) != 0 &&
        (GetAsyncKeyState(VkMenu) & 0x8000) == 0 &&
        (GetAsyncKeyState(VkShift) & 0x8000) == 0;

    public static bool IsAltOnlyPressed() =>
        (GetAsyncKeyState(VkMenu) & 0x8000) != 0 &&
        (GetAsyncKeyState(VkControl) & 0x8000) == 0 &&
        (GetAsyncKeyState(VkShift) & 0x8000) == 0;

    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            GC.WaitForPendingFinalizers();
            _ = SetProcessWorkingSetSize(
                System.Diagnostics.Process.GetCurrentProcess().Handle,
                new IntPtr(-1),
                new IntPtr(-1));
        }
        catch
        {
            // Best-effort OS working-set trim
        }
    }

    public static void ApplyModernWindowChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int darkMode = 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

            int cornerPref = DwmwcpRound;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

            // COLORREF format 0x00BBGGRR for subtle hairline #2E2E34
            int borderColor = 0x00342E2E;
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions lacking DWMWA_WINDOW_CORNER_PREFERENCE
        }
    }

    public static void SetWindowOpacity(IntPtr hwnd, double opacity)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        double clamped = Math.Clamp(opacity, 0.25, 1.0);
        uint exStyle = GetExtendedStyle(hwnd);
        if ((exStyle & WsExLayered) == 0)
        {
            SetExtendedStyle(hwnd, exStyle | WsExLayered);
        }

        byte alpha = (byte)Math.Round(clamped * 255.0);
        SetLayeredWindowAttributes(hwnd, 0, alpha, LwaAlpha);
    }

    public static void SetClickThrough(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        uint exStyle = GetExtendedStyle(hwnd) | WsExLayered;
        exStyle = enabled ? (exStyle | WsExTransparent) : (exStyle & ~WsExTransparent);
        SetExtendedStyle(hwnd, exStyle);
    }

    public static void EnsureTopmost(IntPtr hwnd, bool topmost)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SetWindowPos(
            hwnd,
            topmost ? HwndTopmost : HwndNoTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public static bool TryRegisterGhostHotkey(IntPtr hwnd, int hotkeyId, out string label)
    {
        if (hwnd != IntPtr.Zero && RegisterHotKey(hwnd, hotkeyId, ModControl | ModAlt | ModNoRepeat, VkT))
        {
            label = "Ctrl+Alt+T";
            return true;
        }

        if (hwnd != IntPtr.Zero && RegisterHotKey(hwnd, hotkeyId, ModControl | ModShift | ModAlt | ModNoRepeat, VkG))
        {
            label = "Ctrl+Shift+Alt+G";
            return true;
        }

        label = "Ctrl+Alt+T";
        return false;
    }

    public static void UnregisterGhostHotkey(IntPtr hwnd, int hotkeyId)
    {
        if (hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(hwnd, hotkeyId);
        }
    }

    private static uint GetExtendedStyle(IntPtr hwnd)
    {
        return IntPtr.Size == 8
            ? unchecked((uint)GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64())
            : unchecked((uint)GetWindowLong32(hwnd, GwlExStyle));
    }

    private static void SetExtendedStyle(IntPtr hwnd, uint exStyle)
    {
        if (IntPtr.Size == 8)
        {
            SetWindowLongPtr64(hwnd, GwlExStyle, new IntPtr(unchecked((int)exStyle)));
        }
        else
        {
            SetWindowLong32(hwnd, GwlExStyle, unchecked((int)exStyle));
        }
    }
}
