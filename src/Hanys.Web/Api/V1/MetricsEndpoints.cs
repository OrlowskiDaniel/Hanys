using Hanys.Application.Features.Monitoring;
using Hanys.Contracts.Api;
using Hanys.Contracts.Responses;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Hanys.Web.Api.V1;

internal static class MetricsEndpoints
{
    public static void MapMetricsEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/metrics", GetMetrics)
            .WithName("GetMetrics")
            .WithTags("Metrics")
            .WithSummary("Current infrastructure metrics")
            .WithDescription(
                "Host and container metrics, sanitized like the live dashboard. When Prometheus is down this still " +
                "answers 200: `status` says so, and `isStale` marks last known values.");

    private static Ok<ApiResponse<MetricsResponse>> GetMetrics(IPublicMonitoringFeed feed, TimeProvider time)
    {
        var current = feed.GetCurrent();
        return ApiResults.Ok(
            new MetricsResponse(current.Status, current.IsStale, current.DataAsOfUtc, current.DataAgeSeconds, current.Hosts, current.Containers),
            time);
    }
}
