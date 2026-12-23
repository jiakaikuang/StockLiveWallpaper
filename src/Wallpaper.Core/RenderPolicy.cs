namespace Wallpaper.Core;

public enum RenderMode { Active, Throttled, Paused }

public sealed class RenderPolicy
{
    private DesktopCoverage _previous;
    public DesktopCoverage Coverage { get; private set; }

    // Debounce entry during window animations. Never delay showing the desktop again.
    public bool Observe(DesktopCoverage sample)
    {
        var before = Coverage;
        if (sample == _previous || sample <= Coverage)
            Coverage = sample;
        _previous = sample;
        return before != Coverage;
    }

    public RenderMode Resolve(bool manual, bool system, bool preview) =>
        manual || system || Coverage == DesktopCoverage.Fullscreen ? RenderMode.Paused :
        Coverage == DesktopCoverage.Covered && !preview ? RenderMode.Throttled : RenderMode.Active;

    public static TimeSpan Interval(RenderMode mode) => TimeSpan.FromMilliseconds(mode switch
    {
        RenderMode.Throttled => 2000,
        RenderMode.Paused => 1000, // connection status and asynchronous cache maintenance only
        _ => 200
    });
}
