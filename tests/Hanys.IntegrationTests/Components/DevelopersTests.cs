using System.Text.Json;
using Bunit;
using Hanys.Application.Features.ServiceHealth;
using Hanys.IntegrationTests.Api;
using Hanys.Web.Api.Security;
using Hanys.Web.Components.Developers;
using Hanys.Web.Components.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Components;

public sealed class DevelopersTests : BunitContext
{
    public DevelopersTests()
    {
        Services.AddOptions();
        Services.Configure<ServiceCheckOptions>(options => options.Services =
        [
            new() { Slug = "private-thing", Name = "Private", Public = false },
            new() { Slug = "grafana", Name = "Grafana", Public = true },
        ]);
        Services.Configure<ApiRateLimitOptions>(options => options.PermitLimit = 42);
    }

    private static ApiResult Answer(int status, string body = "{\n  \"data\": {}\n}") =>
        new(status, status == 200 ? "OK" : "Bad Request", 37, "application/json", null, body, false);

    [Fact]
    public void Lists_every_endpoint_with_a_real_public_service_in_the_examples()
    {
        var page = Render<Developers>();

        var paths = page.FindAll(".dev-path").Select(path => path.TextContent).ToList();
        Assert.Equal(ApiExamples.Endpoints("x").Select(endpoint => endpoint.Template), paths);
        Assert.Contains(page.FindAll(".dev-send"), button => button.GetAttribute("aria-label") == "Send GET /api/v1/services/grafana");
        Assert.DoesNotContain("private-thing", page.Markup);
    }

    [Fact]
    public void Shows_the_base_url_and_the_configured_rate_limit()
    {
        var page = Render<Developers>();

        Assert.Equal("http://localhost/api/v1", page.Find(".dev-facts code").TextContent);
        Assert.Contains("42 / minute", page.Find(".dev-facts").TextContent);
        Assert.Contains("curl -s http://localhost/api/v1/services", page.Find(".dev-code pre").TextContent);
    }

    [Fact]
    public void Sending_a_request_shows_the_live_answer()
    {
        JSInterop.Setup<ApiResult>("hanysApi.send", "/api/v1/status").SetResult(Answer(200, "{\n  \"data\": { \"status\": \"Healthy\" }\n}"));
        var page = Render<Developers>();

        page.Find("button[aria-label='Send GET /api/v1/status']").Click();

        var result = page.WaitForElement(".dev-result");
        Assert.Contains("200 OK", result.QuerySelector(".dev-status")!.TextContent);
        Assert.Contains("is-ok", result.QuerySelector(".dev-status")!.ClassName);
        Assert.Contains("37 ms", result.TextContent);
        Assert.Contains("\"Healthy\"", result.QuerySelector("pre")!.TextContent);
    }

    [Fact]
    public void Error_examples_show_problem_details()
    {
        JSInterop.Setup<ApiResult>("hanysApi.send", "/api/v1/status?verbose=true")
            .SetResult(Answer(400, "{ \"code\": \"validation_failed\" }"));
        var page = Render<Developers>();

        page.FindAll(".dev-error-buttons button").Single(button => button.TextContent.Contains("Unknown parameter")).Click();

        var status = page.WaitForElement(".dev-errors .dev-status");
        Assert.Contains("400", status.TextContent);
        Assert.Contains("is-warn", status.ClassName);
        Assert.Contains("validation_failed", page.Find(".dev-errors pre").TextContent);
    }

    [Fact]
    public void A_response_can_be_closed()
    {
        JSInterop.Setup<ApiResult>("hanysApi.send", "/api/v1/status").SetResult(Answer(200));
        JSInterop.Setup<ApiResult>("hanysApi.send", "/api/v1/status?verbose=true").SetResult(Answer(400));
        var page = Render<Developers>();

        page.Find("button[aria-label='Send GET /api/v1/status']").Click();
        page.FindAll(".dev-error-buttons button").Single(button => button.TextContent.Contains("Unknown parameter")).Click();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll(".dev-result").Count));

        page.Find("button[aria-label='Close response for GET /api/v1/status']").Click();
        Assert.Single(page.FindAll(".dev-result"));
        page.Find("button[aria-label='Close response for GET /api/v1/status?verbose=true']").Click();

        Assert.Empty(page.FindAll(".dev-result"));
    }

    [Fact]
    public void A_long_answer_links_to_the_full_response()
    {
        JSInterop.Setup<ApiResult>("hanysApi.send", "/api/v1/repositories").SetResult(Answer(200) with { Truncated = true });
        var page = Render<Developers>();

        page.Find("button[aria-label='Send GET /api/v1/repositories']").Click();

        Assert.Equal("/api/v1/repositories", page.WaitForElement(".dev-truncated a").GetAttribute("href"));
    }

    [Fact]
    public void Tabs_switch_the_code_sample_and_copy_copies_it()
    {
        var copy = JSInterop.Setup<bool>("hanysApi.copy", _ => true).SetResult(true);
        var page = Render<Developers>();

        page.Find("#tab-csharp").Click();
        page.Find(".dev-copy").Click();

        Assert.Equal("true", page.Find("#tab-csharp").GetAttribute("aria-selected"));
        Assert.Contains("ReadFromJsonAsync", page.Find("#panel-csharp").TextContent);
        Assert.Contains("ReadFromJsonAsync", (string)copy.Invocations.Single().Arguments[0]!);
        Assert.Equal("Copied ✓", page.Find(".dev-copy").TextContent);
    }

    [Fact]
    public void Every_code_sample_calls_an_absolute_api_url()
    {
        foreach (var sample in ApiExamples.CodeSamples("https://example.com/"))
        {
            Assert.Contains("https://example.com/api/v1/services", sample.Code);
            Assert.DoesNotContain("//api", sample.Code);
        }
    }
}

/// <summary>The page must list what the API really serves: a new endpoint needs a line on the page.</summary>
public sealed class DevelopersPageMatchesApiTests
{
    [Fact]
    public async Task The_page_lists_every_endpoint_in_the_openapi_document()
    {
        await using var factory = ApiFactory.Create();
        var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/api/openapi/v1.json"));
        var served = document.RootElement.GetProperty("paths").EnumerateObject().Select(path => path.Name).ToHashSet();
        var listed = ApiExamples.Endpoints("x").Select(endpoint => endpoint.Template.Split('?')[0]).ToHashSet();

        // Mentioned in the projects line rather than listed on its own.
        listed.Add("/api/v1/projects/{slug}");

        Assert.Equal(served.Order(), listed.Order());
    }
}
