using System.Drawing;
using Wallpaper.Core;

namespace Wallpaper.Tests;

public sealed class DesktopOcclusionTests
{
    private static readonly Rectangle Monitor = new(0, 0, 3840, 2160);
    private static readonly Rectangle Work = new(0, 0, 3840, 2080);

    [Fact]
    public void FullscreenWindowBehindForegroundPopupStillPauses()
    {
        var area = new DesktopOcclusion(Monitor, Work);
        area.Include(Work, Work, true);
        Assert.Equal(DesktopCoverage.Covered, area.Coverage);
        area.Include(Monitor, Monitor, false);
        Assert.Equal(DesktopCoverage.Fullscreen, area.Coverage);
    }

    [Fact]
    public void CaptionedMaximizedWindowDoesNotPauseEvenWithoutTaskbar()
    {
        var area = new DesktopOcclusion(Monitor, Monitor);
        area.Include(Rectangle.Inflate(Monitor, 8, 8), Monitor, true);
        Assert.Equal(DesktopCoverage.Covered, area.Coverage);
    }

    [Fact]
    public void FrameAloneCannotTriggerFullscreen()
    {
        var area = new DesktopOcclusion(Monitor, Work);
        area.Include(Monitor, Rectangle.Empty, false);
        area.Include(Monitor, Work, false);
        Assert.Equal(DesktopCoverage.Covered, area.Coverage);
    }

    [Fact]
    public void OverlappingWindowsCountOnlyOnce()
    {
        var area = new DesktopOcclusion(Monitor, Work);
        var left = new Rectangle(-1920, 0, 4100, 2080);
        var right = new Rectangle(1900, 0, 1940, 2080);
        area.Include(left, left, false);
        area.Include(left, left, false);
        Assert.Equal(DesktopCoverage.Visible, area.Coverage);
        area.Include(right, right, false);
        Assert.Equal(DesktopCoverage.Covered, area.Coverage);
    }

    [Fact]
    public void OtherScreensAndEmptyWindowsLeaveTheDesktopVisible()
    {
        var area = new DesktopOcclusion(Monitor, Work);
        var secondary = new Rectangle(-3840, 0, 3840, 2160);
        area.Include(secondary, secondary, false);
        area.Include(Rectangle.Empty, Rectangle.Empty, false);
        Assert.Equal(DesktopCoverage.Visible, area.Coverage);
    }

    [Theory]
    [InlineData(94, DesktopCoverage.Visible)]
    [InlineData(95, DesktopCoverage.Covered)]
    public void CoverageUsesWorkingAreaExcludingLeftTaskbar(int percent, DesktopCoverage expected)
    {
        var area = new DesktopOcclusion(new Rectangle(-1024, 0, 1024, 768), new Rectangle(-1000, 0, 1000, 768));
        var window = new Rectangle(-1000, 0, percent * 10, 768);
        area.Include(window, window, false);
        Assert.Equal(expected, area.Coverage);
    }

    [Theory]
    [InlineData(1, DesktopCoverage.Fullscreen)]
    [InlineData(2, DesktopCoverage.Covered)]
    public void FullscreenToleranceIsOnePhysicalPixelPerEdge(int inset, DesktopCoverage expected)
    {
        var area = new DesktopOcclusion(Monitor, Work);
        var video = Rectangle.Inflate(Monitor, -inset, -inset);
        area.Include(video, video, false);
        Assert.Equal(expected, area.Coverage);
    }

    [Fact]
    public void ComposedCoverageAgreesWithPixelCounting()
    {
        var random = new Random(16);
        var monitor = new Rectangle(0, 0, 60, 40);
        for (int trial = 0; trial < 25; trial++)
        {
            var area = new DesktopOcclusion(monitor, monitor);
            var pixels = new HashSet<Point>();
            for (int i = 0; i < 25; i++)
            {
                var box = new Rectangle(random.Next(-15, 50), random.Next(-15, 35), random.Next(3, 45), random.Next(3, 35));
                area.Include(box, box, false);
                var clip = Rectangle.Intersect(box, monitor);
                for (int y = clip.Top; y < clip.Bottom; y++)
                    for (int x = clip.Left; x < clip.Right; x++) pixels.Add(new Point(x, y));
                Assert.Equal(pixels.Count >= 2280 ? DesktopCoverage.Covered : DesktopCoverage.Visible, area.Coverage);
            }
        }
    }
}
