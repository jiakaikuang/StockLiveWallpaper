using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Wallpaper.Core;
using RenderMode = Wallpaper.Core.RenderMode;

namespace Wallpaper.Windows;

public sealed class WallpaperHost : IDisposable
{
    private const int MaxFailedStarts = 4;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StableRun = TimeSpan.FromSeconds(30);
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _healthCheck;
    private readonly string _assetDirectory;
    private readonly string _webDataDirectory;
    private BrowserSurface? _desktop;
    private DesktopLayer? _layer;
    private Rectangle _displayBounds;
    private BrowserSurface? _preview;
    private Window? _previewWindow;
    private Task<CoreWebView2Environment>? _environment;
    private Task<bool>? _attachAttempt;
    private DateTimeOffset _recoveryAt;
    private long _desktopStartedAt;
    private long _previewStartedAt;
    private long _desktopReadyAt;
    private int _failedAttempts;
    private bool _wantDesktop;
    private bool _userPaused;
    private bool _sessionLocked;
    private bool _powerSuspended;
    private bool _effectivePause;
    private readonly RenderPolicy _policy = new();
    private bool _disposed;

    public WallpaperHost(string assetDirectory, string webDataDirectory)
    {
        _assetDirectory = Path.GetFullPath(assetDirectory);
        _webDataDirectory = Path.GetFullPath(webDataDirectory);
        _healthCheck = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _healthCheck.Tick += CheckDesktop;
        SystemEvents.SessionSwitch += SessionSwitch;
        SystemEvents.PowerModeChanged += PowerChanged;
    }

    public event Action? Ready;
    public event Action? RenderPolicyChanged;
    public RenderMode Mode => _policy.Resolve(_userPaused, SystemPaused,
        _preview?.IsReady == true && _previewWindow?.WindowState != WindowState.Minimized);

    public void ObserveCoverage(DesktopCoverage coverage)
    {
        _dispatcher.VerifyAccess();
        if (!_disposed && _policy.Observe(coverage))
            ApplyPauseState();
    }
    public event Action<string>? StatusChanged;
    public event Action<string>? MessageReceived;

    public bool IsAttached => _desktop is { IsReady: true } && HasValidDesktopWindow;
    public bool IsReady => IsAttached || _preview?.IsReady == true;
    private bool HasValidDesktopWindow => _desktop is not null && _layer?.IsValid(_desktop.Handle) == true;
    private bool SystemPaused => _sessionLocked || _powerSuspended;
    public bool HasRenderFailure { get; private set; }
    public string AttachmentKind => IsAttached ? _layer!.Kind : "None";
    public string Status { get; private set; } = "桌面壁纸尚未启动。";

    public Task<bool> AttachAsync()
    {
        _dispatcher.VerifyAccess();
        if (_disposed)
            return Task.FromResult(false);

        HasRenderFailure = false;
        _failedAttempts = 0;
        _wantDesktop = true;
        UpdateHealthCheck();
        return StartDesktopAsync();
    }

    private Task<bool> StartDesktopAsync()
    {
        if (_attachAttempt is { IsCompleted: false })
            return _attachAttempt;
        if (HasValidDesktopWindow)
            return Task.FromResult(true);

        return _attachAttempt = AttachCoreAsync();
    }

    public async Task ShowPreviewAsync(string language = "zh-CN")
    {
        _dispatcher.VerifyAccess();
        if (_disposed)
            return;
        if (_previewWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            if (_preview is null)
                await StartPreviewAsync(existing);
            return;
        }

        var window = new Window
        {
            Title = language == "en-US" ? "Stock Live Wallpaper · Preview" : "Stock Live Wallpaper · 预览",
            Language = XmlLanguage.GetLanguage(language == "en-US" ? "en-US" : "zh-CN"),
            Width = 1120,
            Height = 680,
            MinWidth = 480,
            MinHeight = 330,
            Background = System.Windows.Media.Brushes.White,
            Content = new TextBlock
            {
                MaxWidth = 530,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
                FontSize = 16,
                Foreground = System.Windows.Media.Brushes.Black
            },
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        _previewWindow = window;
        window.Closed += (_, _) => ReleasePreview(window);
        window.StateChanged += (_, _) => RenderPolicyChanged?.Invoke();
        window.SizeChanged += (_, _) =>
        {
            if (_previewWindow == window && _preview is { } surface)
                SizePreview(surface, window);
        };
        SetPreviewMessage(window, "正在启动预览…", "Starting preview…");
        window.Show();
        await StartPreviewAsync(window);
    }

    private async Task StartPreviewAsync(Window window)
    {
        SetPreviewMessage(window, "正在启动预览…", "Starting preview…");
        BrowserSurface? surface = null;
        try
        {
            var parent = new WindowInteropHelper(window).Handle;
            surface = AddSurface(DesktopLayer.CreatePreviewWindow(parent));
            _preview = surface;
            _previewStartedAt = 0;
            UpdateHealthCheck();
            SizePreview(surface, window);
            await surface.SetPausedAsync(_effectivePause);
            var environment = await GetEnvironmentAsync();
            if (_preview != surface)
                return;
            await surface.InitializeAsync(environment);
            if (_preview == surface)
                _previewStartedAt = Stopwatch.GetTimestamp();
        }
        catch (Exception error)
        {
            if (_previewWindow == window && _preview == surface)
                ShowPreviewFailure(window, error.Message);
        }
    }

    private static void SizePreview(BrowserSurface surface, Window window) =>
        surface.Resize(DesktopLayer.ResizePreview(surface.Handle, new WindowInteropHelper(window).Handle));

    private static void SetPreviewMessage(Window window, string chinese, string english)
    {
        if (window.Content is TextBlock message)
            message.Text = string.Equals(window.Language.IetfLanguageTag, "en-US", StringComparison.OrdinalIgnoreCase)
                ? english : chinese;
    }

    public void PostJson(string json)
    {
        _dispatcher.VerifyAccess();
        _desktop?.PostJson(json);
        _preview?.PostJson(json);
    }

    public void SetPaused(bool paused)
    {
        _dispatcher.VerifyAccess();
        _userPaused = paused;
        ApplyPauseState();
    }

    private async Task<bool> AttachCoreAsync()
    {
        ReleaseDesktop();
        SetStatus("正在连接 Explorer 桌面层…");
        BrowserSurface? surface = null;
        try
        {
            var layer = DesktopLayer.Discover();
            if (layer is null)
            {
                _recoveryAt = DateTimeOffset.UtcNow.AddSeconds(4);
                SetStatus("正在等待 Explorer 桌面层。");
                return false;
            }
            var environment = await GetEnvironmentAsync();
            if (_disposed)
                return false;
            var bounds = DesktopLayer.PrimaryDisplayBounds();
            surface = AddSurface(layer.CreateWindow(bounds));
            _desktop = surface;
            _layer = layer;
            _displayBounds = bounds;
            await surface.SetPausedAsync(_effectivePause);
            surface.Resize(bounds);
            if (_disposed || _desktop != surface)
                return false;
            await surface.InitializeAsync(environment);
            if (_disposed || _desktop != surface)
                return false;
            _desktopStartedAt = Stopwatch.GetTimestamp();
            if (!surface.IsReady)
                SetStatus("正在加载壁纸看板…");
            return true;
        }
        catch (Exception error)
        {
            if (!_disposed && (surface is null || _desktop == surface))
                DesktopUnavailable($"桌面嵌入失败，可打开预览。{error.Message}");
            return false;
        }
    }

    private BrowserSurface AddSurface(nint handle)
    {
        var surface = new BrowserSurface(handle, _assetDirectory);
        surface.Ready += rendered =>
        {
            if (_desktop == rendered && _layer is { } layer)
            {
                if (_desktopReadyAt == 0)
                    _desktopReadyAt = Stopwatch.GetTimestamp();
                SetStatus(layer.Raised ? "已嵌入 Windows 分层桌面。" : "已嵌入 WorkerW 桌面。");
            }
            else if (_preview == rendered)
                UpdateHealthCheck();
            else
                return;
            Ready?.Invoke();
        };
        surface.MessageReceived += (sender, json) =>
        {
            if (sender == _desktop || (_desktop is null && sender == _preview))
                MessageReceived?.Invoke(json);
        };
        surface.Failed += (sender, message) => RunOnDispatcher(() =>
        {
            if (_desktop == sender)
                DesktopUnavailable(message);
            else if (_preview == sender && _previewWindow is { } window)
                ShowPreviewFailure(window, message);
        });
        surface.PageFailed += (sender, message) => RunOnDispatcher(() =>
        {
            if (_desktop == sender)
                StopDesktop(message);
            else if (_preview == sender && _previewWindow is { } window)
                ShowPreviewFailure(window, message);
        });
        return surface;
    }

    private async Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (!File.Exists(Path.Combine(_assetDirectory, "index.html")))
            throw new FileNotFoundException("缺少壁纸页面。请检查 wwwroot 是否完整。");
        Directory.CreateDirectory(_webDataDirectory);
        _environment ??= CoreWebView2Environment.CreateAsync(userDataFolder: _webDataDirectory);
        try
        {
            return await _environment.WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch
        {
            _environment = null;
            throw;
        }
    }

    private async void CheckDesktop(object? sender, EventArgs args)
    {
        if (_disposed || SystemPaused)
            return;

        if (!_effectivePause && _preview is { IsReady: false } && _previewWindow is { } preview && StartupExpired(_previewStartedAt))
            ShowPreviewFailure(preview, "页面没有在规定时间内完成加载。");

        if (!_wantDesktop || _attachAttempt is { IsCompleted: false })
            return;

        if (_desktop is { } surface && _layer is { } layer)
        {
            if (!layer.IsValid(surface.Handle))
            {
                ReleaseDesktop();
                _recoveryAt = DateTimeOffset.UtcNow;
                SetStatus("Explorer 桌面层已更换，正在恢复壁纸…");
            }
            else if (!surface.IsReady && !_effectivePause && StartupExpired(_desktopStartedAt))
            {
                StopDesktop("壁纸页面启动超时。");
            }
            else
            {
                CheckDisplayBounds(layer, surface);
            }
        }

        if (_wantDesktop && _desktop is null && DateTimeOffset.UtcNow >= _recoveryAt)
            await StartDesktopAsync();
    }

    private void CheckDisplayBounds(DesktopLayer layer, BrowserSurface surface)
    {
        try
        {
            var bounds = DesktopLayer.PrimaryDisplayBounds();
            if (bounds == _displayBounds)
                return;
            layer.Place(surface.Handle, bounds);
            surface.Resize(bounds);
            _displayBounds = bounds;
        }
        catch (Exception error)
        {
            DesktopUnavailable($"显示器布局已更换，正在恢复壁纸。{error.Message}");
        }
    }

    private void DesktopUnavailable(string message)
    {
        if (_desktopReadyAt != 0 && Stopwatch.GetElapsedTime(_desktopReadyAt) >= StableRun)
            _failedAttempts = 0;
        _failedAttempts++;
        if (_failedAttempts >= MaxFailedStarts)
        {
            StopDesktop($"壁纸连续无法启动。{message}");
            return;
        }

        ReleaseDesktop();
        _recoveryAt = DateTimeOffset.UtcNow.AddSeconds(1 << _failedAttempts);
        SetStatus(message);
    }

    private void StopDesktop(string message)
    {
        HasRenderFailure = true;
        _wantDesktop = false;
        ReleaseDesktop();
        UpdateHealthCheck();
        SetStatus($"{message}已恢复系统壁纸，可重新连接桌面或打开预览。");
    }

    private static bool StartupExpired(long startedAt) =>
        startedAt != 0 && Stopwatch.GetElapsedTime(startedAt) >= StartupTimeout;

    private void UpdateHealthCheck()
    {
        if (!_disposed && (_wantDesktop || _preview is { IsReady: false }))
            _healthCheck.Start();
        else
            _healthCheck.Stop();
    }

    private void ShowPreviewFailure(Window window, string message)
    {
        ReleasePreviewSurface();
        SetPreviewMessage(window,
            $"无法显示壁纸预览。{Environment.NewLine}{message}{Environment.NewLine}可从设置或系统托盘再次打开预览以重试。",
            $"The wallpaper preview did not load.{Environment.NewLine}Open Preview again from Settings or the tray to retry.");
    }

    private void SessionSwitch(object sender, SessionSwitchEventArgs args) => RunOnDispatcher(() =>
    {
        if (args.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock))
            return;
        _sessionLocked = args.Reason == SessionSwitchReason.SessionLock;
        ApplyPauseState();
    });

    private void PowerChanged(object sender, PowerModeChangedEventArgs args) => RunOnDispatcher(() =>
    {
        if (args.Mode is not (PowerModes.Suspend or PowerModes.Resume))
            return;
        _powerSuspended = args.Mode == PowerModes.Suspend;
        if (!_powerSuspended)
            _recoveryAt = DateTimeOffset.UtcNow;
        ApplyPauseState();
    });

    private void ResetPreviewDeadline()
    {
        if (_previewStartedAt != 0)
            _previewStartedAt = Stopwatch.GetTimestamp();
    }

    private void ApplyPauseState()
    {
        var paused = Mode == RenderMode.Paused;
        if (_effectivePause == paused)
        {
            RenderPolicyChanged?.Invoke();
            return;
        }
        _effectivePause = paused;
        if (!paused)
            ResetPreviewDeadline();
        if (_desktop is { } surface)
        {
            if (!paused && !surface.IsReady && _desktopStartedAt != 0)
                _desktopStartedAt = Stopwatch.GetTimestamp();
            _ = surface.SetPausedAsync(paused);
        }
        if (_preview is { } preview)
            _ = preview.SetPausedAsync(paused);
        RenderPolicyChanged?.Invoke();
    }

    private void RunOnDispatcher(Action callback) => _dispatcher.BeginInvoke(() =>
    {
        if (!_disposed)
            callback();
    });

    private void SetStatus(string status)
    {
        if (Status == status)
            return;
        Status = status;
        StatusChanged?.Invoke(status);
    }

    private void ReleaseDesktop()
    {
        var surface = _desktop;
        _desktop = null;
        _layer = null;
        _desktopStartedAt = 0;
        _desktopReadyAt = 0;
        surface?.Dispose();
    }

    private void ReleasePreview(Window window)
    {
        if (_previewWindow != window)
            return;
        _previewWindow = null;
        ReleasePreviewSurface();
    }

    private void ReleasePreviewSurface()
    {
        var surface = _preview;
        _preview = null;
        _previewStartedAt = 0;
        surface?.Dispose();
        UpdateHealthCheck();
        if (!_disposed) RenderPolicyChanged?.Invoke();
    }

    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        if (_disposed)
            return;
        _disposed = true;
        _healthCheck.Stop();
        _healthCheck.Tick -= CheckDesktop;
        SystemEvents.SessionSwitch -= SessionSwitch;
        SystemEvents.PowerModeChanged -= PowerChanged;
        ReleaseDesktop();
        if (_previewWindow is { } preview)
        {
            ReleasePreview(preview);
            preview.Close();
        }
    }
}
