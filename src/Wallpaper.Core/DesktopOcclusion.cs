using System.Drawing;

namespace Wallpaper.Core;

public enum DesktopCoverage { Visible, Covered, Fullscreen }

/// <summary>Classifies one monitor using opaque top-level windows in physical screen coordinates.</summary>
public sealed class DesktopOcclusion
{
    private readonly Rectangle _monitor;
    private readonly long _workArea;
    private readonly List<Rectangle> _uncovered = [];
    private long _remainingArea;

    public DesktopOcclusion(Rectangle monitor, Rectangle workArea)
    {
        _monitor = monitor;
        var work = Rectangle.Intersect(monitor, workArea);
        if (work.Width <= 0 || work.Height <= 0) return;
        _uncovered.Add(work);
        _remainingArea = _workArea = (long)work.Width * work.Height;
    }

    public DesktopCoverage Coverage { get; private set; }

    public void Include(Rectangle frame, Rectangle client, bool maximizedWithCaption)
    {
        if (_workArea == 0 || Coverage == DesktopCoverage.Fullscreen) return;
        // A maximized app can reach the monitor edges when the taskbar auto-hides.
        // Likewise its resize border can extend outside the monitor.
        if (!maximizedWithCaption && FillsMonitor(frame) && FillsMonitor(client))
        {
            Coverage = DesktopCoverage.Fullscreen;
            return;
        }

        if (Coverage == DesktopCoverage.Covered) return;
        // Subtract from the remaining pieces, so overlapping windows never count twice.
        for (var i = _uncovered.Count - 1; i >= 0; i--)
        {
            var r = _uncovered[i];
            var hit = Rectangle.Intersect(r, frame);
            if (hit.Width <= 0 || hit.Height <= 0) continue;
            _remainingArea -= (long)hit.Width * hit.Height;
            if (_remainingArea <= _workArea / 20) // At least 95% of the usable desktop.
            {
                Coverage = DesktopCoverage.Covered;
                return;
            }

            _uncovered.RemoveAt(i);
            Add(r.Left, r.Top, r.Right, hit.Top);
            Add(r.Left, hit.Bottom, r.Right, r.Bottom);
            Add(r.Left, hit.Top, hit.Left, hit.Bottom);
            Add(hit.Right, hit.Top, r.Right, hit.Bottom);
            // Bound work on unusually fragmented desktops. Leave the wallpaper active.
            if (_uncovered.Count > 256)
            {
                _uncovered.Clear();
                return;
            }
        }
    }

    private bool FillsMonitor(Rectangle r) =>
        r.Width > 0 && r.Height > 0 &&
        r.Left <= _monitor.Left + 1 && r.Top <= _monitor.Top + 1 &&
        r.Right >= _monitor.Right - 1 && r.Bottom >= _monitor.Bottom - 1;

    private void Add(int left, int top, int right, int bottom)
    {
        if (left < right && top < bottom)
            _uncovered.Add(Rectangle.FromLTRB(left, top, right, bottom));
    }
}
