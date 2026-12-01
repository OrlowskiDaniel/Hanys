using System.Globalization;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Contracts.Api;
using Hanys.Contracts.Requests;
using Hanys.Contracts.Responses;
using Hanys.Web.Api.Security;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Hanys.Web.Api.V1;

internal static class ServicesEndpoints
{
    public static void MapServicesEndpoints(this RouteGroupBuilder api)
    {
        var services = api.MapGroup("/services").WithTags("Services");

        services.MapGet("/", GetOverview)
            .WithName("GetServices")
            .WithSummary("Public homelab services and their status")
            .WithDescription("Every public node (host, container or service), ordered by name, with status counts and an overall status.");

        services.MapGet("/{slug}", GetService)
            .WithName("GetService")
            .WithSummary("One public service")
            .ProducesProblem(StatusCodes.Status404NotFound);

        services.MapGet("/{slug}/history", GetHistory)
            .WithName("GetServiceHistory")
            .WithSummary("A service's status changes and availability")
            .WithDescription(
                "Status transitions in `[from, to)`. `from` and `to` are ISO 8601 date-times (UTC when no offset is given). " +
                "`from` defaults to 24 hours before `to`, `to` to now; the window is at most 30 days.")
            .AcceptsQuery("from", "to")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<Ok<ApiResponse<ServiceStatusOverviewResponse>>> GetOverview(
        IServiceStatusQueries queries, TimeProvider time, CancellationToken cancellationToken) =>
        ApiResults.Ok(await queries.GetOverviewAsync(cancellationToken), time);

    private static async Task<Results<Ok<ApiResponse<ServiceNodeResponse>>, ProblemHttpResult>> GetService(
        string slug, IServiceStatusQueries queries, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await queries.GetBySlugAsync(slug, cancellationToken);
        return result.IsSuccess ? ApiResults.Ok(result.Value, time) : ApiResults.Problem(result.Error);
    }

    private static async Task<Results<Ok<ApiResponse<ServiceStatusHistoryResponse>>, ProblemHttpResult>> GetHistory(
        string slug,
        string? from,
        string? to,
        IServiceStatusQueries queries,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var fromValue = ParseTimestamp(nameof(from), from, errors);
        var toValue = ParseTimestamp(nameof(to), to, errors);
        if (errors.Count > 0)
        {
            return ApiResults.Invalid(errors);
        }

        var result = await queries.GetHistoryAsync(slug, new ServiceHistoryRequest(fromValue, toValue), cancellationToken);
        return result.IsSuccess ? ApiResults.Ok(result.Value, time) : ApiResults.Problem(result.Error);
    }

    /// <summary>
    /// Parsed by hand rather than bound, so a bad value is reported per field like any other
    /// validation error instead of as a bare 400.
    /// </summary>
    internal static DateTimeOffset? ParseTimestamp(string field, string? value, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed;
        }

        errors[field] = [$"'{value}' is not a valid date and time. Use ISO 8601, e.g. 2026-12-01T00:00:00Z."];
        return null;
    }
}
