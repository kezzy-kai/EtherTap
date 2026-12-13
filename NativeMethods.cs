using System.Runtime.InteropServices;

namespace EtherTap;

internal static class NativeMethods
{
    internal const int WsPopup = unchecked((int)0x80000000);
    internal const int WsChild = 0x40000000;
    internal const int WsClipSiblings = 0x04000000;
    internal const int WsExToolWindow = 0x00000080;
    internal const int WsExNoActivate = 0x08000000;
    internal const int WsExTopmost = 0x00000008;
    internal const int GwlExStyle = -20;
    internal const uint WmClose = 0x0010;
    internal const int WmSettingChange = 0x001A;
    internal const int WmMouseActivate = 0x0021;
    internal const int WmCancelMode = 0x001F;
    internal const int WmMouseMove = 0x0200;
    internal const int WmLeftButtonDown = 0x0201;
    internal const int WmLeftButtonUp = 0x0202;
    internal const int WmLeftButtonDoubleClick = 0x0203;
    internal const int WmMouseLeave = 0x02A3;
    internal const int WmCaptureChanged = 0x0215;
    internal const int WmDisplayChange = 0x007E;
    internal const int WmDpiChanged = 0x02E0;
    internal const int WmThemeChanged = 0x031A;
    internal const int MaNoActivate = 3;
    internal const uint SwpNoActivate = 0x0010;
    internal const uint SwpNoZOrder = 0x0004;
    internal const uint SwpShowWindow = 0x0040;
    internal const uint SwpNoOwnerZOrder = 0x0200;
    internal const int SwHide = 0;
    internal const uint GwHwndPrev = 3;
    internal const uint EventSystemForeground = 3;
    internal const uint EventObjectDestroy = 0x8001;
    internal const uint EventObjectShow = 0x8002;
    internal const uint EventObjectHide = 0x8003;
    internal const uint EventObjectReorder = 0x8004;
    internal const uint EventObjectFocus = 0x8005;
    internal const uint EventObjectLocationChange = 0x800B;
    internal const uint WineventSkipOwnProcess = 0x0002;
    internal const uint MonitorDefaultToNearest = 2;
    internal static readonly nint HwndTopmost = -1;
    internal static readonly nint HwndNotTopmost = -2;

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
        internal bool IsEmpty => Width <= 0 || Height <= 0;

        internal bool Contains(PixelRect other) =>
            Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;

        internal bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
        internal PixelRect AtX(int x) => new(x, Top, x + Width, Bottom);

        internal PixelRect Intersect(PixelRect other) =>
            new(Math.Max(Left, other.Left), Math.Max(Top, other.Top),
                Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

        public override string ToString() => $"[{Left},{Top},{Right},{Bottom}]";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseTracking
    {
        internal uint Size;
        internal uint Flags;
        internal nint Window;
        internal uint HoverTime;
    }

    internal static bool TrackLeave(nint hwnd)
    {
        const uint tmeLeave = 2;
        var tracking = new MouseTracking
        {
            Size = (uint)Marshal.SizeOf<MouseTracking>(),
            Flags = tmeLeave,
            Window = hwnd
        };
        return TrackMouseEvent(ref tracking);
    }

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref MouseTracking tracking);

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out System.Drawing.Point point);

    [DllImport("user32.dll")]
    internal static extern bool ScreenToClient(nint window, ref System.Drawing.Point point);

    [DllImport("user32.dll")]
    internal static extern short GetKeyState(int virtualKey);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        internal uint Size;
        internal PixelRect Monitor;
        internal PixelRect WorkArea;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        internal uint Size;
        internal nint Window;
        internal uint CallbackMessage;
        internal uint Edge;
        internal PixelRect Rect;
        internal nint LParam;
    }

    internal static bool IsTaskbarAutoHidden()
    {
        const uint abmGetState = 4;
        const uint absAutoHide = 1;
        var data = new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>() };
        return (SHAppBarMessage(abmGetState, ref data) & absAutoHide) != 0;
    }

    internal delegate void WinEventProc(nint hook, uint eventType, nint hwnd, int objectId,
        int childId, uint threadId, uint time);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    internal static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(nint hwnd, out PixelRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsChild(nint parent, nint hwnd);

    [DllImport("user32.dll")]
    internal static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint hwnd, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    internal static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width,
        int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    internal static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint module,
        WinEventProc callback, uint processId, uint threadId, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnhookWinEvent(nint hook);

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);
}
