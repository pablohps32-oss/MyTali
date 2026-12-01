using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Thalita.Core;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

public partial class MainWindow
{
    private bool _updateChecking;
    private string _updateStatus = "Nenhuma consulta realizada nesta sessão.";
    private static string ReleaseVersionText => BrokerExecutableTrustVerifier.GetAssemblyMetadata(typeof(MainWindow).Assembly, "MyTali.ReleaseVersion") is { Length: > 0 } value
        ? value : typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    private static string UpdateReceiptPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita", "pending-update.json");

    private void RenderUpdateSection()
    {
        UpdatePreferences preferences = UpdatePreferencesStore.Load();
        AddSectionCard("Atualizações do My Tali", $"Versão instalada: {ReleaseVersionText}. {_updateStatus}\nAs consultas usam o GitHub e não enviam hardware, histórico ou arquivos pessoais.");
        var options = new StackPanel { Margin = new Thickness(0, 8, 0, 12) };
        var channel = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        channel.Items.Add("Estável — versões aprovadas");
        channel.Items.Add("Beta — participar dos testes");
        channel.SelectedIndex = preferences.Channel == "beta" ? 1 : 0;
        channel.SelectionChanged += (_, _) => SaveUpdatePreferences(UpdatePreferencesStore.Load() with { Channel = channel.SelectedIndex == 1 ? "beta" : "stable", LastCheckUtc = null });
        options.Children.Add(channel);
        var automatic = new CheckBox { Content = "Verificar automaticamente, no máximo uma vez por dia", IsChecked = preferences.CheckAutomatically };
        automatic.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        automatic.ToolTip = "Opcional. O GitHub recebe a conexão e pode ver o IP. A instalação sempre depende de sua decisão.";
        automatic.Checked += (_, _) => SaveUpdatePreferences(UpdatePreferencesStore.Load() with { CheckAutomatically = true });
        automatic.Unchecked += (_, _) => SaveUpdatePreferences(UpdatePreferencesStore.Load() with { CheckAutomatically = false });
        options.Children.Add(automatic);
        WorkspacePanel.Children.Add(options);
        AddSectionCardWithButton("Procurar uma nova versão", "A consulta manual pode ser feita a qualquer momento. Uma falha na internet não altera o aplicativo instalado.",
            "Verificar atualizações", CheckForUpdatesAsync);
        AddSectionCardWithButton("Ajuda e relatos de teste", "Confira a versão publicada, as instruções e as limitações. O pacote de suporte é exportado localmente; revise os dados antes de anexar um relato.",
            "Abrir downloads e instruções", () => { OpenOfficialPage(new Uri("https://github.com/pablohps32-oss/MyTali/releases")); return Task.CompletedTask; });
    }

    private void SaveUpdatePreferences(UpdatePreferences preferences)
    {
        try { UpdatePreferencesStore.Save(preferences); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog("[Atualização] Não foi possível salvar a preferência local."); }
    }

    private async Task CheckForUpdatesAsync() => await CheckGitHubUpdatesAsync(false);
    private async Task InitializeUpdatesAsync()
    {
        try
        {
            if (File.Exists(UpdateReceiptPath))
            {
                if (new FileInfo(UpdateReceiptPath).Length > 2048) throw new InvalidDataException();
                string? expected = JsonSerializer.Deserialize<string>(File.ReadAllText(UpdateReceiptPath));
                bool confirmed = ReleaseVersion.TryParse(expected, out var target) && ReleaseVersion.TryParse(ReleaseVersionText, out var installed) && installed.CompareTo(target) >= 0;
                _updateStatus = confirmed ? $"Versão {ReleaseVersionText} confirmada após a atualização." : "A atualização anterior não foi confirmada. Confira os downloads antes de tentar novamente.";
                File.Delete(UpdateReceiptPath);
                AppendLog("[Atualização] " + _updateStatus);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { AppendLog("[Atualização] Não foi possível ler a confirmação local da instalação."); }
        UpdatePreferences preferences = UpdatePreferencesStore.Load();
        if (UpdatePreferencesStore.ShouldCheck(preferences, DateTimeOffset.UtcNow)) await CheckGitHubUpdatesAsync(true);
    }

    private bool UpdateInstallationBlocked => _modeLock.TransactionInProgress || _completeRunning || _stabilityTestRunning ||
        _cpuPathBenchmarkRunning || _diskBenchmarkRunning || _presentMonCaptureRunning || _gpuStressWindow?.IsRunning == true || _networkDiagnosticBusy;

    private async Task CheckGitHubUpdatesAsync(bool automatic)
    {
        if (_updateChecking || _windowClosing || _exitRequested) return;
        _updateChecking = true;
        var preferences = UpdatePreferencesStore.Load();
        SaveUpdatePreferences(preferences with { LastCheckUtc = DateTimeOffset.UtcNow });
        try
        {
            using var catalog = new GitHubUpdateCatalog();
            GitHubUpdateRelease? release = await catalog.CheckAsync(ReleaseVersionText, preferences.Channel);
            if (release is null)
            {
                _updateStatus = $"Nenhuma versão mais recente encontrada no canal {(preferences.Channel == "beta" ? "beta" : "estável")}.";
                if (!automatic) MessageBox.Show(this, _updateStatus, "My Tali — atualizações", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _updateStatus = $"Nova versão disponível: {release.Version}. Abra Sobre para verificar e instalar.";
            if (automatic) { AppendLog("[Atualização] " + _updateStatus); if (!UpdateInstallationBlocked) TxtLockStatus.Text = _updateStatus; return; }
            if (UpdateInstallationBlocked) { MessageBox.Show(this, "Conclua a operação ou o teste em andamento antes de atualizar.", "My Tali — operação em andamento"); return; }
            SignedUpdateTrustPolicy? policy = TryGetGitHubUpdatePolicy(release, preferences.Channel);
            if (policy is null)
            {
                if (MessageBox.Show(this, $"Versão disponível: {release.Version}\n\nEsta versão não oferece instalação interna verificada para este pacote. Você pode consultar a página oficial e suas limitações.\n\nAbrir a página no GitHub?",
                    "My Tali — download oficial", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) == MessageBoxResult.Yes) OpenOfficialPage(release.ReleasePage);
                return;
            }
            using var client = new SignedUpdateClient();
            SignedUpdateManifest manifest = await client.CheckAsync(policy, DateTimeOffset.UtcNow);
            if (manifest.Version != release.Version || manifest.DownloadUri != release.Installer || manifest.SizeBytes != release.InstallerBytes || !manifest.IsUpdateAvailable)
                throw new InvalidDataException("O manifesto assinado não corresponde à versão publicada.");
            if (MessageBox.Show(this, $"Instalada: {ReleaseVersionText}\nNova versão: {manifest.Version}\nDownload: {manifest.SizeBytes / 1048576d:0.#} MB\n\n{manifest.Notes}\n\nO aplicativo será fechado após a autorização do Windows. Seus dados serão preservados. Nenhuma otimização será aplicada.\n\nBaixar, verificar e iniciar a instalação?",
                "My Tali — atualizar", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            using VerifiedUpdateInstaller? installer = DownloadUpdateWithProgress(client, manifest, policy);
            if (installer is null) { _updateStatus = "Download cancelado. A versão instalada foi preservada."; return; }
            if (UpdateInstallationBlocked) { installer.DeleteAfterTrustLeaseIsReleased(); throw new InvalidOperationException("Há uma operação em andamento. Aguarde antes de instalar."); }
            Directory.CreateDirectory(Path.GetDirectoryName(UpdateReceiptPath)!);
            File.WriteAllText(UpdateReceiptPath, JsonSerializer.Serialize(manifest.Version));
            try
            {
                Process.Start(new ProcessStartInfo(installer.InstallerPath) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(installer.InstallerPath)! });
            }
            catch
            {
                File.Delete(UpdateReceiptPath);
                installer.DeleteAfterTrustLeaseIsReleased();
                throw;
            }
            AppendLog($"[Atualização] Instalador verificado {manifest.Version} iniciado; aguardando confirmação na próxima abertura.");
            RequestApplicationExit();
        }
        catch (OperationCanceledException) { _updateStatus = "Consulta ou download cancelado. A versão instalada foi preservada."; }
        catch (Exception ex)
        {
            _updateStatus = "Não foi possível concluir a atualização. A versão instalada foi preservada.";
            AppendLog($"[Atualização] Falha ({ex.GetType().Name}); nenhum sucesso de instalação foi anunciado.");
            if (!automatic) MessageBox.Show(this, _updateStatus + "\n\n" + ex.Message, "My Tali — atualização indisponível", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _updateChecking = false; }
    }

    private VerifiedUpdateInstaller? DownloadUpdateWithProgress(SignedUpdateClient client, SignedUpdateManifest manifest, SignedUpdateTrustPolicy policy)
    {
        using var cancellation = new CancellationTokenSource();
        var label = new TextBlock { Text = "Preparando download...", Margin = new Thickness(0, 0, 0, 12) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 18, Margin = new Thickness(0, 0, 0, 12) };
        var cancel = new Button { Content = "Cancelar download", Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(20) }; panel.Children.Add(label); panel.Children.Add(bar); panel.Children.Add(cancel);
        var dialog = new Window { Owner = this, Title = "My Tali — baixando atualização", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        bool finished = false; VerifiedUpdateInstaller? result = null; Exception? error = null;
        cancel.Click += (_, _) => cancellation.Cancel();
        dialog.Closing += (_, e) => { if (!finished) { e.Cancel = true; cancellation.Cancel(); cancel.IsEnabled = false; label.Text = "Cancelando..."; } };
        var progress = new Progress<UpdateDownloadProgress>(p => { bar.Value = p.ReceivedBytes * 100d / p.TotalBytes; label.Text = $"{p.ReceivedBytes / 1048576d:0.#} de {p.TotalBytes / 1048576d:0.#} MB"; });
        dialog.Loaded += async (_, _) =>
        {
            try { result = await client.DownloadAndVerifyAsync(manifest, policy.AllowedHosts, cancellation.Token, progress); }
            catch (Exception ex) { error = ex; }
            finally { finished = true; dialog.Close(); }
        };
        dialog.ShowDialog();
        if (error is OperationCanceledException) return null;
        if (error is not null) throw error;
        return result;
    }

    private static SignedUpdateTrustPolicy? TryGetGitHubUpdatePolicy(GitHubUpdateRelease release, string channel)
    {
        var assembly = typeof(MainWindow).Assembly;
        string Metadata(string name) => BrokerExecutableTrustVerifier.GetAssemblyMetadata(assembly, "MyTali." + name);
        string id = Metadata("UpdatePrimaryKeyId"), key = Metadata("UpdatePrimaryPublicKeySpki"), publisher = Metadata("UpdateInstallerThumbprint");
        if (release.Manifest is null || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(key) || !BrokerExecutableTrustVerifier.TryNormalizeThumbprint(publisher, out _)) return null;
        var keys = new Dictionary<string, string>(StringComparer.Ordinal) { [id] = key };
        string rotationId = Metadata("UpdateRotationKeyId"), rotation = Metadata("UpdateRotationPublicKeySpki");
        if (!string.IsNullOrWhiteSpace(rotationId) && !string.IsNullOrWhiteSpace(rotation) && rotationId != id) keys.Add(rotationId, rotation);
        var publishers = Metadata("UpdateNextInstallerThumbprint").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(release.Manifest.AbsoluteUri, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "github.com" }, keys, ReleaseVersionText, publisher, channel, publishers);
    }

    private static void OpenOfficialPage(Uri uri)
    {
        if (uri.Scheme != "https" || uri.Host != "github.com" || !uri.AbsolutePath.StartsWith("/pablohps32-oss/MyTali/", StringComparison.Ordinal) || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) throw new InvalidDataException("Página oficial inválida.");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
