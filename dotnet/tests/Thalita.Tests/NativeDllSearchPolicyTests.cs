using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class NativeDllSearchPolicyTests
{
    [Fact]
    public void ApplyRequestsOnlyDefaultDllSearchDirectories()
    {
        uint received = 0;

        bool applied = NativeDllSearchPolicy.TryApply(flags =>
        {
            received = flags;
            return true;
        }, out uint requested);

        Assert.True(applied);
        Assert.Equal(0x00001000u, requested);
        Assert.Equal(requested, received);
    }

    [Fact]
    public void ApplyPropagatesNativeFailureInsteadOfSilentlyContinuing()
    {
        bool applied = NativeDllSearchPolicy.TryApply(_ => false, out uint requested);

        Assert.False(applied);
        Assert.Equal(NativeDllSearchPolicy.LoadLibrarySearchDefaultDirs, requested);
    }
}
