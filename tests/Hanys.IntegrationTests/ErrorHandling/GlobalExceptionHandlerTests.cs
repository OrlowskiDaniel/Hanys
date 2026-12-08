using System.Security.Claims;
using System.Text.Json;
using Hanys.Application.Features.Maintenance;
using Hanys.Contracts.Api;
using Hanys.Infrastructure.Identity;
using Hanys.Web;
using Hanys.Web.Api;
using Hanys.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hanys.IntegrationTests.ErrorHandling;

/// <summary>
/// The last line of defence: an exception no code handled becomes a problem response that says
/// what kind of failure it was, carries a trace id, and never shows the exception itself.
/// </summary>
public sealed class GlobalExceptionHandlerTests
{
    [Fact]
    public async Task An_unexpected_exception_is_a_generic_500_with_a_trace_id()
    {
        var context = NewContext("/api/v1/projects");

        var handled = await Handle(context, new InvalidOperationException("Npgsql: password authentication failed for user 'hanys' at 10.0.0.5"));

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        var body = await ReadBody(context);
        Assert.Equal("An unexpected error occurred.", body.GetProperty("title").GetString());
        Assert.Equal("trace-123", body.GetProperty("traceId").GetString());
        Assert.Equal("/api/v1/projects", body.GetProperty("instance").GetString());
        Assert.DoesNotContain("password", body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("10.0.0.5", body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_request_the_framework_could_not_read_keeps_its_client_error_status()
    {
        var context = NewContext("/api/v1/metrics/history");

        await Handle(context, new BadHttpRequestException("Failed to bind parameter \"DateTimeOffset from\".", StatusCodes.Status400BadRequest));

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal("The request is invalid.", (await ReadBody(context)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Api_requests_also_get_a_stable_error_code()
    {
        var context = NewContext("/api/v1/projects");

        await Handle(context, new TimeoutException());

        Assert.Equal(ApiErrorCodes.InternalError, (await ReadBody(context)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Without_a_problem_details_writer_it_still_writes_problem_json()
    {
        var context = NewContext("/anything", new RefusingProblemDetailsService());

        var handled = await Handle(context, new InvalidOperationException("boom"));

        Assert.True(handled);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        Assert.Equal(500, (await ReadBody(context)).GetProperty("status").GetInt32());
    }

    private static async Task<bool> Handle(DefaultHttpContext context, Exception exception)
    {
        var handler = new GlobalExceptionHandler(
            NullLogger<GlobalExceptionHandler>.Instance,
            context.RequestServices.GetRequiredService<IProblemDetailsService>());
        return await handler.TryHandleAsync(context, exception, CancellationToken.None);
    }

    internal static DefaultHttpContext NewContext(string path, IProblemDetailsService? problems = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddProblemDetails(options => options.CustomizeProblemDetails = ApiProblems.Customize);
        if (problems is not null)
        {
            services.AddSingleton(problems);
        }

        var context = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            TraceIdentifier = "trace-123",
        };
        context.Request.Path = path;
        context.Request.Headers.Accept = "application/json";
        context.Response.Body = new MemoryStream();
        return context;
    }

    internal static async Task<JsonElement> ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return (await JsonDocument.ParseAsync(context.Response.Body)).RootElement.Clone();
    }

    private sealed class RefusingProblemDetailsService : IProblemDetailsService
    {
        public ValueTask WriteAsync(ProblemDetailsContext context) => ValueTask.CompletedTask;

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context) => ValueTask.FromResult(false);
    }
}

public sealed class ApiProblemsTests
{
    [Theory]
    [InlineData(400, ApiErrorCodes.BadRequest)]
    [InlineData(404, ApiErrorCodes.RouteNotFound)]
    [InlineData(405, ApiErrorCodes.MethodNotAllowed)]
    [InlineData(429, ApiErrorCodes.RateLimited)]
    [InlineData(500, ApiErrorCodes.InternalError)]
    [InlineData(502, ApiErrorCodes.InternalError)]
    [InlineData(418, ApiErrorCodes.HttpError)]
    public void Every_status_maps_to_a_stable_code(int status, string code) =>
        Assert.Equal(code, ApiProblems.CodeFor(status));

    [Theory]
    [InlineData(409, "The request conflicts with the current state.")]
    [InlineData(503, "The service is temporarily unavailable.")]
    [InlineData(504, "An unexpected error occurred.")]
    [InlineData(418, "The request failed.")]
    public void Titles_never_depend_on_the_failure_details(int status, string title) =>
        Assert.Equal(title, ApiProblems.TitleFor(status));

    [Fact]
    public async Task An_unknown_api_version_names_the_supported_ones()
    {
        var context = GlobalExceptionHandlerTests.NewContext("/api/v9/projects");
        context.Response.StatusCode = StatusCodes.Status404NotFound;

        await ApiProblems.WriteStatusCodeProblemAsync(context);

        var body = await GlobalExceptionHandlerTests.ReadBody(context);
        Assert.Equal(ApiErrorCodes.UnsupportedApiVersion, body.GetProperty("code").GetString());
        Assert.Contains("v1", body.GetProperty("supportedVersions").EnumerateArray().Select(v => v.GetString()));
    }

    [Fact]
    public async Task Pages_outside_the_api_get_a_trace_id_but_no_api_code()
    {
        var context = GlobalExceptionHandlerTests.NewContext("/projects");
        context.Response.StatusCode = StatusCodes.Status404NotFound;

        await ApiProblems.WriteStatusCodeProblemAsync(context);

        var body = await GlobalExceptionHandlerTests.ReadBody(context);
        Assert.Equal("trace-123", body.GetProperty("traceId").GetString());
        Assert.False(body.TryGetProperty("code", out _));
    }
}

public sealed class MaintenanceMiddlewareTests
{
    private static readonly MaintenanceStatus On =
        new(true, "Upgrading <b>PostgreSQL</b>", DateTimeOffset.UnixEpoch, "octo-admin");

    [Theory]
    [InlineData("/")]
    [InlineData("/projects")]
    public async Task Visitors_get_503_with_retry_after_while_maintenance_is_on(string path)
    {
        var (context, reachedApp) = await Run(path, On);

        Assert.False(reachedApp);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal(MaintenanceMiddleware.RetryAfterSeconds, context.Response.Headers.RetryAfter.ToString());
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Api_clients_get_problem_details_with_the_maintenance_code()
    {
        var (context, _) = await Run("/api/v1/status", On);

        var body = await GlobalExceptionHandlerTests.ReadBody(context);
        Assert.Equal(ApiErrorCodes.Maintenance, body.GetProperty("code").GetString());
        Assert.Equal(On.Message, body.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/projects")]
    [InlineData("/account/login")]
    [InlineData("/signin-github")]
    [InlineData("/health/ready")]
    [InlineData("/_blazor/negotiate")]
    [InlineData("/_framework/blazor.web.js")]
    [InlineData("/app.css")]
    [InlineData("/ADMIN")]
    public async Task Admin_sign_in_health_and_static_files_stay_open(string path)
    {
        var (_, reachedApp) = await Run(path, On);

        Assert.True(reachedApp);
    }

    [Fact]
    public async Task Signed_in_admins_see_the_site_as_usual()
    {
        var admin = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, HanysRoles.Admin)], "test"));

        var (_, reachedApp) = await Run("/projects", On, admin);

        Assert.True(reachedApp);
    }

    [Fact]
    public async Task A_path_that_only_starts_like_an_open_one_is_still_closed()
    {
        // "/administrator" is not under "/admin": segments are compared, not prefixes.
        var (_, reachedApp) = await Run("/administrator", On);

        Assert.False(reachedApp);
    }

    [Fact]
    public async Task Nothing_changes_while_maintenance_is_off()
    {
        var (context, reachedApp) = await Run("/projects", MaintenanceStatus.Off);

        Assert.True(reachedApp);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public void The_message_is_html_encoded_on_the_page()
    {
        var page = MaintenanceMiddleware.RenderPage("<script>alert(1)</script>");

        Assert.DoesNotContain("<script>alert", page, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", page, StringComparison.Ordinal);
        Assert.Contains("noindex", page, StringComparison.Ordinal);
    }

    private static async Task<(DefaultHttpContext Context, bool ReachedApp)> Run(
        string path, MaintenanceStatus status, ClaimsPrincipal? user = null)
    {
        var state = new MaintenanceState();
        state.Apply(status);
        var reached = false;
        var middleware = new MaintenanceMiddleware(_ => { reached = true; return Task.CompletedTask; }, state);
        var context = GlobalExceptionHandlerTests.NewContext(path);
        if (user is not null)
        {
            context.User = user;
        }

        await middleware.InvokeAsync(context);
        return (context, reached);
    }
}
