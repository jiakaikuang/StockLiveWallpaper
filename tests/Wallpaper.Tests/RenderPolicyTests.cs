using Wallpaper.Core;

namespace Wallpaper.Tests;

public sealed class RenderPolicyTests
{
    [Fact]
    public void OneTransientFrameDoesNotPauseAndRecoveryNeverNeedsASecondSample()
    {
        var policy = new RenderPolicy();
        Assert.False(policy.Observe(DesktopCoverage.Fullscreen));
        Assert.False(policy.Observe(DesktopCoverage.Visible));
        Assert.False(policy.Observe(DesktopCoverage.Fullscreen));
        Assert.True(policy.Observe(DesktopCoverage.Fullscreen));
        Assert.Equal(RenderMode.Paused, policy.Resolve(false, false, false));
        Assert.True(policy.Observe(DesktopCoverage.Covered));
        Assert.Equal(RenderMode.Throttled, policy.Resolve(false, false, false));
        Assert.True(policy.Observe(DesktopCoverage.Visible));
        Assert.Equal(RenderMode.Active, policy.Resolve(false, false, false));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void LeavingFullscreenDoesNotOverrideOtherPauses(bool manual, bool system)
    {
        var policy = new RenderPolicy();
        policy.Observe(DesktopCoverage.Fullscreen);
        policy.Observe(DesktopCoverage.Fullscreen);
        policy.Observe(DesktopCoverage.Visible);
        Assert.Equal(RenderMode.Paused, policy.Resolve(manual, system, true));
    }

    [Fact]
    public void PreviewCanBypassThrottleButNotFullscreen()
    {
        var policy = new RenderPolicy();
        Assert.False(policy.Observe(DesktopCoverage.Covered));
        Assert.True(policy.Observe(DesktopCoverage.Covered));
        Assert.Equal(RenderMode.Active, policy.Resolve(false, false, true));
        Assert.Equal(TimeSpan.FromSeconds(2), RenderPolicy.Interval(policy.Resolve(false, false, false)));
        policy.Observe(DesktopCoverage.Fullscreen);
        policy.Observe(DesktopCoverage.Fullscreen);
        Assert.Equal(RenderMode.Paused, policy.Resolve(false, false, true));
    }
}
