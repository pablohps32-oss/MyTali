using Thalita.Core;
using Xunit;

namespace Thalita.Tests;

public sealed class UpdateScreenStateTests
{
    [Fact]
    public void SwitchingFromStableToBetaClearsTheOldResultAndPublishesTheNewResult()
    {
        var state = new UpdateScreenState("3.2.3-beta.3");
        Assert.True(state.BeginCheck("stable"));
        state.SetStatus("Nenhuma versão mais recente encontrada no canal estável.");
        state.EndCheck();
        Assert.True(state.TrySelectChannel("beta"));
        Assert.DoesNotContain("canal estável", state.SummaryText);
        Assert.Contains("Canal selecionado: beta", state.SummaryText);
        Assert.True(state.BeginCheck("beta"));
        state.SetStatus("Nenhuma versão mais recente encontrada no canal beta.");
        state.EndCheck();
        Assert.Contains(state.Status, state.SummaryText);
        Assert.DoesNotContain("estável", state.SummaryText);
    }

    [Fact]
    public void ResultChangesNotifyTheActualSummaryBinding()
    {
        var state = new UpdateScreenState("3.2.3-beta.3");
        var changed = new List<string?>();
        state.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        state.SetStatus("Consulta cancelada.");
        Assert.Contains(nameof(state.SummaryText), changed);
        Assert.Contains("Consulta cancelada.", state.SummaryText);
        Assert.Contains("3.2.3-beta.3", state.SummaryText);
    }

    [Fact]
    public void ARunningCheckPreventsChannelChangesAndASecondCheck()
    {
        var state = new UpdateScreenState("3.2.3-beta.3");
        Assert.True(state.BeginCheck("beta"));
        Assert.False(state.CanInteract);
        Assert.False(state.TrySelectChannel("stable"));
        Assert.False(state.BeginCheck("stable"));
        Assert.Equal("beta", state.Channel);
        state.SetStatus("Falha de conexão no canal beta.");
        state.EndCheck();
        Assert.True(state.CanInteract);
        Assert.True(state.TrySelectChannel("stable"));
        Assert.DoesNotContain("Falha de conexão", state.SummaryText);
    }

    [Fact]
    public void ReturningToTheSameChannelPreservesItsVisibleResult()
    {
        var state = new UpdateScreenState("3.2.3-beta.3");
        state.TrySelectChannel("beta");
        state.SetStatus("Resultado já verificado no canal beta.");
        state.TrySelectChannel("beta");
        Assert.Equal("Resultado já verificado no canal beta.", state.Status);
        Assert.Equal(1, state.ChannelIndex);
    }

    [Fact]
    public void FinishedAndFailedChecksRestoreTheBoundControls()
    {
        var state = new UpdateScreenState("3.2.3-beta.3");
        var changed = new List<string?>();
        state.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        state.BeginCheck("stable");
        Assert.Equal("Verificando atualizações...", state.CheckButtonText);
        state.SetStatus("Não foi possível concluir a consulta.");
        state.EndCheck();
        Assert.True(state.CanInteract);
        Assert.Contains(nameof(state.CanInteract), changed);
        Assert.Contains(nameof(state.CheckButtonText), changed);
        Assert.Equal("Verificar atualizações", state.CheckButtonText);
        Assert.Contains(state.Status, state.SummaryText);
    }
}
