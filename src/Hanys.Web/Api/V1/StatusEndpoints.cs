using Hanys.Application.Features.SiteStatus;
using Hanys.Contracts.Api;
using Hanys.Contracts.Responses;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Hanys.Web.Api.V1;

internal static class StatusEndpoints
{
    public static void MapStatusEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/status", GetStatus)
            .WithName("GetStatus")
            .WithTags("Status")
            .WithSummary("Site and homelab status")
            .WithDescription("A summary of monitoring, public service health and repository sync. Built from memory, so it's cheap to poll.");

    private static Ok<ApiResponse<ApiStatusResponse>> GetStatus(IPublicStatusQueries status, TimeProvider time) =>
        ApiResults.Ok(status.GetCurrent(), time);
}
