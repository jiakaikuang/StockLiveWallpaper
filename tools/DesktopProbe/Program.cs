using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

internal static partial class Program
{
    private const string Ready = "ready";
    private const string Paint = "paint";
    private const uint InitialColor = 0x7D1FD5;
    private const uint UpdateColor = 0x75CB13;
    private const int Size = 112;
    private static int _exit = 1;

    [STAThread]
    private static int Main(string[] args)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var webData = args.Length == 0
            ? Path.Combine(Path.GetTempPath(), "StockLiveWallpaper-DesktopProbe")
            : Path.GetFullPath(args[0]);
        dispatcher.InvokeAsync(async () =>
        {
            try
            {
                _exit = await MeasureAsync(webData, args.Skip(1).Contains("--worker-child", StringComparer.Ordinal));
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
            }
            finally
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }
        });
        Dispatcher.Run();
        return _exit;
    }

    private static async Task<int> MeasureAsync(string webData, bool workerChild)
    {
        Console.WriteLine($"StartedUtc={DateTimeOffset.UtcNow:O}; OS={Environment.OSVersion.Version}; Session={Process.GetCurrentProcess().SessionId}");
        Console.WriteLine($"WebView2={CoreWebView2Environment.GetAvailableBrowserVersionString()}");
        var desktop = FindWindow("Progman", null);
        if (desktop == 0) throw new InvalidOperationException("Progman missing.");
        var beforeTaskbar = FindWindow("Shell_TrayWnd", null);
        var raised = (GetWindowLong(desktop, -20) & 0x00200000) != 0;
        SendMessageTimeout(desktop, 0x052C, 0xD, 1, 0x0002, 700, out _);
        nint icons = 0;
        nint worker = 0;
        if (raised)
        {
            icons = FindWindowEx(desktop, 0, "SHELLDLL_DefView", null);
            worker = FindWindowEx(desktop, icons, "WorkerW", null);
        }
        else
        {
            for (nint top = GetTopWindow(0); top != 0; top = GetWindow(top, 2))
            {
                icons = FindWindowEx(top, 0, "SHELLDLL_DefView", null);
                if (icons == 0) continue;
                worker = FindWindowEx(0, top, "WorkerW", null);
                break;
            }
        }

        if (icons == 0 || worker == 0) throw new InvalidOperationException($"Safe shell topology missing (icons=0x{icons:X}, WorkerW=0x{worker:X}).");
        var layered = raised && !workerChild;
        var parent = layered ? desktop : worker;
        Console.WriteLine($"Topology={(raised ? "RaisedDesktop" : "WorkerW")}; Progman=0x{desktop:X}; ShellView=0x{icons:X}; WorkerW=0x{worker:X}; Parent=0x{parent:X}");
        GetWindowRect(parent, out var rect);
        var candidate = FindOpenPoint(rect, desktop, worker, icons);
        var screenPoint = candidate ?? new Point(rect.Left + 16, rect.Top + 16);
        var center = new Point(screenPoint.X + Size / 2, screenPoint.Y + Size / 2);
        var hitBefore = WindowFromPoint(center);
        var pixelBefore = ReadPixel(center);
        var foreground = GetForegroundWindow();
        var foregroundPreserved = false;
        var hitsPreserved = false;
        var visualVerified = false;
        var wallpaperActivated = false;
        var handle = CreateWindowEx(
            0x08000000u | 0x00000080u | (layered ? 0x00080000u : 0u), "STATIC", "Stock Live Wallpaper desktop probe",
            0x40000000 | 0x04000000 | 0x08000000, 0, 0, Size, Size, parent, 0, 0, 0);
        if (handle == 0) throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");
        try
        {
            var position = screenPoint;
            if (!ScreenToClient(parent, ref position)) throw new InvalidOperationException("ScreenToClient failed.");
            if (layered && !SetLayeredWindowAttributes(handle, 0, 255, 2)) throw new InvalidOperationException($"Layered alpha setup failed: {Marshal.GetLastWin32Error()}");
            var positioned = SetWindowPos(handle, layered ? icons : 1, position.X, position.Y, Size, Size, 0x0010 | 0x0040);
            if (!positioned || GetParent(handle) != parent) throw new InvalidOperationException("Probe parent or Z order setup failed.");
            if (layered && (!Behind(icons, handle) || !Behind(handle, worker))) throw new InvalidOperationException("Unexpected raised desktop Z order.");
            wallpaperActivated |= HasForeground(handle);
            Console.WriteLine($"WallpaperHandle=0x{handle:X}; ActualParent=0x{GetParent(handle):X}; BehindIcons=True; ProbePoint={center.X},{center.Y}; UncoveredCandidate={candidate.HasValue}");

            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: webData).WaitAsync(TimeSpan.FromSeconds(20));
            var controller = await environment.CreateCoreWebView2ControllerAsync(handle).WaitAsync(TimeSpan.FromSeconds(20));
            try
            {
                controller.Bounds = new Rectangle(0, 0, Size, Size);
                controller.IsVisible = true;
                var web = controller.CoreWebView2;
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                web.WebMessageReceived += (_, args) =>
                {
                    var message = args.TryGetWebMessageAsString();
                    if (message == Ready) ready.TrySetResult();
                    if (message == Paint) painted.TrySetResult();
                };
                web.NavigateToString("""
                    <!doctype html><meta charset="utf-8">
                    <style>html,body { width:100%; height:100%; margin:0; background:rgb(213,31,125); }</style>
                    <script>
                    chrome.webview.addEventListener('message', () => {
                      document.body.style.background = 'rgb(19,203,117)';
                      requestAnimationFrame(() => requestAnimationFrame(() => chrome.webview.postMessage('paint')));
                    });
                    requestAnimationFrame(() => requestAnimationFrame(() => chrome.webview.postMessage('ready')));
                    </script>
                    """);
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
                wallpaperActivated |= HasForeground(handle);
                var first = await WaitForPixel(center, InitialColor);
                var update = Stopwatch.StartNew();
                web.PostWebMessageAsString("color");
                await painted.Task.WaitAsync(TimeSpan.FromSeconds(12));
                var browserAckMs = update.Elapsed.TotalMilliseconds;
                var second = await WaitForPixel(center, UpdateColor);
                var screenChangeMs = update.Elapsed.TotalMilliseconds;
                visualVerified = first == InitialColor && second == UpdateColor;
                var foregroundAfter = GetForegroundWindow();
                foregroundPreserved = foregroundAfter == foreground;
                wallpaperActivated |= HasForeground(handle);
                var hitDuring = WindowFromPoint(center);
                hitsPreserved = hitDuring == hitBefore && GetAncestor(hitDuring, 2) != handle;
                Console.WriteLine($"JsReady=True; JsPaint=True; BrowserAckMs={browserAckMs:F1}; ScreenChangeMs={(second == UpdateColor ? screenChangeMs : double.NaN):F1}; PixelBefore=0x{pixelBefore:X6}; FirstPixel=0x{first:X6}; SecondPixel=0x{second:X6}; RenderedOnDesktop={visualVerified}");
                Console.WriteLine($"ForegroundPreserved={foregroundPreserved}; ForegroundBefore={ClassName(foreground)}; ForegroundAfter={ClassName(foregroundAfter)}; WallpaperActivated={wallpaperActivated}; ExistingHitTargetPreserved={hitsPreserved}; HitBefore={ClassName(hitBefore)}; HitDuring={ClassName(hitDuring)}");
            }
            finally
            {
                controller.Close();
            }
        }
        finally
        {
            DestroyWindow(handle);
        }

        await Task.Delay(350);
        var remains = IsWindow(handle);
        var taskbarPreserved = FindWindow("Shell_TrayWnd", null) == beforeTaskbar && beforeTaskbar != 0;
        var pixelAfter = ReadPixel(center);
        Console.WriteLine($"ProbeWindowRemains={remains}; TaskbarHandlePreserved={taskbarPreserved}; PixelAfter=0x{pixelAfter:X6}; RestoredPixel={pixelAfter == pixelBefore}");
        return !remains && taskbarPreserved && !wallpaperActivated && hitsPreserved && visualVerified ? 0 : 2;
    }

    private static bool HasForeground(nint window)
    {
        var foreground = GetForegroundWindow();
        return foreground == window || IsChild(window, foreground);
    }

    private static Point? FindOpenPoint(Rect rect, nint progman, nint worker, nint icons)
    {
        var xSteps = Enumerable.Range(0, Math.Max(0, (rect.Right - rect.Left - Size - 20) / 132))
            .OrderBy(index => Math.Abs(index - 4));
        var ySteps = Enumerable.Range(0, Math.Max(0, (rect.Bottom - rect.Top - Size - 70) / 132))
            .OrderBy(index => Math.Abs(index - 2));
        foreach (var yStep in ySteps)
        foreach (var xStep in xSteps)
        {
            var x = rect.Left + 20 + xStep * 132;
            var y = rect.Top + 20 + yStep * 132;
            var hit = WindowFromPoint(new Point(x + Size / 2, y + Size / 2));
            var root = GetAncestor(hit, 2);
            if (root == progman || root == worker || root == GetAncestor(icons, 2))
                return new Point(x, y);
        }

        return null;
    }

    private static async Task<uint> WaitForPixel(Point point, uint target)
    {
        uint pixel = 0;
        for (var attempt = 0; attempt < 18; attempt++)
        {
            pixel = ReadPixel(point);
            if (pixel == target) return pixel;
            await Task.Delay(60);
        }

        return pixel;
    }

    private static uint ReadPixel(Point point)
    {
        var dc = GetDC(0);
        var buffer = CreateCompatibleDC(dc);
        var bitmap = CreateCompatibleBitmap(dc, 1, 1);
        var previous = SelectObject(buffer, bitmap);
        try
        {
            return BitBlt(buffer, 0, 0, 1, 1, dc, point.X, point.Y, 0x40CC0020)
                ? GetPixel(buffer, 0, 0)
                : uint.MaxValue;
        }
        finally
        {
            SelectObject(buffer, previous);
            DeleteObject(bitmap);
            DeleteDC(buffer);
            ReleaseDC(0, dc);
        }
    }

    private static bool Behind(nint first, nint desired)
    {
        for (var next = GetWindow(first, 2); next != 0; next = GetWindow(next, 2))
        {
            if (next == desired) return true;
        }

        return false;
    }

    private static string ClassName(nint window)
    {
        var name = new StringBuilder(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint handle, StringBuilder name, int count);
    [DllImport("user32", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint handle, int index);
    [DllImport("user32")]
    private static extern nint SendMessageTimeout(nint handle, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [DllImport("user32")]
    private static extern nint GetWindow(nint handle, uint command);
    [DllImport("user32")]
    private static extern nint GetTopWindow(nint parent);
    [DllImport("user32")]
    private static extern nint GetParent(nint handle);
    [DllImport("user32")]
    private static extern nint GetAncestor(nint handle, uint flags);
    [DllImport("user32")]
    private static extern nint WindowFromPoint(Point point);
    [DllImport("user32")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32")]
    private static extern bool IsChild(nint parent, nint candidate);
    [DllImport("user32")]
    private static extern bool GetWindowRect(nint handle, out Rect rect);
    [DllImport("user32")]
    private static extern bool ScreenToClient(nint handle, ref Point point);
    [DllImport("user32", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint handle, uint key, byte alpha, uint flags);
    [DllImport("user32")]
    private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")]
    private static extern bool IsWindow(nint handle);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(
        uint extendedStyles, string className, string windowName, uint styles,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32")]
    private static extern bool DestroyWindow(nint handle);
    [DllImport("user32")]
    private static extern nint GetDC(nint handle);
    [DllImport("user32")]
    private static extern int ReleaseDC(nint handle, nint dc);
    [DllImport("gdi32")]
    private static extern uint GetPixel(nint dc, int x, int y);
    [DllImport("gdi32")]
    private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")]
    private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32")]
    private static extern nint SelectObject(nint dc, nint gdiObject);
    [DllImport("gdi32")]
    private static extern bool DeleteObject(nint handle);
    [DllImport("gdi32")]
    private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")]
    private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint rop);
}
