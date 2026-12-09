using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Interfaces.Monitoring;

namespace Hanys.Infrastructure.Monitoring.ServiceChecks;

/// <summary>
/// HTTP and TCP checks. Every failure becomes a result with a fixed code; nothing about the
/// failure's text (hostnames, addresses) leaves this class.
/// </summary>
internal sealed class ServiceProbe(IHttpClientFactory httpClientFactory, TimeProvider timeProvider) : IServiceProbe
{
    public Task<ProbeResult> ProbeAsync(MonitoredServiceDefinition service, CancellationToken cancellationToken) =>
        service.Type == ServiceCheckType.Tcp
            ? ProbeTcpAsync(service, cancellationToken)
            : ProbeHttpAsync(service, cancellationToken);

    private async Task<ProbeResult> ProbeHttpAsync(MonitoredServiceDefinition service, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(ServiceCheckHttpClients.NameFor(service.Slug));
        var started = timeProvider.GetTimestamp();
        try
        {
            // Headers only: the body isn't needed and could be large.
            using var response = await client.GetAsync(service.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var code = (int)response.StatusCode;
            var up = service.ExpectedStatusCodes.Count > 0 ? service.ExpectedStatusCodes.Contains(code) : code < 400;
            return new ProbeResult(up, Elapsed(started), up ? "ok" : $"http_{code}");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult(false, Elapsed(started), Classify(exception));
        }
    }

    private async Task<ProbeResult> ProbeTcpAsync(MonitoredServiceDefinition service, CancellationToken cancellationToken)
    {
        var started = timeProvider.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(service.Timeout);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(service.Host!, service.Port, timeout.Token);
            return new ProbeResult(true, Elapsed(started), "ok");
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult(false, Elapsed(started), Classify(exception));
        }
    }

    private TimeSpan Elapsed(long started) => timeProvider.GetElapsedTime(started);

    internal static string Classify(Exception exception) => exception switch
    {
        OperationCanceledException or TimeoutException => "timeout",
        HttpRequestException { InnerException: AuthenticationException } => "tls_error",
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "dns_error",
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError } => "connection_failed",
        HttpRequestException { InnerException: SocketException } => "connection_failed",
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } => "dns_error",
        SocketException => "connection_failed",
        HttpRequestException => "http_error",
        _ => "check_failed"
    };
}
