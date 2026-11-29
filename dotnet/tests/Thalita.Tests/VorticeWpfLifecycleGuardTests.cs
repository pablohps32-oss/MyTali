using Thalita.UI;
using Xunit;

namespace Thalita.Tests;

public sealed class VorticeWpfLifecycleGuardTests
{
    [Fact]
    public void DetachUnloadedCleanupRemovesOnlyTheMatchingPrivateHandler()
    {
        var surface = new FakeDrawingSurface();

        bool detached = VorticeWpfLifecycleGuard.DetachUnloadedCleanup(surface);
        surface.RaiseUnloaded();

        Assert.True(detached);
        Assert.Equal(0, surface.CleanupCount);
    }

    [Fact]
    public void DetachUnloadedCleanupReturnsFalseWhenExpectedHandlerIsMissing()
    {
        var surface = new SurfaceWithoutLibraryCleanup();

        Assert.False(VorticeWpfLifecycleGuard.DetachUnloadedCleanup(surface));
    }

    private sealed class FakeDrawingSurface
    {
        public event EventHandler? Unloaded;
        public int CleanupCount { get; private set; }

        public FakeDrawingSurface() => Unloaded += OnUnloaded;

        private void OnUnloaded(object? sender, EventArgs args) => CleanupCount++;

        public void RaiseUnloaded() => Unloaded?.Invoke(this, EventArgs.Empty);
    }

    private sealed class SurfaceWithoutLibraryCleanup
    {
        public event EventHandler? Unloaded;

        public void RaiseUnloaded() => Unloaded?.Invoke(this, EventArgs.Empty);
    }
}
