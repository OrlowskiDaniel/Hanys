using System.Globalization;
using System.Threading.RateLimiting;
using Hanys.Contracts.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Hanys.Web.Api.Security;

internal static class ApiRateLimiting
{
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<ApiRateLimitOptions>()
            .BindConfiguration(ApiRateLimitOptions.SectionName)
            .Validate(options => !options.Validate().Any(), "Api:RateLimiting is invalid; see ApiRateLimitOptions.")
            .ValidateOnStart();

        services.AddRateLimiter(limiter =>
        {
            // Only /api requests reach this middleware (it's registered in the API branch), so a
            // global limiter is the API limiter. Unlike an endpoint policy it also counts requests
            // that match no endpoint, such as someone probing for paths.
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                var options = context.RequestServices.GetRequiredService<IOptionsMonitor<ApiRateLimitOptions>>().CurrentValue;
                if (!options.Enabled)
                {
                    return RateLimitPartition.GetNoLimiter("disabled");
                }

                return RateLimitPartition.GetSlidingWindowLimiter(ClientAddress.PartitionKey(context), _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = options.PermitLimit,
                    Window = options.Window,
                    SegmentsPerWindow = options.SegmentsPerWindow,
                    QueueLimit = 0,
                    AutoReplenishment = true
                });
            });
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = WriteRejectionAsync;
        });

        return services;
    }

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests.",
            Detail = "The rate limit for this API was exceeded. Wait before retrying."
        };
        problem.Extensions[ApiProblems.CodeKey] = ApiErrorCodes.RateLimited;

        // A sliding window doesn't report when a permit frees up; the most a client can have to
        // wait is one segment, when the oldest requests drop out of the window.
        if (!context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            var options = http.RequestServices.GetRequiredService<IOptionsMonitor<ApiRateLimitOptions>>().CurrentValue;
            retryAfter = options.Window / options.SegmentsPerWindow;
        }

        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        problem.Extensions["retryAfterSeconds"] = seconds;

        await http.RequestServices.GetRequiredService<IProblemDetailsService>()
            .WriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem });
    }
}
