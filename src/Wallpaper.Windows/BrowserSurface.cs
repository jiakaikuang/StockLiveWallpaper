using System.Drawing;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Wallpaper.Windows;

internal sealed class BrowserSurface(nint handle, string assets) : IDisposable
{
    private const string VirtualHost = "wallpaper.stockwallpaper";
    private const string StartUrl = $"https://{VirtualHost}/index.html";
    private CoreWebView2Controller? _controller;
    private Rectangle _bounds;
    private bool _paused;
    private bool _renderFailed;
    private bool _disposed;

    public nint Handle { get; } = handle;
    public bool IsReady { get; private set; }
    public event Action<BrowserSurface>? Ready;
    public event Action<BrowserSurface, string>? MessageReceived;
    public event Action<BrowserSurface, string>? Failed;
    public event Action<BrowserSurface, string>? PageFailed;

    public async Task InitializeAsync(CoreWebView2Environment environment)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(BrowserSurface));
        var creation = environment.CreateCoreWebView2ControllerAsync(Handle);
        CoreWebView2Controller controller;
        try
        {
            controller = await creation.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException)
        {
            _ = CloseWhenCreatedAsync(creation);
            throw;
        }

        if (_disposed)
        {
            controller.Close();
            throw new ObjectDisposedException(nameof(BrowserSurface));
        }

        _controller = controller;
        controller.AllowExternalDrop = false;
        controller.DefaultBackgroundColor = Color.White;
        controller.Bounds = _bounds;
        controller.IsVisible = true;
        var web = controller.CoreWebView2;
        web.SetVirtualHostNameToFolderMapping(VirtualHost, assets, CoreWebView2HostResourceAccessKind.Deny);
        var settings = web.Settings;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsWebMessageEnabled = true;
        web.NavigationStarting += (_, args) => args.Cancel = !IsLocalPage(args.Uri);
        web.FrameNavigationStarting += (_, args) => args.Cancel = true;
        web.NewWindowRequested += (_, args) => args.Handled = true;
        web.DownloadStarting += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };
        web.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += (_, args) =>
        {
            if (!IsLocalOrigin(args.Request.Uri))
                args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
        };
        web.WebMessageReceived += (_, args) => Receive(args);
        web.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess)
                MarkPageFailed($"壁纸页面加载失败（{args.WebErrorStatus}）。");
        };
        web.ProcessFailed += (_, args) =>
        {
            if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                Failed?.Invoke(this, $"WebView2 渲染已中断（{args.ProcessFailedKind}）。");
        };
        web.Navigate(StartUrl);
    }

    public void Resize(Rectangle bounds)
    {
        _bounds = new Rectangle(0, 0, bounds.Width, bounds.Height);
        if (_controller is null || _disposed)
            return;
        _controller.Bounds = _bounds;
        _controller.NotifyParentWindowPositionChanged();
    }

    public void PostJson(string json)
    {
        if (_disposed || !IsReady || _paused || _controller is null)
            return;
        Send(json);
    }

    public async Task SetPausedAsync(bool paused)
    {
        _paused = paused;
        if (_disposed || !IsReady || _controller is not { } controller)
            return;

        try
        {
            var web = controller.CoreWebView2;
            if (!paused)
            {
                web.Resume();
                controller.IsVisible = true;
                DesktopLayer.SetVisible(Handle, true);
                Send("""{"type":"paused","paused":false}""");
                Ready?.Invoke(this);
                return;
            }

            Send("""{"type":"paused","paused":true}""");
            controller.IsVisible = false;
            DesktopLayer.SetVisible(Handle, false);
            await web.TrySuspendAsync();
            if (!_disposed && !_paused)
                web.Resume();
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // A disappearing Explorer or browser can close the controller during suspension.
        }
    }

    private void Send(string json)
    {
        try
        {
            if (_controller?.CoreWebView2 is { } web && IsLocalPage(web.Source))
                web.PostWebMessageAsJson(json);
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Failed?.Invoke(this, "WebView2 无法接收行情，正在恢复。");
        }
    }

    private void Receive(CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (_disposed || !IsLocalPage(args.Source))
            return;
        var json = args.WebMessageAsJson;
        if (json.Length > 4096)
            return;
        try
        {
            using var message = JsonDocument.Parse(json);
            var root = message.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
                return;
            switch (type.GetString())
            {
                case "ready" when !IsReady && !_renderFailed:
                    IsReady = true;
                    if (!_paused)
                        DesktopLayer.SetVisible(Handle, true);
                    Ready?.Invoke(this);
                    if (_paused)
                        _ = SetPausedAsync(true);
                    break;
                case "rendered" when IsReady:
                    MessageReceived?.Invoke(this, json);
                    break;
                case "render-failed" when !_renderFailed:
                    MarkPageFailed("壁纸页面渲染失败。");
                    break;
            }
        }
        catch (JsonException)
        {
            // The bridge only accepts its small set of object messages.
        }
    }

    private void MarkPageFailed(string message)
    {
        if (_disposed || _renderFailed)
            return;
        _renderFailed = true;
        IsReady = false;
        DesktopLayer.SetVisible(Handle, false);
        PageFailed?.Invoke(this, message);
    }

    private static bool IsLocalOrigin(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host == VirtualHost && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo);

    private static bool IsLocalPage(string? value) =>
        string.Equals(value, StartUrl, StringComparison.Ordinal);

    private static async Task CloseWhenCreatedAsync(Task<CoreWebView2Controller> creation)
    {
        try
        {
            (await creation).Close();
        }
        catch
        {
            // The native parent may already be gone.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        IsReady = false;
        try
        {
            _controller?.Close();
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // A closed browser is already released.
        }
        finally
        {
            _controller = null;
            DesktopLayer.DestroyWindow(Handle);
        }
    }
}
