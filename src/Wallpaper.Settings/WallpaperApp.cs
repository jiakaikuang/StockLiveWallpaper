using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Serilog;
using Wallpaper.Core;
using Wallpaper.Providers.Gate;
using Wallpaper.Storage;
using Wallpaper.Windows;
using Forms = System.Windows.Forms;

namespace Wallpaper.Settings;

internal sealed class WallpaperApp(LaunchOptions options) : Application
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly LocalStorage _storage = new(options.DataDirectory);
    private readonly MarketState _market = new();
    private readonly Dictionary<long, long> _pendingFrames = [];
    private readonly List<double> _renderTimes = [];
    private readonly List<double> _receiptToRenderTimes = [];
    private readonly Dictionary<long, DateTimeOffset> _pendingReceipts = [];
    private readonly Dictionary<string, DateTimeOffset> _timedReceipts = [];
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private WallpaperHost? _host;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private SettingsWindow? _settingsWindow;
    private DispatcherTimer? _renderer;
    private DispatcherTimer? _visibilityTimer;
    private bool _checkingVisibility;
    private bool _detectionFailed;
    private RenderMode _mode;
    private readonly List<object> _transitions = [];
    private long _framesSent;
    private CancellationTokenSource? _providerCancellation;
    private Task _providerTask = Task.CompletedTask;
    private Task _cacheWrite = Task.CompletedTask;
    private MarketCache? _startupCache;
    private long _lastCacheCheck;
    private long _priceEvents;
    private long _freshPrices;
    private long _primaryPushesWithoutSession;
    private long _framesAcknowledged;
    private long _firstLiveSequence = long.MaxValue;
    private long _liveFramesAcknowledged;
    private bool _recording = options.ReportFile is not null;
    private readonly LiveFrameCheck _liveFrames = new();
    private string _connectionCode = "connecting";
    private string? _licenseDirectory;
    private bool _paused;
    private bool _closing;
    private bool _catalogReady;

    internal WallpaperSettings Settings { get; private set; } = new();
    internal Instrument[] Catalog => _market.GetCatalog();
    internal string ConnectionCode => _connectionCode;
    internal string DesktopStatus => _host?.HasRenderFailure == true ? "render-failed" : _paused ? "paused" :
        _mode == RenderMode.Paused ? "auto-paused" : _mode == RenderMode.Throttled ? "covered" :
        _host?.IsAttached == true ? "attached" : _host?.IsReady == true ? "preview" : "waiting";

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            Directory.CreateDirectory(options.DataDirectory);
            Directory.CreateDirectory(LogDirectory);
            Log.Logger = new LoggerConfiguration().MinimumLevel.Information().WriteTo.File(Path.Combine(LogDirectory, "wallpaper-.log"),
                rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 2_000_000, rollOnFileSizeLimit: true, retainedFileCountLimit: 7).CreateLogger();
            Log.Information("Stock Live Wallpaper {AppVersion} starting on Windows {OsVersion}",
                typeof(WallpaperApp).Assembly.GetName().Version, Environment.OSVersion.Version);
            try { Settings = _storage.ReadSettings().Normalize(); }
            catch (Exception error) { Log.Warning(error, "Settings could not be loaded. Defaults are active in this session."); }
            if (options.Demo)
                Settings = Settings with { Provider = "demo" };

            try { _startupCache = await Task.Run(() => _storage.ReadCache(Settings.Watchlist)); }
            catch (Exception error) { Log.Warning(error, "Market cache could not be loaded."); }

            var assetDirectory = LocalAssets.FindOrExtract(options.DataDirectory);
            _licenseDirectory = Path.Combine(assetDirectory, "licenses");
            _host = new WallpaperHost(assetDirectory, Path.Combine(options.DataDirectory, "webview2"));
            _host.Ready += () =>
            {
                SyncPolicy(force: true);
                PublishFrame(forceSnapshot: true);
            };
            _host.RenderPolicyChanged += () => SyncPolicy(force: false);
            _host.MessageReceived += AcknowledgeFrame;
            _host.StatusChanged += status =>
            {
                Log.Information("Desktop host {Status}", status);
                _settingsWindow?.SetStatus(DesktopStatus, _connectionCode);
                RefreshTray();
            };
            CreateTray();
            _renderer = new DispatcherTimer(RenderPolicy.Interval(_mode), DispatcherPriority.Background, RenderTick, Dispatcher);
            _visibilityTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(650), DispatcherPriority.Background, CheckVisibility, Dispatcher);
            SystemEvents.PowerModeChanged += PowerChanged;
            StartProvider(reset: true);
            var attached = await _host.AttachAsync();
            if (!attached && !_closing && !options.Tray)
                await _host.ShowPreviewAsync();

            if (!options.Tray && options.ReportFile is null && !_closing)
                ShowSettings();
            if (options.ReportFile is not null && !_closing)
                _ = CompleteSmokeAsync(options.ReportFile);
        }
        catch (Exception error)
        {
            Log.Error(error, "Startup failed.");
            if (options.ReportFile is not null)
            {
                WriteSmoke(options.ReportFile, error.Message);
                Shutdown(1);
            }
            else
            {
                MessageBox.Show(error.Message, "Stock Live Wallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }
    }

    internal void ShowSettings()
    {
        if (_closing || _tray is null)
            return;

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    internal async Task ShowPreviewAsync()
    {
        if (_host is null || _closing)
            return;

        await _host.ShowPreviewAsync();
    }

    internal void ApplySettings(WallpaperSettings settings)
    {
        settings = settings.Normalize();
        _storage.WriteSettings(settings);
        var restart = Settings.Provider != settings.Provider ||
            !Settings.Watchlist.ToHashSet(StringComparer.Ordinal).SetEquals(settings.Watchlist);
        Settings = settings;
        if (restart)
            StartProvider(reset: true);
        else
            _market.SetSettings(settings);
        RefreshTray();
    }

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.BeginInvoke(() => { if (!_closing) StartProvider(reset: false); });
    }

    private void StartProvider(bool reset)
    {
        var previousCancellation = _providerCancellation;
        previousCancellation?.Cancel();
        _providerCancellation = new CancellationTokenSource();
        var cancellation = _providerCancellation;
        var settings = Settings;
        // Always renew the state generation. A just-cancelled reader may have received one final frame.
        var generation = _market.Begin(settings, _startupCache);
        _startupCache = null;
        _catalogReady = false;
        IMarketDataProvider provider = settings.Provider == "demo" ? new MockMarketDataProvider() : new GateMarketDataProvider();
        var previous = _providerTask;
        _providerTask = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false);
                previousCancellation?.Dispose();
                cancellation.Token.ThrowIfCancellationRequested();
                await provider.RunAsync(settings.Watchlist, entry =>
                {
                    if (cancellation.IsCancellationRequested)
                        return;

                    _market.Apply(generation, entry);
                    if (entry is QuoteEvent { Quote.Price: > 0 } quote)
                    {
                        Interlocked.Increment(ref _priceEvents);
                        if (quote.Quote.Transport == "push")
                        {
                            Interlocked.Increment(ref _freshPrices);
                            if (quote.Quote.MarketTime is not null && quote.Quote.Session is null && quote.Quote.Symbol == Settings.PrimarySymbol)
                                Interlocked.Increment(ref _primaryPushesWithoutSession);
                        }
                    }
                }, cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                _market.Apply(generation, new ConnectionEvent("unavailable", "Market provider failed. Refresh to reconnect."));
                Log.Warning(error, "Provider {Provider} failed", provider.Name);
            }
        });
        // Dispose each source only after any operation that uses it has finished.
        if (reset)
            _settingsWindow?.RefreshCatalog(Catalog);
        Log.Information("Connecting provider {Provider}", provider.Name);
    }

    private async void CheckVisibility(object? sender, EventArgs e)
    {
        if (_checkingVisibility || _closing || _host is null) return;
        _checkingVisibility = true;
        DesktopCoverage coverage;
        try
        {
            coverage = await Task.Run(DesktopVisibility.Detect);
            _detectionFailed = false;
        }
        catch (Exception error)
        {
            if (!_detectionFailed) Log.Warning(error, "Desktop visibility unknown, allowing rendering.");
            _detectionFailed = true;
            coverage = DesktopCoverage.Visible;
        }
        finally { _checkingVisibility = false; }
        if (!_closing) _host?.ObserveCoverage(coverage);
    }

    private void SyncPolicy(bool force)
    {
        if (_closing || _host is null) return;
        var previous = _mode;
        _mode = _host.Mode;
        if (!force && previous == _mode) return;
        _market.SetRenderingSuspended(_mode == RenderMode.Paused);
        if (previous != _mode)
        {
            if (_renderer is not null) _renderer.Interval = RenderPolicy.Interval(_mode);
            _settingsWindow?.SetStatus(DesktopStatus, _connectionCode);
            Log.Information("Wallpaper rendering {Mode}", _mode);
            if (_recording && _transitions.Count < 512)
                _transitions.Add(new { utc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), mode = _mode.ToString(),
                    pushes = Interlocked.Read(ref _freshPrices), frames = _framesSent });
        }
        if (_mode == RenderMode.Paused) return;
        _host.PostJson(JsonSerializer.Serialize(new { type = "renderPolicy", covered = _mode == RenderMode.Throttled,
            diagnostics = _recording }, Json));
        if (!force && previous == RenderMode.Throttled)
            PublishFrame(forceSnapshot: false);
    }

    private void RenderTick(object? sender, EventArgs e)
    {
        var connection = _market.Connection;
        if (_connectionCode != connection.Code)
        {
            _connectionCode = connection.Code;
            Log.Information("Market connection {Code}: {Detail}", connection.Code, connection.Detail);
            _settingsWindow?.SetStatus(DesktopStatus, _connectionCode);
            RefreshTray();
        }
        UpdateCache();
        PublishFrame(forceSnapshot: false);
    }

    private void PublishFrame(bool forceSnapshot)
    {
        if (_closing || _mode == RenderMode.Paused || _host?.IsReady != true)
            return;

        var frame = _market.Drain(forceSnapshot);
        if (frame is null)
            return;

        var sequence = frame is BrowserSnapshot snapshot ? snapshot.Sequence : ((BrowserDelta)frame).Sequence;
        if (frame is BrowserSnapshot && (!_catalogReady || _settingsWindow is not null))
        {
            var catalog = Catalog;
            _catalogReady = catalog.Length != 0;
            _settingsWindow?.RefreshCatalog(catalog);
        }
        if (_recording)
        {
            _framesSent++;
            _liveFrames.Observe(frame, Settings.PrimarySymbol);
            if (_liveFrames.SourceQuotes > 0 && _firstLiveSequence == long.MaxValue)
                _firstLiveSequence = sequence;
            if (_pendingFrames.Count >= 256)
            {
                var oldest = _pendingFrames.Keys.First();
                _pendingFrames.Remove(oldest);
                _pendingReceipts.Remove(oldest);
            }
            _pendingFrames[sequence] = Stopwatch.GetTimestamp();
            var quotes = frame is BrowserDelta delta ? delta.Quotes : ((BrowserSnapshot)frame).Quotes;
            foreach (var quote in quotes)
            {
                if (quote.Transport == "cache" || _timedReceipts.GetValueOrDefault(quote.Symbol) == quote.ReceivedAt) continue;
                _timedReceipts[quote.Symbol] = quote.ReceivedAt;
                if (frame is BrowserDelta && (!_pendingReceipts.TryGetValue(sequence, out var earliest) || quote.ReceivedAt < earliest))
                    _pendingReceipts[sequence] = quote.ReceivedAt;
            }
        }
        _host.PostJson(JsonSerializer.Serialize(frame, Json));
    }

    private void AcknowledgeFrame(string json)
    {
        if (!_recording)
            return;

        try
        {
            using var message = JsonDocument.Parse(json);
            if (message.RootElement.GetProperty("type").GetString() != "rendered" ||
                !message.RootElement.GetProperty("sequence").TryGetInt64(out var sequence) || !_pendingFrames.Remove(sequence, out var sent))
                return;

            _framesAcknowledged++;
            if (sequence >= _firstLiveSequence) _liveFramesAcknowledged++;
            if (_renderTimes.Count < 4_000)
                _renderTimes.Add(Stopwatch.GetElapsedTime(sent).TotalMilliseconds);
            if (_pendingReceipts.Remove(sequence, out var receipt) && _receiptToRenderTimes.Count < 4_000)
                _receiptToRenderTimes.Add((DateTimeOffset.UtcNow - receipt).TotalMilliseconds);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException) { }
    }

    private void UpdateCache()
    {
        var now = _uptime.ElapsedMilliseconds;
        if (!_cacheWrite.IsCompleted || now - _lastCacheCheck < 3_000)
            return;

        _lastCacheCheck = now;
        if (_market.HasCacheChanges)
            _cacheWrite = Task.Run(FlushCache);
    }

    private void FlushCache()
    {
        var changes = _market.GetCacheChanges();
        if (changes is null)
            return;

        try
        {
            _storage.WriteCache(changes);
            _market.ConfirmCacheChanges(changes);
        }
        catch (Exception error)
        {
            Log.Warning(error, "Market cache write failed; changes remain pending.");
        }
    }

    private async Task FlushCacheOnExitAsync()
    {
        await _cacheWrite;
        if (_market.HasCacheChanges)
            await Task.Run(FlushCache);
    }

    private string LogDirectory => Path.Combine(options.DataDirectory, "logs");
    private string T(string zh, string en) => Settings.Language == "en-US" ? en : zh;

    private void CreateTray()
    {
        _trayIcon = Environment.ProcessPath is string path ? System.Drawing.Icon.ExtractAssociatedIcon(path) : null;
        _tray = new Forms.NotifyIcon
        {
            Text = "Stock Live Wallpaper",
            Icon = _trayIcon ?? System.Drawing.SystemIcons.Application,
            Visible = true
        };
        _tray.DoubleClick += (_, _) => ShowSettings();
        RefreshTray();
    }

    private void RefreshTray()
    {
        if (_tray is null)
            return;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("打开设置", "Settings"), null, (_, _) => ShowSettings());
        var switchTheme = menu.Items.Add(T("切换壁纸", "Wallpaper layout"));
        if (switchTheme is Forms.ToolStripMenuItem theme)
        {
            theme.DropDownItems.Add(T("专业终端", "Market terminal"), null, (_, _) => SetTheme("terminal"));
            theme.DropDownItems.Add(T("极简行情", "Minimal"), null, (_, _) => SetTheme("minimal"));
        }
        menu.Items.Add(T("预览壁纸", "Preview wallpaper"), null, async (_, _) => await ShowPreviewAsync());
        menu.Items.Add(T("刷新行情", "Reconnect feed"), null, (_, _) => StartProvider(reset: false));
        if (_host?.HasRenderFailure == true)
            menu.Items.Add(T("重新连接桌面", "Reconnect desktop"), null, async (_, _) => await RetryDesktopAsync());
        else
            menu.Items.Add(_paused ? T("恢复壁纸", "Resume wallpaper") : T("暂停壁纸", "Pause wallpaper"), null, (_, _) => TogglePaused());
        menu.Items.Add(T("开机启动", "Start at sign-in"), null, (_, _) => ChangeStartup());
        menu.Items.Add(T("行情状态", "Feed status") + $" · {ConnectionLabel()}").Enabled = false;
        menu.Items.Add(T("查看日志", "Open logs"), null, (_, _) => Process.Start(new ProcessStartInfo(LogDirectory) { UseShellExecute = true }));
        if (Directory.Exists(_licenseDirectory))
            menu.Items.Add(T("第三方许可证", "Third-party licenses"), null, (_, _) => Process.Start(new ProcessStartInfo(_licenseDirectory!) { UseShellExecute = true }));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(T("退出软件", "Quit"), null, async (_, _) => await CloseAsync(0));
        var previous = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = menu;
        previous?.Dispose();
    }

    private string ConnectionLabel() => _connectionCode switch
    {
        "connected" => T("已连接", "Connected"), "reconnecting" => T("重连中", "Reconnecting"),
        "offline" => T("网络断开", "Offline"), "unavailable" => T("不可用", "Unavailable"),
        "demo" => T("演示", "Demo"), _ => T("连接中", "Connecting")
    };

    private void SetTheme(string theme)
    {
        try { ApplySettings(Settings with { Theme = theme }); }
        catch (Exception error) { Log.Warning(error, "Wallpaper layout could not be saved."); }
    }

    private void ChangeStartup()
    {
        try
        {
            var enabled = !StartupRegistration.IsEnabled();
            StartupRegistration.Set(enabled);
            _tray?.ShowBalloonTip(1_500, "Stock Live Wallpaper", enabled ? T("已开启自动启动", "Start at sign-in enabled") :
                T("已关闭自动启动", "Start at sign-in disabled"), Forms.ToolTipIcon.Info);
        }
        catch (Exception error) { Log.Warning(error, "Start at sign-in could not be changed."); }
    }

    private void TogglePaused()
    {
        _paused = !_paused;
        _host?.SetPaused(_paused);
        _settingsWindow?.SetStatus(DesktopStatus, _connectionCode);
        RefreshTray();
    }

    private async Task RetryDesktopAsync()
    {
        if (_host is null || _closing)
            return;
        _paused = false;
        _host.SetPaused(false);
        await _host.AttachAsync();
    }

    private async Task CompleteSmokeAsync(string file)
    {
        await Task.Delay(TimeSpan.FromSeconds(options.ReportSeconds));
        if (_closing)
            return;

        var healthy = _host?.IsAttached == true && _host.IsReady && _framesAcknowledged > 0 &&
            (Settings.Provider == "demo" ? _market.Connection.Code == "demo" && Interlocked.Read(ref _priceEvents) > 0
            : _market.Connection.Code == "connected" && _liveFramesAcknowledged > 0 && _liveFrames.PriceAndChartDifferences == 0);
        try { WriteSmoke(file, healthy ? null : "Desktop readiness and live feed checks did not all pass."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            healthy = false;
            Log.Warning(error, "Verification report could not be saved.");
        }
        _recording = false;
        if (!options.ExitAfterReport) SyncPolicy(force: true);
        _pendingFrames.Clear();
        _pendingReceipts.Clear();
        _timedReceipts.Clear();
        _renderTimes.Clear();
        _receiptToRenderTimes.Clear();
        if (options.ExitAfterReport) await CloseAsync(healthy ? 0 : 1);
    }

    private void WriteSmoke(string file, string? error)
    {
        using var process = Process.GetCurrentProcess();
        var report = new
        {
            error, options.DataDirectory, settings = Settings.Provider, windows = Environment.OSVersion.Version.ToString(),
            attachment = _host?.AttachmentKind, desktopAttached = _host?.IsAttached, browserReady = _host?.IsReady,
            connection = _market.Connection, catalog = Catalog.Length, priceEvents = Interlocked.Read(ref _priceEvents),
            pushEvents = Interlocked.Read(ref _freshPrices),
            renderMode = _mode.ToString(), transitions = _transitions, framesSent = _framesSent,
            primaryPushesWithoutSession = Interlocked.Read(ref _primaryPushesWithoutSession), framesAcknowledged = _framesAcknowledged,
            liveFramesAcknowledged = _liveFramesAcknowledged,
            primary = _liveFrames, postToPaint = Stats(_renderTimes), receiptToPaint = Stats(_receiptToRenderTimes),
            elapsedSeconds = _uptime.Elapsed.TotalSeconds, appCpuSeconds = process.TotalProcessorTime.TotalSeconds,
            appWorkingSetBytes = process.WorkingSet64
        };
        File.WriteAllText(file, JsonSerializer.Serialize(report, new JsonSerializerOptions(Json) { WriteIndented = true }));
    }

    private static object Stats(List<double> times)
    {
        var sorted = times.Order().ToArray();
        return sorted.Length == 0 ? new { count = 0, medianMs = (double?)null, maxMs = (double?)null }
            : new { count = sorted.Length, medianMs = (double?)Math.Round(sorted[sorted.Length / 2], 2), maxMs = (double?)Math.Round(sorted[^1], 2) };
    }

    private async Task CloseAsync(int code)
    {
        if (_closing)
            return;
        _closing = true;
        _visibilityTimer?.Stop();
        _renderer?.Stop();
        _tray?.Dispose();
        _tray = null;
        _host?.Dispose();
        _host = null;
        _providerCancellation?.Cancel();
        _market.StopUpdates();
        await Task.WhenAny(_providerTask, Task.Delay(1_500));
        await Task.WhenAny(FlushCacheOnExitAsync(), Task.Delay(5_000));
        if (_market.HasCacheChanges)
            Log.Warning("Market cache could not confirm all pending changes before exit.");
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _visibilityTimer?.Stop();
        _renderer?.Stop();
        SystemEvents.PowerModeChanged -= PowerChanged;
        _providerCancellation?.Cancel();
        _host?.Dispose();
        _tray?.Dispose();
        _trayIcon?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
