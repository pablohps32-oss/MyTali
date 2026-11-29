using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Thalita.Core;

namespace Thalita.WindowsIntegration;

/// <summary>Runs a bounded idle network diagnostic. It does not generate download/upload traffic.</summary>
public static class NetworkDiagnosticsCollector
{
    private const int SampleCount = 5;
    private const int LoadPhaseSampleCount = 8;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(600);
    private static readonly IPAddress PublicProbeAddress = IPAddress.Parse("1.1.1.1");
    private const string DnsProbeHost = "www.microsoft.com";

    public static async Task<NetworkDiagnosticReport> CollectAsync(string adapterDescription, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adapterDescription);
        cancellationToken.ThrowIfCancellationRequested();

        var (_, gateway) = ResolveAdapterAndGateway(adapterDescription);

        DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;
        (double? dnsMs, string dnsResult) = await MeasureDnsAsync(cancellationToken).ConfigureAwait(false);
        NetworkProbeMetrics gatewayMetrics = await ProbeAsync(gateway, SampleCount, cancellationToken).ConfigureAwait(false);
        NetworkProbeMetrics publicMetrics = await ProbeAsync(PublicProbeAddress, SampleCount, cancellationToken).ConfigureAwait(false);
        return new NetworkDiagnosticReport(startedAtUtc, gatewayMetrics, publicMetrics, dnsMs, dnsResult);
    }

    /// <summary>Collects small ICMP samples while the user supplies and controls the traffic load.</summary>
    public static async Task<NetworkLoadPhaseMetrics> CollectLoadPhaseAsync(string adapterDescription,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adapterDescription);
        cancellationToken.ThrowIfCancellationRequested();
        (_, IPAddress gateway) = ResolveAdapterAndGateway(adapterDescription);
        NetworkProbeMetrics gatewayMetrics = await ProbeAsync(gateway, LoadPhaseSampleCount, cancellationToken).ConfigureAwait(false);
        NetworkProbeMetrics publicMetrics = await ProbeAsync(PublicProbeAddress, LoadPhaseSampleCount, cancellationToken).ConfigureAwait(false);
        return new NetworkLoadPhaseMetrics(DateTimeOffset.UtcNow, gatewayMetrics, publicMetrics);
    }

    private static (NetworkInterface Adapter, IPAddress Gateway) ResolveAdapterAndGateway(string adapterDescription)
    {
        NetworkInterface[] matchingAdapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) &&
                nic.Description.Equals(adapterDescription, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matchingAdapters.Length == 0)
            throw new InvalidOperationException("O adaptador escolhido não está ativo. Atualize o inventário e tente novamente.");
        if (matchingAdapters.Length > 1)
            throw new InvalidOperationException("O Windows informou adaptadores com o mesmo nome e não foi possível identificar um único. Atualize o inventário e tente novamente.");
        NetworkInterface adapter = matchingAdapters[0];

        IPAddress? gateway = adapter.GetIPProperties().GatewayAddresses
            .Select(item => item.Address)
            .FirstOrDefault(address => !IPAddress.Any.Equals(address) && !IPAddress.IPv6Any.Equals(address));
        if (gateway is null)
            throw new InvalidOperationException("O Windows não informou um gateway ativo para esse adaptador.");

        return (adapter, gateway);
    }

    private static async Task<(double? ElapsedMs, string Result)> MeasureDnsAsync(CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(DnsProbeHost, cancellationToken).ConfigureAwait(false);
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return addresses.Length > 0
                ? (Math.Round(elapsed, 2), $"Resolvido ({addresses.Length} resposta(s))")
                : (Math.Round(elapsed, 2), "Sem respostas DNS");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return (null, $"Falha DNS ({ex.GetType().Name})");
        }
    }

    private static async Task<NetworkProbeMetrics> ProbeAsync(IPAddress address, int sampleCount, CancellationToken cancellationToken)
    {
        var samples = new List<double?>(sampleCount);
        for (int index = 0; index < sampleCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var ping = new Ping();
                PingReply reply = await ping.SendPingAsync(address, ProbeTimeout, new byte[32], new PingOptions(64, true), cancellationToken)
                    .ConfigureAwait(false);
                samples.Add(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is PingException or InvalidOperationException or SocketException or NotSupportedException)
            {
                samples.Add(null);
            }

            if (index < sampleCount - 1)
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        }

        return NetworkDiagnosticMetrics.Summarize(samples);
    }
}
