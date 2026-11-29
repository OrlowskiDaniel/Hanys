using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Contracts.Requests;
using Hanys.Domain.Enums;
using Hanys.Infrastructure.BackgroundJobs;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hanys.IntegrationTests.ServiceHealth;

/// <summary>
/// The real background service, real probes against real endpoints, and real PostgreSQL:
/// definitions are synced, checks run independently, and transitions land in history.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ServiceHealthEndToEndTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly FakeServiceServer _server = new();
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private ServiceProvider _services = null!;
    private IHostedService _checks = null!;

    private string Slug(string name) => $"{name}-{_suffix}";

    public async Task InitializeAsync()
    {
        await _server.InitializeAsync();
        _services = postgres.CreateServices(configure: services => services.Configure<ServiceCheckOptions>(options =>
        {
            options.Services =
            [
                // Listed first so it isn't delayed by the start-up stagger.
                new() { Slug = Slug("healthy"), Name = "Healthy", Url = _server.Url("/ok"), Public = true,
                        Interval = TimeSpan.FromSeconds(5), Timeout = TimeSpan.FromSeconds(1), FailureThreshold = 1 },
                new() { Slug = Slug("hanging"), Name = "Hanging", Url = _server.Url("/hang"), Public = true,
                        Interval = TimeSpan.FromSeconds(5), Timeout = TimeSpan.FromSeconds(1), FailureThreshold = 1 },
                new() { Slug = Slug("private"), Name = "Private", Url = _server.Url("/down"),
                        Interval = TimeSpan.FromSeconds(5), Timeout = TimeSpan.FromSeconds(1), FailureThreshold = 1 },
            ];
        }));
        await _services.InitializeDatabaseAsync();
        _checks = _services.GetServices<IHostedService>().OfType<ServiceHealthCheckBackgroundService>().Single();
        await _checks.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _checks.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
        await _server.DisposeAsync();
    }

    private async Task WaitUntilAsync(Func<Task<bool>> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for: {what}");
            await Task.Delay(100);
        }
    }

    private async Task<ServiceStatus?> StoredStatusAsync(string slug)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (await db.ServiceNodes.AsNoTracking().ToListAsync()).SingleOrDefault(n => n.Slug.Value == slug)?.Status;
    }

    [Fact]
    public async Task A_hanging_service_does_not_hold_up_a_healthy_one()
    {
        var tracker = _services.GetRequiredService<ServiceHealthTracker>();

        // The healthy service is known within its first check, long before the hanging one times out.
        await WaitUntilAsync(() => Task.FromResult(tracker.Get(Slug("healthy"))?.Status == ServiceStatus.Healthy), "healthy service", 3);
        Assert.NotEqual(ServiceStatus.Unavailable, tracker.Get(Slug("hanging"))?.Status ?? ServiceStatus.Unknown);

        // ...and the hanging one is marked down on its own schedule.
        await WaitUntilAsync(() => Task.FromResult(tracker.Get(Slug("hanging"))?.Status == ServiceStatus.Unavailable), "hanging service", 8);
        Assert.Equal("timeout", tracker.Get(Slug("hanging"))!.LastCode);
    }

    [Fact]
    public async Task Definitions_are_synced_and_status_changes_are_stored_as_history()
    {
        await WaitUntilAsync(async () => await StoredStatusAsync(Slug("healthy")) == ServiceStatus.Healthy, "stored healthy status");
        await WaitUntilAsync(async () => await StoredStatusAsync(Slug("hanging")) == ServiceStatus.Unavailable, "stored outage", 12);

        await using var scope = _services.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IServiceStatusQueries>();
        var history = (await queries.GetHistoryAsync(Slug("hanging"),
            new ServiceHistoryRequest(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddSeconds(1)))).Value;

        Assert.Equal("Unavailable", history.Changes[^1].To);
        Assert.Equal("timeout", history.Changes[^1].Reason);
        Assert.Equal(0, history.AvailabilityPercent);
    }

    [Fact]
    public async Task Private_services_are_checked_but_never_shown()
    {
        await WaitUntilAsync(async () => await StoredStatusAsync(Slug("private")) == ServiceStatus.Unavailable, "private service checked", 12);

        await using var scope = _services.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IServiceStatusQueries>();

        Assert.DoesNotContain((await queries.GetOverviewAsync()).Services, s => s.Slug == Slug("private"));
        Assert.False((await queries.GetBySlugAsync(Slug("private"))).IsSuccess);
        Assert.Contains((await queries.GetOverviewAsync()).Services, s => s.Slug == Slug("healthy") && s.Kind == "Service");
    }
}
