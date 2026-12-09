namespace Hanys.Web.Components.Developers;

/// <summary>An endpoint as shown on the developer page, with a request that can be sent live.</summary>
/// <param name="Template">The route as documented, e.g. <c>/api/v1/services/{slug}</c>.</param>
/// <param name="Example">A concrete, working request for it (path and query).</param>
public sealed record ApiEndpointExample(string Group, string Template, string Example, string Summary);

/// <summary>An error worth trying, to see the problem-details shape.</summary>
public sealed record ApiErrorExample(string Label, string Example, int ExpectedStatus);

/// <summary>A code sample in one language.</summary>
public sealed record ApiCodeSample(string Id, string Label, string Code);

/// <summary>
/// The examples on the developer page. Built from the site's own base URL and a real public
/// service, so every request shown works when copied.
/// </summary>
public static class ApiExamples
{
    public const string DocsUrl = "/api/docs";

    public const string OpenApiUrl = "/api/openapi/v1.json";

    public static IReadOnlyList<ApiEndpointExample> Endpoints(string serviceSlug) =>
    [
        new("Status", "/api/v1/status", "/api/v1/status",
            "Overall status, plus monitoring, services and GitHub sync summaries. Cheap to poll."),
        new("Metrics", "/api/v1/metrics", "/api/v1/metrics",
            "Current host and container metrics, sanitized like the live dashboard."),
        new("Services", "/api/v1/services", "/api/v1/services",
            "Every public node with its status, counts and an overall status."),
        new("Services", "/api/v1/services/{slug}", $"/api/v1/services/{serviceSlug}",
            "One public service."),
        new("Services", "/api/v1/services/{slug}/history?from=&to=", $"/api/v1/services/{serviceSlug}/history",
            "Status changes and availability. 24 hours by default, 30 days at most."),
        new("Projects", "/api/v1/projects", "/api/v1/projects",
            "Featured projects, in display order. Also /api/v1/projects/{slug}."),
        new("Projects", "/api/v1/repositories", "/api/v1/repositories",
            "Public GitHub repositories, pinned first."),
        new("Resume", "/api/v1/resume", "/api/v1/resume",
            "Profile, skills, experience, education and languages."),
    ];

    public static IReadOnlyList<ApiErrorExample> Errors(string serviceSlug) =>
    [
        new("Invalid parameter", $"/api/v1/services/{serviceSlug}/history?from=yesterday", 400),
        new("Unknown parameter", "/api/v1/status?verbose=true", 400),
        new("Unsupported version", "/api/v2/status", 404),
    ];

    /// <param name="baseUrl">The site's origin with a trailing slash, e.g. <c>https://example.com/</c>.</param>
    public static IReadOnlyList<ApiCodeSample> CodeSamples(string baseUrl)
    {
        var url = baseUrl.TrimEnd('/') + "/api/v1/services";
        return
        [
            new("curl", "curl", $$"""
                # The whole response
                curl -s {{url}}

                # Only the overall status (with jq)
                curl -s {{url}} | jq -r '.data.overallStatus'
                """),
            new("javascript", "JavaScript", $$"""
                // Node.js 18+ or any server. Browsers on other sites are blocked (no CORS).
                const response = await fetch("{{url}}");
                const body = await response.json();

                if (!response.ok) {
                  // Problem details: a stable code, a message and a traceId.
                  const wait = response.headers.get("Retry-After"); // set on 429
                  throw new Error(`${body.code}: ${body.detail ?? body.title}`);
                }

                console.log(body.data.overallStatus, body.meta.generatedAtUtc);
                for (const service of body.data.services) {
                  console.log(`${service.name}: ${service.status}`);
                }
                """),
            new("csharp", "C#", $$"""
                using System.Net.Http.Json;
                using System.Text.Json;

                using var http = new HttpClient();
                var response = await http.GetAsync("{{url}}");
                var body = await response.Content.ReadFromJsonAsync<JsonElement>();

                if (!response.IsSuccessStatusCode)
                {
                    // Problem details: a stable code, a message and a traceId.
                    throw new HttpRequestException($"{body.GetProperty("code")}: {body.GetProperty("title")}");
                }

                foreach (var service in body.GetProperty("data").GetProperty("services").EnumerateArray())
                {
                    Console.WriteLine($"{service.GetProperty("name")}: {service.GetProperty("status")}");
                }
                """),
            new("powershell", "PowerShell", $$"""
                $response = Invoke-RestMethod {{url}}
                $response.data.services | Format-Table name, status, kind

                # Errors throw; the problem details are in the error message
                try { Invoke-RestMethod {{baseUrl.TrimEnd('/')}}/api/v2/status }
                catch { ($_.ErrorDetails.Message | ConvertFrom-Json).code }
                """),
        ];
    }

    public const string SuccessShape = """
        {
          "data": { "...": "the resource" },
          "meta": {
            "apiVersion": "v1",
            "generatedAtUtc": "2026-12-01T20:35:17Z",
            "count": 4
          }
        }
        """;

    public const string ProblemShape = """
        {
          "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
          "title": "The request is invalid.",
          "status": 400,
          "detail": "One or more validation errors occurred.",
          "code": "validation_failed",
          "errors": { "from": ["'yesterday' is not a valid date and time. ..."] },
          "traceId": "0HNQFTJV7Q1P2:00000001"
        }
        """;
}
