using System.ComponentModel;

namespace Thalita.Core;

/// <summary>Observable state shared by the update controls and their visible result.</summary>
public sealed class UpdateScreenState(string installedVersion) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Channel { get; private set; } = "stable";
    public int ChannelIndex => Channel == "beta" ? 1 : 0;
    public string ChannelLabel => Channel == "beta" ? "beta" : "estável";
    public bool IsChecking { get; private set; }
    public bool CanInteract => !IsChecking;
    public string CheckButtonText => IsChecking ? "Verificando atualizações..." : "Verificar atualizações";
    public string Status { get; private set; } = "Nenhuma consulta realizada nesta sessão.";
    public string SummaryText => $"Versão instalada: {installedVersion}. Canal selecionado: {ChannelLabel}.\n{Status}\nAs consultas usam o GitHub e não enviam hardware, histórico ou arquivos pessoais.";

    public bool TrySelectChannel(string channel)
    {
        if (channel is not ("stable" or "beta")) throw new ArgumentException("Invalid update channel", nameof(channel));
        if (IsChecking) return false;
        if (Channel == channel) return true;
        Channel = channel;
        Status = $"Canal {ChannelLabel} selecionado. Faça uma consulta para verificar este canal.";
        Changed();
        return true;
    }

    public bool BeginCheck(string channel)
    {
        if (!TrySelectChannel(channel)) return false;
        IsChecking = true;
        Status = $"Consultando o canal {ChannelLabel}...";
        Changed();
        return true;
    }

    public void SetStatus(string status)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        Status = status;
        Changed();
    }

    public void EndCheck()
    {
        IsChecking = false;
        Changed();
    }

    private void Changed()
    {
        foreach (string property in new[] { nameof(Channel), nameof(ChannelIndex), nameof(ChannelLabel), nameof(Status), nameof(SummaryText), nameof(IsChecking), nameof(CanInteract), nameof(CheckButtonText) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }
}
