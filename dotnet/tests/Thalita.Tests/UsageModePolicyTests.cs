using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class UsageModePolicyTests
{
    [Theory]
    [InlineData("Trabalho", "Essencial")]
    [InlineData("Competitivo", "Competitivo")]
    [InlineData("Restauração", "Essencial")]
    public void UserModesKeepLegacyBrokerProtocol(string mode, string expectedBrokerProfile)
    {
        Assert.Equal(expectedBrokerProfile, UsageModePolicy.ToLegacyBrokerProfile(UsageModePolicy.Parse(mode)));
    }

    [Fact]
    public void RestorationOnlyAllowsReversal()
    {
        UsageMode mode = UsageModePolicy.Parse("Restauração");
        Assert.True(UsageModePolicy.AllowsBrokerCommand(mode, isReversal: true));
        Assert.False(UsageModePolicy.AllowsBrokerCommand(mode, isReversal: false));
        Assert.True(UsageModePolicy.AllowsBrokerCommand(UsageModePolicy.Parse("Trabalho"), isReversal: false));
    }
}
