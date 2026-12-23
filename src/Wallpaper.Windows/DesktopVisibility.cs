using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Wallpaper.Core;

namespace Wallpaper.Windows;

/// <summary>Reads window geometry only, without activating windows or querying their contents.</summary>
public static class DesktopVisibility
{
    private const int Style = -16, ExtendedStyle = -20;
    private const uint Caption = 0x00C00000, Child = 0x40000000;
    private const uint Transparent = 0x20, ToolWindow = 0x80, Layered = 0x80000;
    private const uint ColorKey = 1, Alpha = 2;
    private const int ExtendedFrameBounds = 9, Cloaked = 14;

    public static DesktopCoverage Detect()
    {
        var monitor = MonitorFromPoint(Point.Empty, 1); // MONITOR_DEFAULTTOPRIMARY
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return DesktopCoverage.Visible;

        var screen = info.Monitor.ToRectangle();
        var area = new DesktopOcclusion(screen, info.Work.ToRectangle());
        var name = new StringBuilder(256);
        // A fullscreen video need not own the keyboard focus (e.g. work on another monitor).
        var completed = EnumWindows((window, unused) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window) ||
                GetWindowThreadProcessId(window, out var pid) == 0 || pid == Environment.ProcessId)
                return true;

            var style = GetWindowLong(window, Style);
            var extended = GetWindowLong(window, ExtendedStyle);
            if (style == 0 || (style & Child) != 0 || (extended & (Transparent | ToolWindow)) != 0)
                return true;

            // Per-pixel alpha cannot be inferred from the bounding box. Ignore unknown opacity.
            if ((extended & Layered) != 0 &&
                (!GetLayeredWindowAttributes(window, out _, out var opacity, out var flags) ||
                 (flags & ColorKey) != 0 || (flags & Alpha) == 0 || opacity != 255))
                return true;

            if (DwmGetWindowAttribute(window, Cloaked, out int cloaked, sizeof(int)) != 0 || cloaked != 0 ||
                DwmGetWindowAttribute(window, ExtendedFrameBounds, out Bounds frame, Marshal.SizeOf<Bounds>()) != 0)
                return true;
            var bounds = frame.ToRectangle();
            if (!screen.IntersectsWith(bounds)) return true;

            if (GetClassName(window, name, name.Capacity) == 0 ||
                name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
                    "Windows.UI.Composition.DesktopWindowContentBridge" or "SysShadow" or "#32768")
                return true;

            // The per-monitor-aware desktop process uses the same physical coordinates as DWM.
            var client = Rectangle.Empty;
            if (bounds.Width >= screen.Width - 2 && bounds.Height >= screen.Height - 2 &&
                GetClientRect(window, out var rect))
            {
                var start = new Point(rect.Left, rect.Top);
                var end = new Point(rect.Right, rect.Bottom);
                if (ClientToScreen(window, ref start) && ClientToScreen(window, ref end))
                    client = Rectangle.FromLTRB(Math.Min(start.X, end.X), start.Y, Math.Max(start.X, end.X), end.Y);
            }

            area.Include(bounds, client, (style & Caption) == Caption && IsZoomed(window));
            return area.Coverage != DesktopCoverage.Fullscreen;
        }, 0);

        return completed || area.Coverage == DesktopCoverage.Fullscreen ? area.Coverage : DesktopCoverage.Visible;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Bounds Monitor, Work;
        public uint Flags;
    }

    private delegate bool EnumWindow(nint window, nint parameter);

    [DllImport("user32")]
    private static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32")]
    private static extern bool EnumWindows(EnumWindow callback, nint parameter);
    [DllImport("user32")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32")]
    private static extern bool IsIconic(nint window);
    [DllImport("user32")]
    private static extern bool IsZoomed(nint window);
    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32", EntryPoint = "GetWindowLongW")]
    private static extern uint GetWindowLong(nint window, int index);
    [DllImport("user32")]
    private static extern bool GetLayeredWindowAttributes(nint window, out uint key, out byte alpha, out uint flags);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder buffer, int length);
    [DllImport("user32")]
    private static extern bool GetClientRect(nint window, out Bounds rect);
    [DllImport("user32")]
    private static extern bool ClientToScreen(nint window, ref Point point);
    [DllImport("dwmapi")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("dwmapi")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out Bounds value, int size);
}
