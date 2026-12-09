using System.Globalization;
using System.Net;
using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Infrastructure.BackgroundJobs;
using Hanys.Infrastructure.GitHub;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Monitoring;
using Hanys.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.IntegrationTests.GitHub;

/// <summary>
/// The synchronization engine end to end: real GitHub client (network stubbed), real
/// synchronizer, real EF Core against PostgreSQL, real HybridCache.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class GitHubSyncTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly FakeGitHubApi _api = new();
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _services = postgres.CreateServices(configure: services =>
        {
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Hanys"] = postgres.ConnectionString,
                ["Database:ApplyMigrationsOnStartup"] = "true",
                ["GitHub:Username"] = "octo-dev",
                ["GitHub:Token"] = "test-token",
                ["GitHub:ApiBaseUrl"] = "https://api.github.test",
                ["GitHub:Sync:StartupDelay"] = "00:00:10",
            }).Build());
            services.AddSingleton<TimeProvider>(_time);
            services.AddHttpClient<GitHubClient>().ConfigurePrimaryHttpMessageHandler(() => _api.Handler);
            services.PostConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);
        });
        await _services.InitializeDatabaseAsync();

        // Each test starts from empty tables; the container is shared by the collection.
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.RepositorySyncRuns.ExecuteDeleteAsync();
        await db.SourceRepositories.ExecuteDeleteAsync();
    }

    public async Task DisposeAsync() => await _services.DisposeAsync();

    private async Task<GitHubSyncResult> SyncAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<GitHubSynchronizer>().SyncAsync(CancellationToken.None);
    }

    private async Task<T> QueryAsync<T>(Func<IRepositoryQueries, Task<T>> query)
    {
        await using var scope = _services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<IRepositoryQueries>());
    }

    private async Task<List<SourceRepository>> StoredAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().SourceRepositories.AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task A_sync_stores_repositories_with_all_their_details()
    {
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys"), FakeGitHubApi.Repo(102, "notes", pushed: "2026-10-01T00:00:00Z")];
        _api.Pinned = ["octo-dev/notes"];

        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Succeeded, result.Outcome);
        Assert.Equal(2, result.Counts.Added);
        Assert.Equal(2, result.Counts.DetailsRefreshed);

        // Everything survives the round trip through PostgreSQL (text[] and jsonb columns included).
        var hanys = (await StoredAsync()).Single(repository => repository.Name == "hanys");
        Assert.Equal(101, hanys.GitHubId);
        Assert.Equal(["dotnet", "homelab"], hanys.Topics);
        Assert.Equal([("C#", 75.0), ("CSS", 25.0)], hanys.Languages.Select(language => (language.Name, language.Percentage)));
        var commit = Assert.Single(hanys.RecentCommits);
        Assert.Equal(("abc1234", "Add sync", "octo-dev"), (commit.Sha, commit.Message, commit.AuthorLogin));
        Assert.Equal([new WeeklyCommitCount(new DateOnly(2025, 11, 29), 3)], hanys.CommitActivity);
        Assert.Equal(Start, hanys.DetailsSyncedAtUtc);

        // Read side: pinned first.
        var listed = await QueryAsync(queries => queries.GetRepositoriesAsync());
        Assert.Equal(["notes", "hanys"], listed.Select(repository => repository.Name));
        Assert.Equal(1, listed[0].PinnedPosition);
    }

    [Fact]
    public async Task Later_syncs_update_in_place_and_skip_unchanged_details()
    {
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys")];
        await SyncAsync();
        var detailRequests = _api.DetailRequests;

        _time.Advance(TimeSpan.FromHours(1));
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys", stars: 9)];
        var result = await SyncAsync();

        Assert.Equal((0, 1, 0), (result.Counts.Added, result.Counts.Updated, result.Counts.DetailsRefreshed));
        Assert.Equal(detailRequests, _api.DetailRequests); // not pushed since: no detail requests
        Assert.Equal(9, Assert.Single(await StoredAsync()).Stars);
    }

    [Fact]
    public async Task The_cached_list_is_refreshed_by_the_next_sync()
    {
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys")];
        await SyncAsync();
        Assert.Single(await QueryAsync(queries => queries.GetRepositoriesAsync()));

        _api.Repos = [FakeGitHubApi.Repo(101, "hanys"), FakeGitHubApi.Repo(102, "new-one")];
        await SyncAsync();

        Assert.Equal(2, (await QueryAsync(queries => queries.GetRepositoriesAsync())).Count);
    }

    [Fact]
    public async Task A_rate_limited_run_is_partial_and_recorded_with_the_remaining_limit()
    {
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys")];
        _api.RateLimitDetails = true;

        var result = await SyncAsync();

        Assert.Equal(RepositorySyncOutcome.Partial, result.Outcome);
        Assert.Equal("github.rate_limited", result.ErrorCode);
        Assert.NotNull(result.RetryAtUtc);

        var status = await QueryAsync(queries => queries.GetSyncStatusAsync());
        Assert.Equal("Partial", status.LastRun!.Outcome);
        Assert.Equal(0, status.LastRun.RateLimitRemaining);
        Assert.Equal(1, status.RepositoryCount);
    }

    [Fact]
    public async Task Run_history_is_pruned_to_the_limit()
    {
        _api.Repos = [];
        await using (var scope = _services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IRepositorySyncRunRepository>();
            for (var i = 0; i < 5; i++)
            {
                runs.Add(RepositorySyncRun.Record(Start.AddMinutes(i), Start.AddMinutes(i), RepositorySyncOutcome.Succeeded,
                    RepositorySyncCounts.None, null, null));
            }

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            Assert.Equal(3, await runs.DeleteAllButLatestAsync(2));
            Assert.Equal(Start.AddMinutes(4), (await runs.GetLatestAsync())!.StartedAtUtc);
        }
    }

    [Fact]
    public async Task The_background_service_syncs_after_the_startup_delay_and_schedules_the_next_run()
    {
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys")];
        var service = _services.GetServices<IHostedService>().OfType<GitHubSyncBackgroundService>().Single();
        var state = _services.GetRequiredService<GitHubSyncState>();

        await service.StartAsync(CancellationToken.None);
        try
        {
            // ExecuteAsync starts on the thread pool, so step the clock until its startup delay
            // has been registered and fired, rather than advancing once and racing it.
            await WaitForAsync(() =>
            {
                if (_api.ListRequests > 0)
                {
                    return (object)true;
                }

                _time.Advance(TimeSpan.FromSeconds(1));
                return null;
            });
            Assert.True(_time.GetUtcNow() - Start >= TimeSpan.FromSeconds(10));

            var snapshot = await WaitForAsync(() => state.Snapshot() is { NextRunAtUtc: not null } s ? s : null);
            Assert.Equal(RepositorySyncOutcome.Succeeded, snapshot.LastResult!.Outcome);
            Assert.Equal(TimeSpan.FromHours(1), snapshot.NextRunAtUtc - snapshot.LastResult.FinishedAtUtc);
            Assert.Single(await StoredAsync());
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_manual_request_runs_a_sync_without_waiting_for_the_schedule()
    {
        _api.Repos = [FakeGitHubApi.Repo(101, "hanys")];
        var service = _services.GetServices<IHostedService>().OfType<GitHubSyncBackgroundService>().Single();
        var state = _services.GetRequiredService<GitHubSyncState>();

        await service.StartAsync(CancellationToken.None);
        try
        {
            Assert.True(await WaitForAsync(() => state.IsSchedulerActive ? (object)true : null) is true);

            // Asked during the startup delay: runs at once instead of after it.
            Assert.Equal(ManualSyncRequest.Accepted, state.RequestRun(_time.GetUtcNow()));
            await WaitForAsync(() => state.Snapshot() is { NextRunAtUtc: not null } s ? s : null);
            Assert.Equal(1, _api.ListRequests);
            Assert.True(_time.GetUtcNow() - Start < TimeSpan.FromSeconds(10));

            // And again between scheduled runs, once the cooldown has passed.
            _time.Advance(GitHubSyncState.ManualRunCooldown);
            Assert.Equal(ManualSyncRequest.Accepted, state.RequestRun(_time.GetUtcNow()));
            await WaitForAsync(() => _api.ListRequests == 2 && !state.Snapshot().IsRunning && state.Snapshot().NextRunAtUtc is not null ? (object)true : null);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.False(state.IsSchedulerActive);
    }

    private static async Task<T> WaitForAsync<T>(Func<T?> probe) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (probe() is { } value)
            {
                return value;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The condition was not met in time.");
    }

    /// <summary>A scripted GitHub API behind the real client.</summary>
    private sealed class FakeGitHubApi
    {
        private int _listRequests;
        private int _detailRequests;

        public FakeGitHubApi() =>
            Handler = new StubPrometheusHandler((request, _, _) => Task.FromResult(Respond(request)));

        public StubPrometheusHandler Handler { get; }

        public List<string> Repos { get; set; } = [];

        public List<string> Pinned { get; set; } = [];

        public bool RateLimitDetails { get; set; }

        public int ListRequests => Volatile.Read(ref _listRequests);

        public int DetailRequests => Volatile.Read(ref _detailRequests);

        public static string Repo(long id, string name, int stars = 1, string pushed = "2026-11-30T09:00:00Z") => $$"""
            {"id":{{id}},"name":"{{name}}","full_name":"octo-dev/{{name}}","description":"About {{name}}",
             "html_url":"https://github.com/octo-dev/{{name}}","homepage":null,"language":"C#","topics":["dotnet","homelab"],
             "private":false,"fork":false,"archived":false,"default_branch":"main","stargazers_count":{{stars}},
             "forks_count":0,"open_issues_count":0,"size":10,"created_at":"2025-01-01T00:00:00Z",
             "updated_at":"2026-11-30T09:00:00Z","pushed_at":"{{pushed}}"}
            """;

        private HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;

            if (request.Method == HttpMethod.Post)
            {
                var nodes = string.Join(",", Pinned.Select(name => $$"""{"nameWithOwner":"{{name}}"}"""));
                return StubPrometheusHandler.Json("""{"data":{"user":{"pinnedItems":{"nodes":[""" + nodes + "]}}}}");
            }

            if (path.StartsWith("/users/", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _listRequests);
                return WithLimit(StubPrometheusHandler.Json("[" + string.Join(",", Repos) + "]"), remaining: 4000);
            }

            Interlocked.Increment(ref _detailRequests);
            if (RateLimitDetails)
            {
                return WithLimit(StubPrometheusHandler.Json("""{"message":"API rate limit exceeded"}""", HttpStatusCode.Forbidden), remaining: 0);
            }

            if (path.EndsWith("/languages", StringComparison.Ordinal))
            {
                return StubPrometheusHandler.Json("""{"C#":750,"CSS":250}""");
            }

            if (path.EndsWith("/commits", StringComparison.Ordinal))
            {
                return StubPrometheusHandler.Json("""
                    [{"sha":"abc1234","html_url":"https://github.com/octo-dev/x/commit/abc1234",
                      "commit":{"message":"Add sync\n\nBody","author":{"name":"Octo","date":"2026-11-30T08:00:00Z"},
                                "committer":{"name":"Octo","date":"2026-11-30T08:00:00Z"}},"author":{"login":"octo-dev"}}]
                    """);
            }

            return StubPrometheusHandler.Json("""[{"total":3,"week":1764374400,"days":[0,0,1,2,0,0,0]}]""");
        }

        private static HttpResponseMessage WithLimit(HttpResponseMessage response, int remaining)
        {
            response.Headers.Add("x-ratelimit-limit", "5000");
            response.Headers.Add("x-ratelimit-remaining", remaining.ToString(CultureInfo.InvariantCulture));
            response.Headers.Add("x-ratelimit-reset", new DateTimeOffset(2026, 12, 1, 13, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            response.Headers.Add("x-ratelimit-resource", "core");
            return response;
        }
    }
}
