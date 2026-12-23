using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Wallpaper.Windows;

internal static class Program
{
    private static int _exit = 1;
    private static int _ready;
    private static readonly Dictionary<int, long> Acks = new();

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (args.FirstOrDefault() == "--hidden-webview")
                {
                    if (args.Length != 3)
                        throw new ArgumentException("Usage: RendererProbe --hidden-webview <built-site> <scratch-root>");
                    await TestHiddenWebViewAsync(Path.GetFullPath(args[1]), NewWorkingDirectory(args[2]));
                }
                else
                {
                    var workingDirectory = NewWorkingDirectory(args.Length == 0 ? Path.GetTempPath() : args[0]);
                    await TestAsync(workingDirectory);
                    await TestMissingScriptAsync(workingDirectory);
                    await TestPreviewFailureAsync(workingDirectory);
                }
                _exit = 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
            }
            finally
            {
                app.Shutdown();
            }
        });
        app.Run();
        return _exit;
    }

    private static string NewWorkingDirectory(string root) =>
        Path.Combine(Path.GetFullPath(root), $"stock-wallpaper-renderer-probe-{Environment.ProcessId}");

    private static async Task TestHiddenWebViewAsync(string assetDirectory, string dataDirectory)
    {
        Require(File.Exists(Path.Combine(assetDirectory, "index.html")), "built dashboard is available");
        var hiddenParent = CreateWindowEx(0x08000080, "STATIC", "Hidden WebView2 Startup Probe",
            0x80000000, 0, 0, 1000, 600, 0, 0, 0, 0);
        Require(hiddenParent != 0 && !IsWindowVisible(hiddenParent), "hidden test parent");
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDirectory);
            using var surface = new BrowserSurface(DesktopLayer.CreatePreviewWindow(hiddenParent), assetDirectory);
            surface.Resize(new Rectangle(0, 0, 1000, 600));
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            surface.Ready += _ => ready.TrySetResult();
            surface.PageFailed += (_, reason) => ready.TrySetException(new InvalidOperationException(reason));
            surface.Failed += (_, reason) => ready.TrySetException(new InvalidOperationException(reason));
            await surface.InitializeAsync(environment);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Require(!IsWindowVisible(hiddenParent) && !IsWindowVisible(surface.Handle), "readiness arrived without an on-screen window");
            Console.WriteLine("BuiltDashboardCommittedWhileHidden=True; ExplorerUntouched=True");
        }
        finally
        {
            DestroyWindow(hiddenParent);
        }
    }

    private static async Task TestAsync(string directory)
    {
        var assets = Path.Combine(directory, "wwwroot");
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(assets, "index.html"), """
            <!doctype html><meta charset="utf-8"><body style="margin:0;background:#091725"><script src="fixture.js"></script>
            """);
        File.WriteAllText(Path.Combine(assets, "fixture.js"), """
            chrome.webview.addEventListener('message', ({data}) => {
                if (data.type === 'fail') {
                    document.body.textContent = 'Fixture render failure';
                    chrome.webview.postMessage({type:'render-failed'});
                    return;
                }
                if (data.type !== 'fixture') return;
                document.body.style.background = data.sequence % 2 ? '#b42153' : '#16aa6e';
                requestAnimationFrame(() => requestAnimationFrame(() => chrome.webview.postMessage({
                    type: 'rendered', sequence: data.sequence
                })));
            });
            // The real page commits without requestAnimationFrame while its native window is hidden.
            setTimeout(() => {
                document.body.textContent = 'Dashboard committed while hidden';
                queueMicrotask(() => chrome.webview.postMessage({type:'ready'}));
            }, 800);
            """);
        var taskbar = FindWindow("Shell_TrayWnd", null);
        nint surface;
        nint replacement;
        nint retried;
        nint pausedReplacement;
        using (var host = new WallpaperHost(assets, Path.Combine(directory, "browser-data")))
        {
            host.StatusChanged += status => Console.WriteLine($"Status={status}");
            host.Ready += () => _ready++;
            host.MessageReceived += json =>
            {
                using var doc = JsonDocument.Parse(json);
                var sequence = doc.RootElement.GetProperty("sequence").GetInt32();
                Acks[sequence] = Stopwatch.GetTimestamp();
            };
            Require(await host.AttachAsync(), "AttachAsync");
            surface = GetSurface();
            Require(surface != 0 && !IsWindowVisible(surface) && !host.IsAttached, "desktop remains hidden during navigation");
            await Until(() => host.IsAttached && host.IsReady && IsWindowVisible(surface), "trusted ready reveals desktop");
            Console.WriteLine("HiddenBeforeReady=True; RevealAfterCommit=True");
            Console.WriteLine($"Kind={host.AttachmentKind}; Surface=0x{surface:X}; Ready={_ready}");
            await Update(host, 1);

            host.SetPaused(true);
            await Until(() => !IsWindowVisible(surface), "suspend visibility");
            host.PostJson("""{"type":"fixture","sequence":2}""");
            await Task.Delay(180);
            Require(!Acks.ContainsKey(2), "paused bridge");
            Console.WriteLine("PausedNoMessage=True; SurfaceHidden=True");

            host.SetPaused(false);
            await Until(() => IsWindowVisible(surface) && _ready == 2, "resume visibility and snapshot");
            Require(GetSurface() == surface, "resume reuses surface");
            await Update(host, 3);

            Require(DestroyWindow(surface), "local fixture destroys own surface");
            await Until(() => _ready >= 3 && host.IsAttached && host.IsReady && GetSurface() != surface, "automatic surface recovery");
            replacement = GetSurface();
            Require(taskbar != 0 && FindWindow("Shell_TrayWnd", null) == taskbar, "taskbar handle unchanged");
            Console.WriteLine($"OwnSurfaceRecovery=True; Recreated=0x{replacement:X}; TaskbarPreserved=True");
            await Update(host, 4);

            host.PostJson("""{"type":"fail"}""");
            await Until(() => host.HasRenderFailure && !host.IsAttached && !IsWindow(replacement), "render failure detaches wallpaper");
            await Task.Delay(TimeSpan.FromSeconds(4.2));
            Require(host.HasRenderFailure && GetSurface() == 0, "deterministic failure stays detached");
            Console.WriteLine("RenderFailureDetached=True; AutomaticRenderRetrySuppressed=True");
            Require(await host.AttachAsync() && !host.HasRenderFailure, "manual retry clears render failure");
            await Until(() => host.IsAttached && host.IsReady, "manual retry ready");
            retried = GetSurface();
            await Update(host, 5);

            host.SetPaused(true);
            Require(DestroyWindow(retried), "fixture destroys paused surface");
            await Until(() => host.IsAttached && host.IsReady && GetSurface() != retried, "paused surface replacement ready");
            pausedReplacement = GetSurface();
            Require(pausedReplacement != 0 && !IsWindowVisible(pausedReplacement), "ready does not reveal while paused");
            host.SetPaused(false);
            await Until(() => IsWindowVisible(pausedReplacement), "resume reveals ready replacement");
            await Update(host, 6);
            Console.WriteLine("PausedAcrossReplacement=True; ReadyOnlyRevealedOnResume=True");
        }

        Require(!IsWindow(surface) && !IsWindow(replacement) && !IsWindow(retried) &&
            !IsWindow(pausedReplacement) && GetSurface() == 0, "clean disposal");
        Console.WriteLine("DisposedNativeSurfaces=True");
    }

    private static async Task TestMissingScriptAsync(string directory)
    {
        var assets = Path.Combine(directory, "broken-wwwroot");
        Directory.CreateDirectory(assets);
        File.WriteAllText(Path.Combine(assets, "index.html"), """
            <!doctype html><meta charset="utf-8"><body style="background:#000"><script src="missing.js"></script>
            """);
        using var host = new WallpaperHost(assets, Path.Combine(directory, "browser-data"));
        Require(await host.AttachAsync(), "missing-script navigation starts");
        var surface = GetSurface();
        Require(surface != 0 && !IsWindowVisible(surface) && !host.IsAttached, "missing-script surface starts hidden");
        var timer = Stopwatch.StartNew();
        while (!host.HasRenderFailure && timer.Elapsed < TimeSpan.FromSeconds(21))
        {
            Require(!IsWindowVisible(surface) && !host.IsAttached, "missing-script surface never revealed");
            await Task.Delay(50);
        }
        Require(host.HasRenderFailure && !IsWindow(surface) && !host.IsAttached, "missing-script startup times out and releases the surface");
        await Task.Delay(TimeSpan.FromSeconds(2.2));
        Require(GetSurface() == 0 && host.HasRenderFailure, "missing-script startup does not retry automatically");
        Console.WriteLine($"MissingScriptHiddenUntilTimeout=True; TimedOutInSeconds={timer.Elapsed.TotalSeconds:F1}; AutomaticRetrySuppressed=True");
    }

    private static async Task TestPreviewFailureAsync(string directory)
    {
        using var host = new WallpaperHost(Path.Combine(directory, "missing-wwwroot"), Path.Combine(directory, "browser-data"));
        await host.ShowPreviewAsync("en-US");
        var preview = Application.Current.Windows.OfType<Window>().Single(window => window.Title.EndsWith(" · Preview", StringComparison.Ordinal));
        Require(preview.IsVisible && preview.Content is TextBlock label &&
            label.Text.Contains("The wallpaper preview did not load.", StringComparison.Ordinal), "preview shows a native startup error");
        Require(!host.IsAttached && !host.IsReady, "failed preview is not reported as ready");
        preview.Close();
        Console.WriteLine("PreviewStartupErrorVisible=True");
    }

    private static async Task Update(WallpaperHost host, int sequence)
    {
        var start = Stopwatch.GetTimestamp();
        host.PostJson(JsonSerializer.Serialize(new { type = "fixture", sequence }));
        await Until(() => Acks.ContainsKey(sequence), $"visual update {sequence}");
        var delay = Stopwatch.GetElapsedTime(start, Acks[sequence]).TotalMilliseconds;
        Require(delay <= 1000, "local update under 1 second");
        Console.WriteLine($"Sequence={sequence}; JSAfterTwoFramesMs={delay:F1}");
    }

    private static async Task Until(Func<bool> predicate, string operation)
    {
        var end = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!predicate() && DateTimeOffset.UtcNow < end)
            await Task.Delay(25);
        Require(predicate(), operation);
    }

    private static void Require(bool pass, string operation)
    {
        if (!pass)
            throw new InvalidOperationException($"{operation} failed");
    }

    private static nint GetSurface()
    {
        var raised = FindOwnedSurface(FindWindow("Progman", null));
        if (raised != 0)
            return raised;
        for (nint worker = 0; (worker = FindWindowEx(0, worker, "WorkerW", null)) != 0;)
        {
            var classic = FindOwnedSurface(worker);
            if (classic != 0)
                return classic;
        }
        return 0;
    }

    private static nint FindOwnedSurface(nint parent)
    {
        if (parent == 0)
            return 0;
        for (nint next = 0; (next = FindWindowEx(parent, next, "STATIC", "Stock Live Wallpaper Desktop Surface")) != 0;)
        {
            _ = GetWindowThreadProcessId(next, out var pid);
            if (pid == Environment.ProcessId)
                return next;
        }
        return 0;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string type, string? name);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string type, string? name);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint handle, out int processId);
    [DllImport("user32")] private static extern bool IsWindow(nint handle);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32")] private static extern bool DestroyWindow(nint handle);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(
        uint extendedStyle, string className, string title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint module, nint parameters);
}
