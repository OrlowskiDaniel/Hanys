using Hanys.Application.Features.Monitoring;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Hanys.Web.Health;

/// <summary>
/// Reports the monitoring poller's state. It's never Unhealthy: the portfolio keeps working
/// without Prometheus, so a monitoring outage must not take the app out of rotation. It shows
/// as Degraded, which still answers HTTP 200.
/// </summary>
internal sealed class MonitoringHealthCheck(MonitoringState state) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var status = state.GetStatus();
        var data = new Dictionary<string, object>
        {
            ["state"] = status.Health.ToString(),
            ["consecutiveFailures"] = status.ConsecutiveFailures,
            ["persistenceFailing"] = status.PersistenceFailing,
        };
        if (status.LastSuccessAtUtc is { } lastSuccess)
        {
            data["lastSuccessAtUtc"] = lastSuccess;
        }

        var result = status.Health switch
        {
            MonitoringHealth.Healthy when !status.PersistenceFailing =>
                HealthCheckResult.Healthy("Metrics are current.", data),
            MonitoringHealth.Healthy =>
                HealthCheckResult.Degraded("Metrics are current, but storing history is failing.", data: data),
            MonitoringHealth.Starting =>
                HealthCheckResult.Degraded("Waiting for the first metrics poll.", data: data),
            MonitoringHealth.Degraded =>
                HealthCheckResult.Degraded("Prometheus didn't answer the last poll; showing recent data.", data: data),
            _ =>
                HealthCheckResult.Degraded("Prometheus has been unavailable for a while; metrics are out of date.", data: data),
        };

        return Task.FromResult(result);
    }
}
