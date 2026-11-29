using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Thalita.Broker;
using Thalita.Core;
using Thalita.WindowsIntegration;

namespace Thalita.UI;

public sealed class BrokerClient
{
    private const string PipePrefix = "ProjectThalitaBrokerPipe";
    private const int BrokerStartupTimeoutMs = 30_000;
    // Elevated process inspection and pipe impersonation can exceed a few hundred
    // milliseconds on a busy Windows machine. A short probe timeout makes the UI
    // close a valid pipe while the Broker is authenticating it.
    private const int BrokerProbeTimeoutMs = 5_000;
    private readonly int _clientProcessId = Environment.ProcessId;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private int? _brokerProcessId;
    private volatile bool _sessionAuthorized;
    private volatile bool _brokerOutcomeUncertain;
    private volatile string? _lastBrokerProbeFailure;

    public bool ElevatedSessionActive
    {
        get
        {
            if (!_sessionAuthorized) return false;
            if (_brokerProcessId is not int processId) return false;
            try
            {
                using Process broker = Process.GetProcessById(processId);
                return !broker.HasExited && IsExpectedBrokerProcess(broker);
            }
            catch
            {
                return false;
            }
        }
    }

    public async Task<BrokerResponse> EnsureElevatedSessionAsync(CancellationToken ct = default)
    {
        await _sessionGate.WaitAsync(ct);
        try
        {
            if (_brokerProcessId is int existingPid)
            {
                try
                {
                    using Process existing = Process.GetProcessById(existingPid);
                    if (!existing.HasExited && IsExpectedBrokerProcess(existing))
                    {
                        if (await WaitForBrokerSessionAsync(existing, BrokerStartupTimeoutMs, ct))
                        {
                            _sessionAuthorized = true;
                            return new BrokerResponse(true, "Sessão restrita do Broker já está autorizada para esta janela.");
                        }
                        if (!existing.HasExited)
                        {
                            _sessionAuthorized = false;
                            return new BrokerResponse(false, BuildBrokerHandshakeFailure());
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // O processo anterior terminou ou deixou de existir; uma nova sessão pode ser iniciada.
                }

                _brokerProcessId = null;
            }

            BrokerResponse? failure = await StartBrokerSessionAsync(ct);
            return failure ?? new BrokerResponse(true,
                "Sessão do Broker autorizada. A interface continua sem privilégios; ações permitidas reutilizam esta sessão até fechar o aplicativo.");
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public async Task<BrokerResponse> SendAsync(
        BrokerRequest request,
        PreflightReport? localPreflight = null,
        SystemSnapshot? currentSnapshot = null,
        bool allowLaunchUac = true,
        CancellationToken ct = default)
    {
        // Simulation short-circuit for mutations. VerifySystemHealth is READ-ONLY integrity checking and must NOT
        // be silently turned into a no-op just because we are in Simulation mode. It still requires the same
        // elevated, trusted Broker (no protection removed); result is honest (inconclusive != failed); nothing mutated.
        if (request.SimulationOnly && request.Command != BrokerCommandType.VerifySystemHealth)
            return BrokerDispatcher.ValidateAndDispatch(request, localPreflight, currentSnapshot);

        if (_brokerOutcomeUncertain)
            return new BrokerResponse(false,
                "Uma operação anterior não recebeu resposta do Broker e seu resultado não pôde ser confirmado. Nenhuma nova operação foi enviada. Feche o My Tali e, ao reabri-lo, confira o estado do Windows e o histórico antes de tentar novamente.");

        bool sessionAvailable = _brokerProcessId is not null &&
                                await IsBrokerSessionAvailableAsync(BrokerProbeTimeoutMs, ct);
        if (!sessionAvailable)
        {
            _sessionAuthorized = false;
            if (!allowLaunchUac)
                return new BrokerResponse(false, "A sessão administrativa desta janela não está ativa.");

            BrokerResponse startResult = await EnsureElevatedSessionAsync(ct);
            if (!startResult.Success) return startResult;
        }
        else
        {
            _sessionAuthorized = true;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", GetPipeName(), PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(BrokerProbeTimeoutMs, ct);

            if (_brokerProcessId is not int expectedBrokerPid)
            {
                _sessionAuthorized = false;
                return new BrokerResponse(false, "O canal administrativo deixou de estar associado ao processo do Broker. Nenhuma operação foi enviada.");
            }

            if (!IsExpectedBroker(client, expectedBrokerPid, out string brokerIdentityFailure))
            {
                _brokerProcessId = null;
                _sessionAuthorized = false;
                return new BrokerResponse(false, $"O canal administrativo não corresponde ao Broker iniciado por esta janela. {brokerIdentityFailure} Nenhuma operação foi enviada.");
            }

            byte[] requestPayload = JsonSerializer.SerializeToUtf8Bytes(request);
            await BrokerPipeProtocol.WriteFrameAsync(
                client,
                requestPayload,
                BrokerPipeProtocol.MaximumRequestFrameBytes,
                ct);
            TimeSpan brokerResponseTimeout = BrokerTimeoutPolicy.ResponseFor(request.Command);
            using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            responseTimeout.CancelAfter(brokerResponseTimeout);
            byte[]? responsePayload;
            try
            {
                responsePayload = await BrokerPipeProtocol.ReadFrameAsync(
                    client,
                    BrokerPipeProtocol.MaximumResponseFrameBytes,
                    responseTimeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _sessionAuthorized = false;
                _brokerOutcomeUncertain = true;
                return new BrokerResponse(false,
                    $"O Broker não respondeu em {brokerResponseTimeout.TotalMinutes:0} minuto(s). O resultado desta operação é incerto e ela não será repetida automaticamente. Nenhuma nova operação será enviada nesta janela; feche o My Tali e confira o estado do Windows e o histórico antes de continuar.");
            }
            if (responsePayload is null || responsePayload.Length == 0)
            {
                _sessionAuthorized = false;
                return new BrokerResponse(false, "Resposta vazia do Broker.");
            }

            BrokerResponse? response = JsonSerializer.Deserialize<BrokerResponse>(responsePayload);
            if (response is null)
            {
                _sessionAuthorized = false;
                return new BrokerResponse(false, "Falha ao desserializar resposta do Broker.");
            }

            return response;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException)
        {
            _sessionAuthorized = false;
            return new BrokerResponse(false,
                $"A comunicação com o Broker foi interrompida ({ex.GetType().Name}: {ex.Message}). Nenhuma repetição automática foi feita. Consulte o histórico antes de repetir uma alteração, pois a solicitação pode ter chegado ao Broker.");
        }
    }

    private async Task<BrokerResponse?> StartBrokerSessionAsync(CancellationToken ct)
    {
        _sessionAuthorized = false;
        _lastBrokerProbeFailure = null;
        string brokerExe = Path.Combine(AppContext.BaseDirectory, "Thalita.Broker.exe");
        if (!File.Exists(brokerExe))
            return new BrokerResponse(false, $"Executável do Broker não encontrado ao lado da interface: {brokerExe}");

        var entryAssembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(BrokerClient).Assembly;
        string expectedBrokerSha256 = BrokerExecutableTrustVerifier.GetAssemblyMetadata(entryAssembly, "MyTali.BrokerExpectedSha256");
        string expectedPublisherThumbprint = BrokerExecutableTrustVerifier.GetAssemblyMetadata(entryAssembly, "MyTali.PublisherThumbprint");
        if (!BrokerExecutableTrustVerifier.TryNormalizeSha256(expectedBrokerSha256, out expectedBrokerSha256))
            return new BrokerResponse(false, "Esta build não contém o SHA-256 fixado do Broker. A elevação foi bloqueada.");
        if (!BrokerExecutableTrustVerifier.TryNormalizeThumbprint(expectedPublisherThumbprint, out expectedPublisherThumbprint))
            return new BrokerResponse(false, "Esta build não contém o thumbprint Authenticode do titular. A elevação foi bloqueada.");

        using var brokerTrust = BrokerExecutableTrustVerifier.VerifyAndLock(
            brokerExe,
            expectedBrokerSha256,
            expectedPublisherThumbprint);
        if (!brokerTrust.Allowed)
            return new BrokerResponse(false, $"O Broker não passou pela verificação de instalação e assinatura: {brokerTrust.Reason}");

        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string? ownerSid = identity.User?.Value;
            if (string.IsNullOrWhiteSpace(ownerSid))
                return new BrokerResponse(false, "Não foi possível identificar a conta desta janela para proteger o canal administrativo.");

            var startInfo = new ProcessStartInfo(brokerExe)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add($"--owner-pid={_clientProcessId}");
            startInfo.ArgumentList.Add($"--owner-sid={ownerSid}");
            startInfo.ArgumentList.Add($"--broker-sha256={expectedBrokerSha256}");
            using Process? broker = Process.Start(startInfo);
            if (broker is null)
                return new BrokerResponse(false, "O Windows não iniciou o Broker administrativo.");

            _brokerProcessId = broker.Id;

            if (await WaitForBrokerSessionAsync(broker, BrokerStartupTimeoutMs, ct))
            {
                _sessionAuthorized = true;
                return null;
            }

            if (broker.HasExited)
            {
                string exitMessage = DescribeBrokerExit(broker.ExitCode);
                _brokerProcessId = null;
                _sessionAuthorized = false;
                return new BrokerResponse(false, exitMessage);
            }

            string timeoutMessage = BuildBrokerHandshakeFailure();
            return new BrokerResponse(false, timeoutMessage);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _brokerProcessId = null;
            _sessionAuthorized = false;
            throw;
        }
        catch (Exception ex)
        {
            _brokerProcessId = null;
            _sessionAuthorized = false;
            string reason = ex is Win32Exception { NativeErrorCode: 1223 }
                ? "Você cancelou a solicitação do Controle de Conta de Usuário. Nenhuma operação foi enviada."
                : $"Não foi possível iniciar a sessão do Broker: {ex.Message}";
            return new BrokerResponse(false, reason);
        }
    }

    private async Task<bool> WaitForBrokerSessionAsync(Process broker, int timeoutMs, CancellationToken ct)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (broker.HasExited) return false;
            if (await IsBrokerSessionAvailableAsync(BrokerProbeTimeoutMs, ct)) return true;
            await Task.Delay(100, ct);
        }
        return !broker.HasExited && await IsBrokerSessionAvailableAsync(BrokerProbeTimeoutMs, ct);
    }

    private string GetPipeName() => $"{PipePrefix}-{_clientProcessId}";

    private static string DescribeBrokerExit(int exitCode)
    {
        if (exitCode == unchecked((int)0xE0434352))
            return $"O runtime .NET interrompeu o Broker durante a inicialização (código {exitCode}). Nenhuma operação foi enviada. Confira se a pasta completa do pacote foi extraída.";
        if (exitCode == unchecked((int)0xC000013A))
            return $"A inicialização do Broker foi interrompida pelo Windows ou pelo usuário (código {exitCode}). Nenhuma operação foi enviada; tente autorizar novamente.";
        if (exitCode == 1)
            return "O Broker encontrou um erro e não abriu o canal seguro. Se uma mensagem de inicialização apareceu, use o detalhe exibido para diagnóstico. Nenhuma operação foi enviada.";
        return $"O Broker encerrou antes de abrir o canal seguro (código {exitCode}). Nenhuma operação foi enviada.";
    }

    private async Task<bool> IsBrokerSessionAvailableAsync(int timeoutMs, CancellationToken ct)
    {
        if (_brokerProcessId is not int expectedBrokerPid)
            return false;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            using var probe = new NamedPipeClientStream(".", GetPipeName(), PipeDirection.InOut, PipeOptions.Asynchronous);
            await probe.ConnectAsync(timeoutMs, timeout.Token);
            if (!IsExpectedBroker(probe, expectedBrokerPid, out string identityFailure))
            {
                _lastBrokerProbeFailure = identityFailure;
                return false;
            }

            var ping = new BrokerRequest(BrokerCommandType.PingStatus, null, null, SimulationOnly: false);
            byte[] requestPayload = JsonSerializer.SerializeToUtf8Bytes(ping);
            await BrokerPipeProtocol.WriteFrameAsync(
                probe,
                requestPayload,
                BrokerPipeProtocol.MaximumRequestFrameBytes,
                timeout.Token);
            byte[]? responsePayload = await BrokerPipeProtocol.ReadFrameAsync(
                probe,
                BrokerPipeProtocol.MaximumResponseFrameBytes,
                timeout.Token);
            if (responsePayload is null || responsePayload.Length == 0)
            {
                _lastBrokerProbeFailure = "O pipe foi fechado antes de o Broker responder ao ping.";
                return false;
            }

            BrokerResponse? response = JsonSerializer.Deserialize<BrokerResponse>(responsePayload);
            if (response is { Success: true } &&
                string.Equals(response.Message, "Broker autenticado pronto.", StringComparison.Ordinal))
            {
                _lastBrokerProbeFailure = null;
                return true;
            }

            _lastBrokerProbeFailure = response?.Message ?? "O Broker enviou uma resposta inválida ao ping.";
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            _lastBrokerProbeFailure = $"O Broker não respondeu dentro de {timeoutMs} ms.";
            return false;
        }
        catch (Exception ex)
        {
            _lastBrokerProbeFailure = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private string BuildBrokerHandshakeFailure()
    {
        string message = "O Broker permaneceu aberto, mas não respondeu ao ping autenticado em 30 segundos. Nenhuma operação foi enviada; mantenha o My Tali aberto e tente novamente para verificar esta sessão.";
        string? detail = _lastBrokerProbeFailure;
        return string.IsNullOrWhiteSpace(detail) ? message : $"{message}\nDiagnóstico do último ping: {detail}";
    }

    private static bool IsExpectedBroker(
        NamedPipeClientStream client,
        int expectedBrokerPid,
        out string failureReason)
    {
        failureReason = string.Empty;
        if (!OperatingSystem.IsWindows())
        {
            failureReason = "A validação de processo só está disponível no Windows.";
            return false;
        }

        if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out uint serverPid))
        {
            failureReason = $"O Windows não informou o PID do servidor do pipe (erro {Marshal.GetLastWin32Error()}).";
            return false;
        }

        if (serverPid != (uint)expectedBrokerPid)
        {
            failureReason = $"PID do pipe {serverPid} difere do processo iniciado {expectedBrokerPid}.";
            return false;
        }

        try
        {
            using Process server = Process.GetProcessById((int)serverPid);
            if (server.SessionId != Process.GetCurrentProcess().SessionId)
            {
                failureReason = "O Broker está em uma sessão diferente do My Tali.";
                return false;
            }

            if (!TryGetProcessImagePath((int)serverPid, out string imagePath, out int imageError))
            {
                failureReason = $"O Windows não permitiu consultar o caminho do Broker com acesso de leitura limitado (erro {imageError}).";
                return false;
            }

            string expectedPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Thalita.Broker.exe"));
            if (!string.Equals(Path.GetFullPath(imagePath), expectedPath, StringComparison.OrdinalIgnoreCase))
            {
                failureReason = $"O servidor do pipe executa '{Path.GetFileName(imagePath)}', não o Broker desta pasta.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            failureReason = $"A identidade do processo do Broker não pôde ser validada ({ex.GetType().Name}: {ex.Message}).";
            return false;
        }
    }

    private static bool IsExpectedBrokerProcess(Process server)
    {
        try
        {
            if (server.SessionId != Process.GetCurrentProcess().SessionId ||
                !TryGetProcessImagePath(server.Id, out string imagePath, out _))
                return false;

            string expectedPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Thalita.Broker.exe"));
            return !string.IsNullOrWhiteSpace(imagePath) &&
                   string.Equals(Path.GetFullPath(imagePath), expectedPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGetProcessImagePath(int processId, out string imagePath, out int errorCode)
    {
        const uint ProcessQueryLimitedInformation = 0x1000;
        imagePath = string.Empty;
        errorCode = 0;

        using SafeProcessHandle process = OpenProcess(
            ProcessQueryLimitedInformation,
            inheritHandle: false,
            (uint)processId);
        if (process.IsInvalid)
        {
            errorCode = Marshal.GetLastWin32Error();
            return false;
        }

        var buffer = new StringBuilder(32_768);
        uint bufferLength = (uint)buffer.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, buffer, ref bufferLength))
        {
            errorCode = Marshal.GetLastWin32Error();
            return false;
        }

        imagePath = buffer.ToString(0, (int)bufferLength);
        return true;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder imageName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
