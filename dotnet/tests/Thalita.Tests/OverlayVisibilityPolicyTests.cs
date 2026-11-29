using Thalita.PerformanceLab;
using Xunit;

namespace Thalita.Tests;

public sealed class OverlayVisibilityPolicyTests
{
    [Fact]
    public void ShowsOnlyForEnabledForegroundNonMinimizedWindowWithUsefulBounds()
    {
        Assert.True(OverlayVisibilityPolicy.ShouldShow(true, true, false, true, 1920, 1080));
        Assert.False(OverlayVisibilityPolicy.ShouldShow(false, true, false, true, 1920, 1080));
        Assert.False(OverlayVisibilityPolicy.ShouldShow(true, false, false, true, 1920, 1080));
        Assert.False(OverlayVisibilityPolicy.ShouldShow(true, true, true, true, 1920, 1080));
        Assert.False(OverlayVisibilityPolicy.ShouldShow(true, true, false, false, 1920, 1080));
        Assert.False(OverlayVisibilityPolicy.ShouldShow(true, true, false, true, 400, 1080));
        Assert.False(OverlayVisibilityPolicy.ShouldShow(true, true, false, true, 1920, 100));
    }
}
