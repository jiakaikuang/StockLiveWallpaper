using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Wallpaper.Core;
using Wallpaper.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--window", "covered" or "fullscreen", var duration])
            {
                int lifetime = Seconds(duration);
                using var deadline = new System.Threading.Timer(_ => Environment.Exit(3),
                    null, TimeSpan.FromSeconds(lifetime + 8), Timeout.InfiniteTimeSpan);
                using var window = new TestWindow(args[1] == "fullscreen", lifetime);
                Application.Run(window);
                return 0;
            }

            var seconds = args switch
            {
                [] => 12,
                ["--seconds", var text] => Seconds(text),
                _ => throw new ArgumentException("Usage: VisibilityProbe.exe [--seconds 12]")
            };

            var before = Observe("baseline", 2);
            if (before == DesktopCoverage.Fullscreen)
                throw new InvalidOperationException("An existing fullscreen window prevents an independent test.");

            var covered = Measure("covered", seconds);
            var fullscreen = Measure("fullscreen", seconds);
            var restored = Observe("restored", 5);
            return covered == DesktopCoverage.Covered && fullscreen == DesktopCoverage.Fullscreen &&
                   restored != DesktopCoverage.Fullscreen ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static int Seconds(string text) => int.TryParse(text, out int s) && s is >= 6 and <= 45
        ? s : throw new ArgumentException("Duration must be 6 to 45 seconds per test window.");

    private static DesktopCoverage Observe(string phase, int seconds)
    {
        var clock = Stopwatch.StartNew();
        var coverage = DesktopCoverage.Visible;
        for (int i = 0; i < seconds * 2; i++)
        {
            coverage = DesktopVisibility.Detect();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                utc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), phase, coverage = coverage.ToString()
            }));
            Thread.Sleep((int)Math.Max(0, (i + 1) * 500L - clock.ElapsedMilliseconds));
        }
        return coverage;
    }

    private static DesktopCoverage Measure(string phase, int seconds)
    {
        // A separate process is required because the detector ignores the wallpaper's own windows.
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--window");
        start.ArgumentList.Add(phase);
        start.ArgumentList.Add(seconds.ToString());
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot create test window.");
        try
        {
            var ready = child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            if (ready != "ready") throw new InvalidOperationException("Test window did not initialize.");
            var result = Observe(phase, seconds);
            if (!child.WaitForExit(4000) || child.ExitCode != 0)
                throw new InvalidOperationException("Test window did not exit normally.");
            return result;
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    private sealed class TestWindow : Form
    {
        private readonly bool _fullscreen;
        private readonly int _seconds;
        private readonly Stopwatch _clock = new();
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
        private readonly Label _message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };

        public TestWindow(bool fullscreen, int seconds)
        {
            _fullscreen = fullscreen;
            _seconds = seconds;
            Text = "Stock Live Wallpaper · 壁纸节能验证";
            FormBorderStyle = fullscreen ? FormBorderStyle.None : FormBorderStyle.Sizable;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            var monitor = Screen.PrimaryScreen ?? throw new InvalidOperationException("Primary screen not found.");
            Bounds = fullscreen ? monitor.Bounds : monitor.WorkingArea;
            BackColor = Color.White;
            ForeColor = Color.FromArgb(24, 25, 27);
            Font = new Font("Microsoft YaHei UI", 16);
            Controls.Add(_message);
            _timer.Tick += (_, _) => UpdateCountdown();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                if (!_fullscreen) cp.Style |= 0x01000000; // WS_MAXIMIZE at creation avoids activating a normal window.
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Stay behind the user's ordinary windows, without changing focus or moving any of them.
            if (!SetWindowPos(Handle, 1, 0, 0, 0, 0, 0x0013) || IsZoomed(Handle) == _fullscreen)
            {
                Console.Error.WriteLine($"Unexpected window state. Fullscreen={_fullscreen}, maximized={IsZoomed(Handle)}");
                Close();
                return;
            }
            _clock.Start();
            UpdateCountdown();
            _timer.Start();
            Console.WriteLine("ready");
        }

        private void UpdateCountdown()
        {
            var remaining = _seconds - (int)_clock.Elapsed.TotalSeconds;
            if (remaining <= 0) Close();
            else _message.Text = $"壁纸节能验证 · {(_fullscreen ? "全屏" : "窗口遮挡")} · {remaining} 秒后关闭";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }

        [DllImport("user32")]
        private static extern bool IsZoomed(nint window);
        [DllImport("user32")]
        private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    }
}
