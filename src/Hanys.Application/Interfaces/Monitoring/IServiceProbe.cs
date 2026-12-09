using Hanys.Application.Features.ServiceHealth;

namespace Hanys.Application.Interfaces.Monitoring;

/// <param name="Code">Why: <c>ok</c>, <c>timeout</c>, <c>connection_failed</c>, <c>http_503</c>,
/// <c>tls_error</c>, <c>dns_error</c>... A fixed code, never raw error text, because the text
/// can contain internal hostnames and the code may be shown publicly.</param>
public sealed record ProbeResult(bool Succeeded, TimeSpan Duration, string Code);

/// <summary>Checks one service once. Implemented in Infrastructure (HTTP and TCP).</summary>
public interface IServiceProbe
{
    /// <summary>Never throws for a failing service: failures are results. Only cancellation of
    /// <paramref name="cancellationToken"/> (shutdown) ends it with an exception.</summary>
    Task<ProbeResult> ProbeAsync(MonitoredServiceDefinition service, CancellationToken cancellationToken);
}
