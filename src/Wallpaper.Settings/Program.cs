using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Wallpaper.Settings;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var options = LaunchOptions.Read(args);
            var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(options.DataDirectory.ToUpperInvariant())))[..20];
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\StockLiveWallpaper.Open.{identity}");
            using var instance = new Mutex(true, $@"Local\StockLiveWallpaper.Instance.{identity}", out var first);
            if (!first)
            {
                signal.Set();
                return 0;
            }

            var app = new WallpaperApp(options) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var listener = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => app.Dispatcher.BeginInvoke(app.ShowSettings),
                null, Timeout.Infinite, executeOnlyOnce: false);
            try
            {
                return app.Run();
            }
            finally
            {
                listener.Unregister(null);
                instance.ReleaseMutex();
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "Stock Live Wallpaper", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}

internal sealed record LaunchOptions(string DataDirectory, bool Demo, bool Tray, string? ReportFile, int ReportSeconds, bool ExitAfterReport)
{
    public static LaunchOptions Read(string[] args)
    {
        string? Value(string key) => Array.IndexOf(args, key) is var index && index >= 0 && index + 1 < args.Length
            ? args[index + 1] : null;

        var directory = Value("--data-dir") ?? (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"))
            ? Path.Combine(AppContext.BaseDirectory, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StockLiveWallpaper"));
        var smokeReport = Value("--smoke-report");
        return new LaunchOptions(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), args.Contains("--demo"),
            args.Contains("--tray"), smokeReport ?? Value("--verify-report"),
            int.TryParse(Value("--report-seconds") ?? Value("--smoke-seconds"), out var seconds)
                ? Math.Clamp(seconds, 5, 600) : 18, smokeReport is not null);
    }
}

internal static class LocalAssets
{
    public static string FindOrExtract(string dataDirectory)
    {
        var local = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (File.Exists(Path.Combine(local, "index.html")))
            return local;

        using var archive = Assembly.GetExecutingAssembly().GetManifestResourceStream("Wallpaper.Settings.WebAssetArchive")
            ?? throw new FileNotFoundException("缺少壁纸渲染文件。请使用完整发行包，或先构建 Wallpaper.Web。");
        var key = Convert.ToHexString(SHA256.HashData(archive))[..16];
        archive.Position = 0;
        var directory = Path.Combine(dataDirectory, "web", key);
        if (File.Exists(Path.Combine(directory, "index.html")))
            return directory;

        var temporary = directory + "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temporary);
        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
            zip.ExtractToDirectory(temporary);
            if (!File.Exists(Path.Combine(temporary, "index.html")))
                throw new InvalidDataException("壁纸归档缺少 index.html。");
            Directory.Move(temporary, directory);
        }
        finally
        {
            if (Directory.Exists(temporary))
                Directory.Delete(temporary, recursive: true);
        }
        return directory;
    }
}

internal static class StartupRegistration
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "StockLiveWallpaper";

    public static bool IsEnabled()
    {
        using var registry = Registry.CurrentUser.OpenSubKey(Key);
        return registry?.GetValue(Name) is string value && value.Equals(Command(), StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        if (!enabled)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(Key, writable: true);
            if (existing?.GetValue(Name) is string value && value.Equals(Command(), StringComparison.OrdinalIgnoreCase))
                existing.DeleteValue(Name, throwOnMissingValue: false);
            return;
        }

        using var registry = Registry.CurrentUser.CreateSubKey(Key, writable: true);
        registry.SetValue(Name, Command());
    }

    private static string Command()
    {
        var executable = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("Could not determine the application executable path.");
        return $"\"{executable}\" --tray";
    }
}
