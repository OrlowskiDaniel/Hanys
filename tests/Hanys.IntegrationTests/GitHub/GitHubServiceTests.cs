using System.Globalization;
using System.Net;
using System.Text;
using Hanys.Application.Common;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Infrastructure.GitHub;
using Hanys.IntegrationTests.Monitoring;
using Microsoft.Extensions.Options;

namespace Hanys.IntegrationTests.GitHub;

/// <summary>
/// The GitHub client end to end through the real HttpClient, headers and resilience pipeline;
/// only the network is stubbed. Response bodies follow the shapes in GitHub's REST docs.
/// </summary>
public sealed class GitHubServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static string Repo(string name, bool isPrivate = false, string? language = "C#", string? description = "A project.") => $$"""
        {
          "id": {{(uint)name.GetHashCode() + 1L}}, "name": "{{name}}", "full_name": "octo-dev/{{name}}",
          "description": {{(description is null ? "null" : $"\"{description}\"")}},
          "html_url": "https://github.com/octo-dev/{{name}}", "homepage": "",
          "language": {{(language is null ? "null" : $"\"{language}\"")}},
          "topics": ["dotnet", "homelab"], "private": {{(isPrivate ? "true" : "false")}},
          "fork": false, "archived": false, "default_branch": "main",
          "stargazers_count": 7, "forks_count": 2, "open_issues_count": 1, "size": 1234,
          "created_at": "2025-01-02T03:04:05Z", "updated_at": "2026-11-30T10:00:00Z", "pushed_at": "2026-11-30T09:00:00Z"
        }
        """;

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        StubPrometheusHandler.Json(json, status);

    private static StubPrometheusHandler Responding(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new((request, _, _) => Task.FromResult(respond(request)));

    private static StubPrometheusHandler Always(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        Responding(_ => Json(json, status));

    private static HttpResponseMessage WithRateLimit(HttpResponseMessage response, int remaining, DateTimeOffset reset, int limit = 5000)
    {
        response.Headers.Add("x-ratelimit-limit", limit.ToString(CultureInfo.InvariantCulture));
        response.Headers.Add("x-ratelimit-remaining", remaining.ToString(CultureInfo.InvariantCulture));
        response.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        response.Headers.Add("x-ratelimit-resource", "core");
        return response;
    }

    // ---- Configuration and authentication ---------------------------------------------------

    [Fact]
    public async Task Without_a_username_nothing_is_sent()
    {
        var stub = Always("[]");
        await using var host = GitHubServiceFactory.Create(stub, new Dictionary<string, string?> { ["GitHub:Username"] = "" });

        var result = await host.GitHub.GetPublicRepositoriesAsync();

        Assert.Equal(GitHubErrors.NotConfigured, result.Error);
        Assert.Equal(0, stub.Attempts);
    }

    [Fact]
    public async Task Requests_carry_GitHubs_required_headers_and_the_token()
    {
        var stub = Always("[]");
        await using var host = GitHubServiceFactory.Create(stub);

        await host.GitHub.GetPublicRepositoriesAsync();

        var request = Assert.Single(stub.Requests);
        Assert.Equal("https://api.github.test/users/octo-dev/repos?type=owner&sort=pushed&per_page=100", request.RequestUri!.AbsoluteUri);
        Assert.Contains("application/vnd.github+json", request.Headers.Accept.ToString());
        Assert.Equal("2022-11-28", request.Headers.GetValues("X-GitHub-Api-Version").Single());
        Assert.False(string.IsNullOrEmpty(request.Headers.UserAgent.ToString()));
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(GitHubServiceFactory.Token, request.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task Without_a_token_requests_are_anonymous()
    {
        var stub = Always("[]");
        await using var host = GitHubServiceFactory.Create(stub, new Dictionary<string, string?> { ["GitHub:Token"] = null });

        Assert.True((await host.GitHub.GetPublicRepositoriesAsync()).IsSuccess);
        Assert.Null(Assert.Single(stub.Requests).Headers.Authorization);
    }

    [Theory]
    [InlineData("GitHub:Username", "-bad-")]
    [InlineData("GitHub:Username", "has space")]
    [InlineData("GitHub:Token", " padded ")]
    [InlineData("GitHub:ApiBaseUrl", "http://api.github.test")] // a token must not travel over http
    [InlineData("GitHub:MaxRetryAttempts", "0")]
    public void Invalid_settings_are_rejected(string key, string value)
    {
        var exception = Assert.Throws<OptionsValidationException>(
            () => GitHubServiceFactory.Create(Always("[]"), new Dictionary<string, string?> { [key] = value }));

        Assert.Equal(typeof(GitHubOptions), exception.OptionsType);
    }

    [Fact]
    public async Task A_rejected_token_is_reported_without_GitHubs_text()
    {
        var stub = Always("""{"message":"Bad credentials","documentation_url":"https://docs.github.com/rest"}""", HttpStatusCode.Unauthorized);
        await using var host = GitHubServiceFactory.Create(stub);

        var result = await host.GitHub.GetPublicRepositoriesAsync();

        Assert.Equal(GitHubErrors.Unauthorized, result.Error);
        Assert.DoesNotContain("Bad credentials", result.Error!.Message);
        Assert.Equal(1, stub.Attempts); // not retried
    }

    // ---- Repositories -----------------------------------------------------------------------

    [Fact]
    public async Task Public_repositories_are_mapped_with_description_language_and_statistics()
    {
        await using var host = GitHubServiceFactory.Create(Always($"[{Repo("hanys")}, {Repo("notes", description: "  ", language: null)}]"));

        var repositories = (await host.GitHub.GetPublicRepositoriesAsync()).Value;

        Assert.Equal(2, repositories.Count);
        var hanys = repositories[0];
        Assert.Equal("hanys", hanys.Name);
        Assert.True(hanys.Id > 0);
        Assert.Equal("octo-dev/hanys", hanys.FullName);
        Assert.Equal("A project.", hanys.Description);
        Assert.Equal("C#", hanys.PrimaryLanguage);
        Assert.Equal(["dotnet", "homelab"], hanys.Topics);
        Assert.Equal(new GitHubRepositoryStatistics(Stars: 7, Forks: 2, OpenIssues: 1, SizeKilobytes: 1234), hanys.Statistics);
        Assert.Equal(new Uri("https://github.com/octo-dev/hanys"), hanys.HtmlUrl);
        Assert.Null(hanys.Homepage); // "" from GitHub
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), hanys.PushedAtUtc);

        Assert.Null(repositories[1].Description);
        Assert.Null(repositories[1].PrimaryLanguage);
    }

    [Fact]
    public async Task Private_repositories_are_never_returned()
    {
        await using var host = GitHubServiceFactory.Create(Always($"[{Repo("public")}, {Repo("secret", isPrivate: true)}]"));

        var repositories = (await host.GitHub.GetPublicRepositoriesAsync()).Value;

        Assert.Equal("public", Assert.Single(repositories).Name);
    }

    [Fact]
    public async Task All_pages_are_followed()
    {
        var stub = Responding(request =>
        {
            if (request.RequestUri!.Query.Contains("page=2"))
            {
                return Json($"[{Repo("second")}]");
            }

            var first = Json($"[{Repo("first")}]");
            first.Headers.Add("Link",
                """<https://api.github.test/user/1/repos?per_page=100&page=2>; rel="next", <https://api.github.test/user/1/repos?per_page=100&page=2>; rel="last" """);
            return first;
        });
        await using var host = GitHubServiceFactory.Create(stub);

        var repositories = (await host.GitHub.GetPublicRepositoriesAsync()).Value;

        Assert.Equal(["first", "second"], repositories.Select(repository => repository.Name));
        Assert.Equal(2, stub.Attempts);
    }

    [Fact]
    public async Task A_pagination_link_to_another_host_is_not_followed()
    {
        var stub = Responding(_ =>
        {
            var response = Json($"[{Repo("first")}]");
            response.Headers.Add("Link", """<https://evil.test/steal?page=2>; rel="next" """);
            return response;
        });
        await using var host = GitHubServiceFactory.Create(stub);

        var result = await host.GitHub.GetPublicRepositoriesAsync();

        Assert.Equal(GitHubErrors.Unavailable, result.Error);
        Assert.All(stub.Requests, request => Assert.Equal("api.github.test", request.RequestUri!.Host));
    }

    [Fact]
    public async Task An_unknown_user_is_not_found()
    {
        await using var host = GitHubServiceFactory.Create(Always("""{"message":"Not Found"}""", HttpStatusCode.NotFound));

        var result = await host.GitHub.GetPublicRepositoriesAsync();

        Assert.Equal(GitHubErrors.NotFound, result.Error);
        Assert.Equal(ErrorType.NotFound, result.Error!.Type);
    }

    // ---- Pinned repositories (GraphQL) ------------------------------------------------------

    [Fact]
    public async Task Pinned_repositories_come_from_GraphQL_in_pinned_order()
    {
        var stub = Always("""
            {"data":{"user":{"pinnedItems":{"nodes":[
              {"nameWithOwner":"octo-dev/hanys"},{"nameWithOwner":"someone-else/library"}]}}}}
            """);
        await using var host = GitHubServiceFactory.Create(stub);

        var pinned = (await host.GitHub.GetPinnedRepositoriesAsync()).Value;

        Assert.Equal(["octo-dev/hanys", "someone-else/library"], pinned);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.github.test/graphql", request.RequestUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Pinned_repositories_need_a_token()
    {
        var stub = Always("{}");
        await using var host = GitHubServiceFactory.Create(stub, new Dictionary<string, string?> { ["GitHub:Token"] = "" });

        Assert.Equal(GitHubErrors.PinnedNotSupported, (await host.GitHub.GetPinnedRepositoriesAsync()).Error);
        Assert.Equal(0, stub.Attempts);
    }

    [Fact]
    public async Task GraphQL_errors_are_mapped()
    {
        await using var host = GitHubServiceFactory.Create(Always("""
            {"data":{"user":null},"errors":[{"type":"NOT_FOUND","message":"Could not resolve to a User with the login of 'octo-dev'."}]}
            """));

        Assert.Equal(GitHubErrors.NotFound, (await host.GitHub.GetPinnedRepositoriesAsync()).Error);
    }

    [Fact]
    public async Task A_GraphQL_rate_limit_blocks_only_GraphQL()
    {
        var stub = Responding(request => request.Method == HttpMethod.Post
            ? Json("""{"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded"}]}""")
            : Json("[]"));
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Equal("github.rate_limited", (await host.GitHub.GetPinnedRepositoriesAsync()).Error!.Code);
        Assert.Equal("github.rate_limited", (await host.GitHub.GetPinnedRepositoriesAsync()).Error!.Code);
        Assert.True((await host.GitHub.GetPublicRepositoriesAsync()).IsSuccess); // REST has its own bucket
        Assert.Equal(2, stub.Attempts);
    }

    // ---- Languages, commits and activity ----------------------------------------------------

    [Fact]
    public async Task Languages_are_ordered_by_share()
    {
        var stub = Always("""{"HTML":2500,"C#":7000,"CSS":500}""");
        await using var host = GitHubServiceFactory.Create(stub);

        var languages = (await host.GitHub.GetLanguagesAsync("hanys")).Value;

        Assert.Equal(
            [new GitHubLanguageShare("C#", 7000, 70.0), new GitHubLanguageShare("HTML", 2500, 25.0), new GitHubLanguageShare("CSS", 500, 5.0)],
            languages);
        Assert.Equal("/repos/octo-dev/hanys/languages", Assert.Single(stub.Requests).RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task An_empty_repository_has_no_languages()
    {
        await using var host = GitHubServiceFactory.Create(Always("{}"));

        Assert.Empty((await host.GitHub.GetLanguagesAsync("empty")).Value);
    }

    [Fact]
    public async Task Recent_commits_keep_the_first_line_of_the_message()
    {
        var stub = Always("""
            [{"sha":"abc123","html_url":"https://github.com/octo-dev/hanys/commit/abc123",
              "commit":{"message":"Add GitHub client\n\nLonger body.",
                        "author":{"name":"Octo Dev","date":"2026-11-30T08:00:00Z"},
                        "committer":{"name":"GitHub","date":"2026-11-30T09:00:00Z"}},
              "author":{"login":"octo-dev"}},
             {"sha":"def456","html_url":"https://github.com/octo-dev/hanys/commit/def456",
              "commit":{"message":"Initial commit","author":{"name":"Someone","date":"2026-11-01T08:00:00Z"},"committer":null},
              "author":null}]
            """);
        await using var host = GitHubServiceFactory.Create(stub);

        var commits = (await host.GitHub.GetRecentCommitsAsync("hanys", count: 5)).Value;

        Assert.Equal(new GitHubCommit("abc123", "Add GitHub client", "Octo Dev", "octo-dev",
            new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero), new Uri("https://github.com/octo-dev/hanys/commit/abc123")), commits[0]);
        Assert.Null(commits[1].AuthorLogin);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero), commits[1].CommittedAtUtc);
        Assert.Equal("?per_page=5", Assert.Single(stub.Requests).RequestUri!.Query);
    }

    [Fact]
    public async Task An_empty_repository_has_no_commits()
    {
        await using var host = GitHubServiceFactory.Create(Always("""{"message":"Git Repository is empty."}""", HttpStatusCode.Conflict));

        Assert.Empty((await host.GitHub.GetRecentCommitsAsync("empty")).Value);
    }

    [Fact]
    public async Task Commit_activity_is_weekly_and_oldest_first()
    {
        // Weeks are unix seconds at midnight UTC; listed newest first to check the ordering.
        await using var host = GitHubServiceFactory.Create(Always("""
            [{"days":[0,1,2,0,0,0,0],"total":3,"week":1764374400},{"days":[0,0,0,0,0,0,1],"total":1,"week":1763769600}]
            """));

        var weeks = (await host.GitHub.GetCommitActivityAsync("hanys")).Value;

        Assert.Equal([new GitHubWeeklyCommits(new DateOnly(2025, 11, 22), 1), new GitHubWeeklyCommits(new DateOnly(2025, 11, 29), 3)], weeks);
    }

    [Fact]
    public async Task Commit_activity_still_being_computed_is_reported_as_pending()
    {
        await using var host = GitHubServiceFactory.Create(Always("{}", HttpStatusCode.Accepted));

        Assert.Equal(GitHubErrors.StatisticsPending, (await host.GitHub.GetCommitActivityAsync("hanys")).Error);
    }

    [Fact]
    public async Task Commit_activity_of_an_empty_repository_is_empty()
    {
        await using var host = GitHubServiceFactory.Create(Responding(_ => new HttpResponseMessage(HttpStatusCode.NoContent)));

        Assert.Empty((await host.GitHub.GetCommitActivityAsync("empty")).Value);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("repo?x=1")]
    [InlineData("")]
    public async Task Repository_names_that_would_change_the_URL_are_rejected(string name)
    {
        var stub = Always("{}");
        await using var host = GitHubServiceFactory.Create(stub);

        await Assert.ThrowsAsync<ArgumentException>(() => host.GitHub.GetLanguagesAsync(name));
        Assert.Equal(0, stub.Attempts);
    }

    // ---- Error handling ---------------------------------------------------------------------

    [Fact]
    public async Task Server_errors_are_retried_then_reported_as_unavailable()
    {
        var stub = Always("""{"message":"Server Error"}""", HttpStatusCode.BadGateway);
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Equal(GitHubErrors.Unavailable, (await host.GitHub.GetPublicRepositoriesAsync()).Error);
        Assert.Equal(3, stub.Attempts); // 1 + 2 retries
    }

    [Fact]
    public async Task A_transient_failure_recovers_on_retry()
    {
        var stub = new StubPrometheusHandler((_, attempt, _) =>
            attempt == 1 ? throw new HttpRequestException("connection reset") : Task.FromResult(Json($"[{Repo("hanys")}]")));
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Single((await host.GitHub.GetPublicRepositoriesAsync()).Value);
        Assert.Equal(2, stub.Attempts);
    }

    [Fact]
    public async Task Unreachable_GitHub_is_unavailable()
    {
        var stub = new StubPrometheusHandler((_, _, _) => throw new HttpRequestException("No such host is known."));
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Equal(GitHubErrors.Unavailable, (await host.GitHub.GetPublicRepositoriesAsync()).Error);
    }

    [Theory]
    [InlineData("<html>Unicorn!</html>")]
    [InlineData("""{"not":"an array"}""")]
    [InlineData("null")]
    public async Task Unexpected_bodies_are_unavailable(string body)
    {
        await using var host = GitHubServiceFactory.Create(Responding(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }));

        Assert.Equal(GitHubErrors.Unavailable, (await host.GitHub.GetPublicRepositoriesAsync()).Error);
    }

    [Fact]
    public async Task A_plain_403_is_forbidden_not_a_rate_limit()
    {
        var stub = Always("""{"message":"Resource not accessible by personal access token"}""", HttpStatusCode.Forbidden);
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Equal(GitHubErrors.Forbidden, (await host.GitHub.GetLanguagesAsync("hanys")).Error);
        Assert.Equal(GitHubErrors.Forbidden, (await host.GitHub.GetLanguagesAsync("hanys")).Error);
        Assert.Equal(2, stub.Attempts); // not blocked afterwards
    }

    [Fact]
    public async Task Cancellation_by_the_caller_propagates()
    {
        var stub = new StubPrometheusHandler(async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Json("[]");
        });
        await using var host = GitHubServiceFactory.Create(stub);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.GitHub.GetPublicRepositoriesAsync(cancellation.Token));
    }

    // ---- Rate limits ------------------------------------------------------------------------

    [Fact]
    public async Task The_current_rate_limit_is_tracked()
    {
        var reset = Now.AddMinutes(30);
        await using var host = GitHubServiceFactory.Create(Responding(_ => WithRateLimit(Json("[]"), remaining: 4321, reset)));

        Assert.Null(host.GitHub.CurrentRateLimit);
        await host.GitHub.GetPublicRepositoriesAsync();

        Assert.Equal(new GitHubRateLimit("core", 5000, 4321, reset), host.GitHub.CurrentRateLimit);
    }

    [Fact]
    public async Task A_used_up_limit_stops_requests_until_it_resets()
    {
        var reset = Now.AddMinutes(20);
        var stub = Responding(_ => WithRateLimit(
            Json("""{"message":"API rate limit exceeded for user ID 1."}""", HttpStatusCode.Forbidden), remaining: 0, reset));
        await using var host = GitHubServiceFactory.Create(stub);

        var first = await host.GitHub.GetPublicRepositoriesAsync();
        var second = await host.GitHub.GetLanguagesAsync("hanys");

        Assert.Equal(GitHubErrors.RateLimited(reset), first.Error);
        Assert.Equal(GitHubErrors.RateLimited(reset), second.Error);
        Assert.Equal(1, stub.Attempts); // the second call never reached GitHub

        host.Clock.Advance(TimeSpan.FromMinutes(21));
        await host.GitHub.GetLanguagesAsync("hanys");
        Assert.Equal(2, stub.Attempts);
    }

    [Fact]
    public async Task Requests_stop_at_the_reserve_before_the_limit_is_used_up()
    {
        var reset = Now.AddMinutes(10);
        var stub = Responding(_ => WithRateLimit(Json("[]"), remaining: 5, reset, limit: 60));
        await using var host = GitHubServiceFactory.Create(stub); // RateLimitReserve defaults to 5

        Assert.True((await host.GitHub.GetPublicRepositoriesAsync()).IsSuccess);
        Assert.Equal(GitHubErrors.RateLimited(reset), (await host.GitHub.GetPublicRepositoriesAsync()).Error);
        Assert.Equal(1, stub.Attempts);
    }

    [Fact]
    public async Task A_secondary_limit_honours_retry_after_and_is_not_retried()
    {
        var stub = Responding(_ =>
        {
            var response = Json("""{"message":"You have exceeded a secondary rate limit."}""", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return response;
        });
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Equal(GitHubErrors.RateLimited(Now.AddSeconds(90)), (await host.GitHub.GetPublicRepositoriesAsync()).Error);
        Assert.Equal(1, stub.Attempts);

        host.Clock.Advance(TimeSpan.FromSeconds(60));
        await host.GitHub.GetPublicRepositoriesAsync();
        Assert.Equal(1, stub.Attempts);

        host.Clock.Advance(TimeSpan.FromSeconds(31));
        await host.GitHub.GetPublicRepositoriesAsync();
        Assert.Equal(2, stub.Attempts);
    }

    [Fact]
    public async Task A_secondary_limit_without_headers_waits_a_minute()
    {
        var stub = Always("""{"message":"You have exceeded a secondary rate limit. Please wait a few minutes."}""", HttpStatusCode.Forbidden);
        await using var host = GitHubServiceFactory.Create(stub);

        Assert.Equal(GitHubErrors.RateLimited(Now.AddMinutes(1)), (await host.GitHub.GetPublicRepositoriesAsync()).Error);
    }

    [Fact]
    public async Task Rate_limits_do_not_open_the_circuit_breaker()
    {
        var calls = 0;
        var stub = Responding(_ => Interlocked.Increment(ref calls) <= 10
            ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(1)) } }
            : Json("[]"));
        await using var host = GitHubServiceFactory.Create(stub);

        for (var i = 0; i < 10; i++)
        {
            await host.GitHub.GetPublicRepositoriesAsync();
            host.Clock.Advance(TimeSpan.FromSeconds(2));
        }

        Assert.True((await host.GitHub.GetPublicRepositoriesAsync()).IsSuccess);
    }

    // ---- Conditional requests ---------------------------------------------------------------

    [Fact]
    public async Task Unchanged_resources_are_served_from_the_ETag_cache()
    {
        var stub = Responding(request =>
        {
            if (request.Headers.IfNoneMatch.Any(tag => tag.Tag == "\"v1\""))
            {
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            }

            var response = Json($"[{Repo("hanys")}]");
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            return response;
        });
        await using var host = GitHubServiceFactory.Create(stub);

        var first = (await host.GitHub.GetPublicRepositoriesAsync()).Value;
        var second = (await host.GitHub.GetPublicRepositoriesAsync()).Value;

        Assert.Equivalent(first.Single(), second.Single(), strict: true);
        Assert.Equal(2, stub.Attempts);
        Assert.Contains(stub.Requests.Last().Headers.IfNoneMatch, tag => tag.Tag == "\"v1\"");
    }
}
