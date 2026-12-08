using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Thalita.Core;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

public partial class MainWindow
{
    private readonly UpdateScreenState _updateScreen = new(ReleaseVersionText);
    private string UpdateStatus { get => _updateScreen.Status; set => _updateScreen.SetStatus(value); }
    private static string ReleaseVersionText => BrokerExecutableTrustVerifier.GetAssemblyMetadata(typeof(MainWindow).Assembly, "MyTali.ReleaseVersion") is { Length: > 0 } value
        ? value : typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    private static string UpdateReceiptPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectThalita", "pending-update.json");

    private void RenderUpdateSection()
    {
        UpdatePreferences preferences = UpdatePreferencesStore.Load();
        _updateScreen.TrySelectChannel(preferences.Channel);
        var summary = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        summary.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        summary.SetBinding(TextBlock.TextProperty, new Binding(nameof(UpdateScreenState.SummaryText)) { Source = _updateScreen });
        WorkspacePanel.Children.Add(CreateUpdateCard("Atualizações do My Tali", summary));

        var options = new StackPanel { Margin = new Thickness(0, 8, 0, 12) };
        var channel = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        channel.Items.Add("Estável - versões aprovadas");
        channel.Items.Add("Beta - participar dos testes");
        channel.SetBinding(ComboBox.SelectedIndexProperty, new Binding(nameof(UpdateScreenState.ChannelIndex)) { Source = _updateScreen, Mode = BindingMode.OneWay });
        channel.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(UpdateScreenState.CanInteract)) { Source = _updateScreen });
        bool restoringChannel = false;
        channel.SelectionChanged += (_, _) =>
        {
            if (restoringChannel) return;
            string requested = channel.SelectedIndex == 1 ? "beta" : "stable";
            if (requested == _updateScreen.Channel) return;
            bool saved = _updateScreen.CanInteract && SaveUpdatePreferences(UpdatePreferencesStore.Load() with { Channel = requested, LastCheckUtc = null });
            if (saved) _updateScreen.TrySelectChannel(requested);
            else
            {
                restoringChannel = true;
                channel.SetCurrentValue(ComboBox.SelectedIndexProperty, _updateScreen.ChannelIndex);
                restoringChannel = false;
                if (_updateScreen.CanInteract) UpdateStatus = "Não foi possível salvar o canal. A seleção anterior foi mantida.";
            }
        };
        options.Children.Add(channel);

        var automatic = new CheckBox { Content = "Verificar automaticamente, no máximo uma vez por dia", IsChecked = preferences.CheckAutomatically };
        automatic.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        automatic.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(UpdateScreenState.CanInteract)) { Source = _updateScreen });
        automatic.ToolTip = "Opcional. O GitHub recebe a conexão e pode ver o IP. A instalação sempre depende de sua decisão.";
        bool restoringAutomatic = false;
        void SaveAutomaticPreference()
        {
            if (restoringAutomatic) return;
            UpdatePreferences previous = UpdatePreferencesStore.Load();
            if (SaveUpdatePreferences(previous with { CheckAutomatically = automatic.IsChecked == true })) return;
            restoringAutomatic = true;
            automatic.SetCurrentValue(CheckBox.IsCheckedProperty, previous.CheckAutomatically);
            restoringAutomatic = false;
            UpdateStatus = "Não foi possível salvar a consulta automática. A preferência anterior foi mantida.";
        }
        automatic.Checked += (_, _) => SaveAutomaticPreference();
        automatic.Unchecked += (_, _) => SaveAutomaticPreference();
        options.Children.Add(automatic);
        WorkspacePanel.Children.Add(options);

        var actions = new StackPanel();
        var help = new TextBlock { Text = "A consulta manual pode ser feita a qualquer momento. Uma falha na internet não altera o aplicativo instalado.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
        help.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        actions.Children.Add(help);
        var check = new Button { Style = (Style)FindResource("PrimaryBtn"), HorizontalAlignment = HorizontalAlignment.Left };
        check.SetBinding(ContentControl.ContentProperty, new Binding(nameof(UpdateScreenState.CheckButtonText)) { Source = _updateScreen });
        check.SetBinding(UIElement.IsEnabledProperty, new Binding(nameof(UpdateScreenState.CanInteract)) { Source = _updateScreen });
        check.Click += async (_, _) => await CheckForUpdatesAsync();
        actions.Children.Add(check);
        WorkspacePanel.Children.Add(CreateUpdateCard("Procurar uma nova versão", actions));
        AddSectionCardWithButton("Ajuda e relatos de teste", "Confira a versão publicada, as instruções e as limitações. O pacote de suporte é exportado localmente; revise os dados antes de anexar um relato.",
            "Abrir downloads e instruções", () => { OpenOfficialPage(new Uri("https://github.com/pablohps32-oss/MyTali/releases")); return Task.CompletedTask; });
    }

    private Border CreateUpdateCard(string title, UIElement content)
    {
        var panel = new StackPanel();
        var heading = new TextBlock { Text = T(title), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "AccentPrimary");
        panel.Children.Add(heading);
        panel.Children.Add(content);
        var card = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = panel };
        card.SetResourceReference(Border.BackgroundProperty, "BgPanel");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        return card;
    }

    private bool SaveUpdatePreferences(UpdatePreferences preferences)
    {
        try { UpdatePreferencesStore.Save(preferences); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppendLog("[Atualização] Não foi possível salvar a preferência local."); return false; }
    }

    private async Task CheckForUpdatesAsync() => await CheckGitHubUpdatesAsync(false);
    private async Task InitializeUpdatesAsync()
    {
        UpdatePreferences preferences = UpdatePreferencesStore.Load();
        _updateScreen.TrySelectChannel(preferences.Channel);
        try
        {
            if (File.Exists(UpdateReceiptPath))
            {
                if (new FileInfo(UpdateReceiptPath).Length > 2048) throw new InvalidDataException();
                string? expected = JsonSerializer.Deserialize<string>(File.ReadAllText(UpdateReceiptPath));
                bool confirmed = ReleaseVersion.TryParse(expected, out var target) && ReleaseVersion.TryParse(ReleaseVersionText, out var installed) && installed.CompareTo(target) >= 0;
                UpdateStatus = confirmed ? $"Versão {ReleaseVersionText} confirmada após a atualização." : "A atualização anterior não foi confirmada. Confira os downloads antes de tentar novamente.";
                File.Delete(UpdateReceiptPath);
                AppendLog("[Atualização] " + UpdateStatus);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { AppendLog("[Atualização] Não foi possível ler a confirmação local da instalação."); }
        if (UpdatePreferencesStore.ShouldCheck(preferences, DateTimeOffset.UtcNow)) await CheckGitHubUpdatesAsync(true);
    }

    private bool UpdateInstallationBlocked => _modeLock.TransactionInProgress || _completeRunning || _stabilityTestRunning ||
        _cpuPathBenchmarkRunning || _diskBenchmarkRunning || _presentMonCaptureRunning || _gpuStressWindow?.IsRunning == true || _networkDiagnosticBusy;

    private async Task CheckGitHubUpdatesAsync(bool automatic)
    {
        if (_updateScreen.IsChecking || _windowClosing || _exitRequested) return;
        var preferences = UpdatePreferencesStore.Load();
        if (!_updateScreen.BeginCheck(preferences.Channel)) return;
        bool installerStarted = false;
        string? discoveredVersion = null;
        try
        {
            if (!SaveUpdatePreferences(preferences with { LastCheckUtc = DateTimeOffset.UtcNow }) && automatic)
            {
                UpdateStatus = "Não foi possível registrar a consulta automática. Use a verificação manual.";
                return;
            }
            using var catalog = new GitHubUpdateCatalog();
            var availability = await catalog.CheckAvailabilityAsync(ReleaseVersionText, preferences.Channel);
            if (availability.Release is not { } release)
            {
                UpdateStatus = availability.NewerBetaVersion is { } betaVersion
                    ? $"A versão de teste {betaVersion} está disponível no canal Beta. Para baixar, selecione Beta em Sobre e clique em Verificar atualizações."
                    : $"Nenhuma versão mais recente encontrada no canal {(preferences.Channel == "beta" ? "beta" : "estável")}.";
                if (!automatic) MessageBox.Show(this, UpdateStatus, "My Tali — atualizações", MessageBoxButton.OK, MessageBoxImage.Information);
                else if (availability.NewerBetaVersion is not null && !UpdateInstallationBlocked) TxtLockStatus.Text = UpdateStatus;
                return;
            }
            discoveredVersion = release.Version;
            UpdateStatus = $"Nova versão disponível: {release.Version}. Abra Sobre para verificar e instalar.";
            if (automatic) { AppendLog("[Atualização] " + UpdateStatus); if (!UpdateInstallationBlocked) TxtLockStatus.Text = UpdateStatus; return; }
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
            UpdateStatus = $"Baixando e verificando a versão {manifest.Version} no canal {_updateScreen.ChannelLabel}.";
            using VerifiedUpdateInstaller? installer = DownloadUpdateWithProgress(client, manifest, policy);
            if (installer is null) { UpdateStatus = "Download cancelado. A versão instalada foi preservada."; return; }
            if (UpdateInstallationBlocked) { installer.DeleteAfterTrustLeaseIsReleased(); throw new InvalidOperationException("Há uma operação em andamento. Aguarde antes de instalar."); }
            Directory.CreateDirectory(Path.GetDirectoryName(UpdateReceiptPath)!);
            File.WriteAllText(UpdateReceiptPath, JsonSerializer.Serialize(manifest.Version));
            try
            {
                _ = Process.Start(new ProcessStartInfo(installer.InstallerPath) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(installer.InstallerPath)! }) ?? throw new InvalidOperationException("O instalador não foi iniciado.");
                installerStarted = true;
            }
            catch
            {
                File.Delete(UpdateReceiptPath);
                installer.DeleteAfterTrustLeaseIsReleased();
                throw;
            }
            UpdateStatus = $"Instalador da versão {manifest.Version} iniciado. A conclusão será conferida na próxima abertura.";
            AppendLog($"[Atualização] Instalador verificado {manifest.Version} iniciado; aguardando confirmação na próxima abertura.");
            RequestApplicationExit();
        }
        catch (OperationCanceledException) { UpdateStatus = installerStarted ? "O instalador foi iniciado. Confira sua conclusão na próxima abertura." : "Consulta ou download cancelado. A versão instalada foi preservada."; }
        catch (Exception ex)
        {
            UpdateStatus = installerStarted
                ? "O instalador foi iniciado, mas sua conclusão ainda não foi confirmada. Confira a versão na próxima abertura."
                : discoveredVersion is not null
                    ? $"A versão {discoveredVersion} está disponível. A verificação ou instalação não pôde ser concluída."
                    : "Não foi possível consultar atualizações. Confira a conexão e tente novamente.";
            AppendLog($"[Atualização] Falha ({ex.GetType().Name}); nenhum sucesso de instalação foi anunciado.");
            if (!automatic) MessageBox.Show(this, UpdateStatus + "\n\n" + ex.Message, "My Tali — atualização indisponível", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _updateScreen.EndCheck(); }
    }

    private VerifiedUpdateInstaller? DownloadUpdateWithProgress(SignedUpdateClient client, SignedUpdateManifest manifest, SignedUpdateTrustPolicy policy)
    {
        using var cancellation = new CancellationTokenSource();
        var label = new TextBlock { Text = "Preparando download...", Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 18, Margin = new Thickness(0, 0, 0, 12) };
        var cancel = new Button { Content = "Cancelar download", Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(20) }; panel.Children.Add(label); panel.Children.Add(bar); panel.Children.Add(cancel);
        var dialog = new Window { Owner = this, Title = "My Tali — baixando atualização", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel, Background = (Brush)FindResource("BgPanel"), Foreground = (Brush)FindResource("TextPrimary") };
        bool finished = false; VerifiedUpdateInstaller? result = null; Exception? error = null;
        cancel.Click += (_, _) => { cancel.IsEnabled = false; label.Text = "Cancelando..."; cancellation.Cancel(); };
        dialog.Closing += (_, e) => { if (!finished) { e.Cancel = true; cancellation.Cancel(); cancel.IsEnabled = false; label.Text = "Cancelando..."; } };
        var progress = new Progress<UpdateDownloadProgress>(p => { if (cancellation.IsCancellationRequested) return; bar.Value = p.ReceivedBytes * 100d / p.TotalBytes; label.Text = $"{p.ReceivedBytes / 1048576d:0.#} de {p.TotalBytes / 1048576d:0.#} MB"; });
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
