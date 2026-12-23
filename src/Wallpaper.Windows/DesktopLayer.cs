using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Wallpaper.Windows;

internal sealed record DesktopLayer(nint Parent, nint Icons, nint Worker, bool Raised)
{
    private const uint CreateWallpaperWorker = 0x052C;
    private const int ExtendedStyle = -20;
    private const int NoRedirectionBitmap = 0x00200000;
    private const uint LayeredWindow = 0x00080000;
    private const uint ChildWindow = 0x40000000;
    private const uint ClipSiblings = 0x04000000;
    private const uint ClipChildren = 0x02000000;
    private const uint DisableInput = 0x08000000;
    private const uint NoActivate = 0x08000000;
    private const uint ToolWindow = 0x00000080;
    private const uint NoActivateOnPosition = 0x0010;
    private const uint PreserveZOrder = 0x0004;
    private const uint NextSibling = 2;
    private const uint DefaultToPrimaryMonitor = 1;
    private static readonly nint Bottom = 1;

    public string Kind => Raised ? "RaisedDesktop" : "WorkerW";

    public static DesktopLayer? Discover()
    {
        var progman = FindWindow("Progman", null);
        if (progman == 0 || GetWindowThreadProcessId(progman, out var shellProcess) == 0)
            return null;

        // Explorer uses this private message to ensure its wallpaper layer exists.
        _ = SendMessageTimeout(progman, CreateWallpaperWorker, 0xD, 1, 0x0002, 700, out _);
        if ((GetWindowLong(progman, ExtendedStyle) & NoRedirectionBitmap) != 0)
        {
            var icons = FindWindowEx(progman, 0, "SHELLDLL_DefView", null);
            var worker = icons == 0 ? 0 : FindWindowEx(progman, icons, "WorkerW", null);
            return BelongsToShell(icons, shellProcess) && BelongsToShell(worker, shellProcess)
                ? new DesktopLayer(progman, icons, worker, true)
                : null;
        }

        for (var top = GetTopWindow(0); top != 0; top = GetWindow(top, NextSibling))
        {
            var icons = FindWindowEx(top, 0, "SHELLDLL_DefView", null);
            if (!BelongsToShell(icons, shellProcess))
                continue;

            var worker = FindWindowEx(0, top, "WorkerW", null);
            if (BelongsToShell(worker, shellProcess))
                return new DesktopLayer(worker, icons, worker, false);
        }

        return null;
    }

    public nint CreateWindow(Rectangle displayBounds)
    {
        // Direct child creation avoids cross-process DPI resets from reparenting a live window.
        var styles = NoActivate | ToolWindow | (Raised ? LayeredWindow : 0);
        var window = CreateWindowEx(styles, "STATIC", "Stock Live Wallpaper Desktop Surface",
            ChildWindow | ClipSiblings | ClipChildren | DisableInput,
            0, 0, displayBounds.Width, displayBounds.Height, Parent, 0, 0, 0);
        if (window == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "创建桌面壁纸窗口失败。");

        try
        {
            if (Raised && !SetLayeredWindowAttributes(window, 0, 255, 2))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "设置桌面窗口的分层属性失败。");
            Place(window, displayBounds);
            return window;
        }
        catch
        {
            DestroyWindow(window);
            throw;
        }
    }

    public void Place(nint window, Rectangle displayBounds)
    {
        var origin = displayBounds.Location;
        if (!ScreenToClient(Parent, ref origin) ||
            !SetWindowPos(window, Raised ? Icons : Bottom, origin.X, origin.Y,
                displayBounds.Width, displayBounds.Height, NoActivateOnPosition) ||
            !IsValid(window))
            throw new InvalidOperationException("Explorer 桌面层级发生变化，未能安全定位壁纸。");
    }

    public bool IsValid(nint window) =>
        IsWindow(window) && IsWindow(Icons) && IsWindow(Worker) && GetParent(window) == Parent &&
        (Raised ? Follows(Icons, window) && Follows(window, Worker) : Follows(GetParent(Icons), Worker));

    public static Rectangle PrimaryDisplayBounds()
    {
        var monitor = MonitorFromPoint(Point.Empty, DefaultToPrimaryMonitor);
        var data = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref data))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法读取主显示器分辨率。");
        return Rectangle.FromLTRB(data.Monitor.Left, data.Monitor.Top, data.Monitor.Right, data.Monitor.Bottom);
    }

    public static nint CreatePreviewWindow(nint parent)
    {
        var window = CreateWindowEx(0, "STATIC", "Stock Live Wallpaper Preview Surface",
            ChildWindow | ClipSiblings | ClipChildren, 0, 0, 1, 1, parent, 0, 0, 0);
        if (window == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建预览窗口。");
        ResizePreview(window, parent);
        return window;
    }

    public static Rectangle ResizePreview(nint child, nint parent)
    {
        if (!GetClientRect(parent, out var rect))
            return Rectangle.Empty;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        SetWindowPos(child, 0, 0, 0, width, height, NoActivateOnPosition | PreserveZOrder);
        return new Rectangle(0, 0, width, height);
    }

    public static void SetVisible(nint window, bool visible) =>
        ShowWindow(window, visible ? 4 : 0); // SW_SHOWNOACTIVATE, SW_HIDE

    private static bool BelongsToShell(nint window, uint shellProcess) =>
        window != 0 && GetWindowThreadProcessId(window, out var process) != 0 && process == shellProcess;

    private static bool Follows(nint window, nint desired)
    {
        for (var next = GetWindow(window, NextSibling); next != 0; next = GetWindow(next, NextSibling))
        {
            if (next == desired)
                return true;
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, WorkArea; public uint Flags; }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? name);
    [DllImport("user32", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint handle, int index);
    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint process);
    [DllImport("user32")]
    private static extern nint SendMessageTimeout(nint handle, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [DllImport("user32")]
    private static extern nint GetWindow(nint handle, uint command);
    [DllImport("user32")]
    private static extern nint GetTopWindow(nint parent);
    [DllImport("user32")]
    private static extern nint GetParent(nint handle);
    [DllImport("user32")]
    private static extern bool IsWindow(nint handle);
    [DllImport("user32")]
    private static extern bool ScreenToClient(nint handle, ref Point point);
    [DllImport("user32", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint handle, uint key, byte alpha, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(uint exStyles, string className, string windowName, uint styles,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32")]
    internal static extern bool DestroyWindow(nint handle);
    [DllImport("user32")]
    private static extern bool ShowWindow(nint handle, int command);
    [DllImport("user32")]
    private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")]
    private static extern bool GetClientRect(nint handle, out NativeRect rect);
    [DllImport("user32")]
    private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
}
