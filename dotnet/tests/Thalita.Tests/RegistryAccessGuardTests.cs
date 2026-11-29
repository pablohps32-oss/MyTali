using System.Security;
using Thalita.WindowsIntegration;
using Xunit;

namespace Thalita.Tests;

public sealed class RegistryAccessGuardTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeniedDwordReadIsReportedAsUnavailable(bool securityException)
    {
        Exception exception = securityException
            ? new SecurityException("denied")
            : new UnauthorizedAccessException("denied");
        int? result = RegistryAccessGuard.ReadDword(() => throw exception);

        Assert.Null(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeniedStringReadIsReportedAsUnavailable(bool securityException)
    {
        Exception exception = securityException
            ? new SecurityException("denied")
            : new UnauthorizedAccessException("denied");
        string? result = RegistryAccessGuard.ReadString(() => throw exception);

        Assert.Null(result);
    }

    [Fact]
    public void SuccessfulReadsKeepTheirValues()
    {
        Assert.Equal(2, RegistryAccessGuard.ReadDword(() => 2));
        Assert.Equal("Windows 11", RegistryAccessGuard.ReadString(() => "Windows 11"));
    }

    [Fact]
    public void UnexpectedReadFailuresStillSurface()
    {
        Assert.Throws<InvalidOperationException>(() =>
            RegistryAccessGuard.ReadDword(() => throw new InvalidOperationException("unexpected")));
    }
}
