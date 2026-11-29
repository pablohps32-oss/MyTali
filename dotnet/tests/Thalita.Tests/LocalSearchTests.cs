using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class LocalSearchTests
{
    [Theory]
    [InlineData("GPU", "Visão geral e hardware")]
    [InlineData("RTX", "Visão geral e hardware")]
    [InlineData("placa de vídeo", "Visão geral e hardware")]
    [InlineData("XMP", "Otimização e assistente")]
    [InlineData("ethernet", "Rede")]
    [InlineData("quarentena", "Limpeza e quarentena")]
    [InlineData("drivers", "Drivers")]
    [InlineData("restaurar", "Cópias e reversão")]
    [InlineData("VRR", "Monitores e VRR")]
    [InlineData("PresentMon", "Laboratório e medições")]
    public void SearchFindsExpectedDestination(string query, string expectedTitle)
    {
        Assert.Contains(LocalSearchService.Search(query), result => result.Title == expectedTitle);
    }

    [Fact]
    public void SearchIgnoresAccentsAndReturnsNoFakeMatch()
    {
        Assert.Contains(LocalSearchService.Search("diagnostico"), result => result.Title == "Diagnóstico e segurança");
        Assert.Empty(LocalSearchService.Search("xyzzy-no-result"));
        Assert.Empty(LocalSearchService.Search(" "));
    }
}
