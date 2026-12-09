using Hanys.Application.Features.Metrics;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Contracts.Requests;
using Hanys.Domain.ValueObjects;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.IntegrationTests.Monitoring;

/// <summary>The poller writes to real PostgreSQL, and the history query reads it back.</summary>
[Collection(PostgresCollection.Name)]
public sealed class MetricPersistenceTests(PostgresFixture postgres) : IAsyncLifetime
{
    // Whole seconds: PostgreSQL stores microseconds, so round-tripped values must compare equal.
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch.AddSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    private readonly ScriptedMonitoringService _monitoring = new();
    private readonly string _hostName = $"history-host-{Guid.NewGuid():N}"[..24];
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        _monitoring.Host = call => ScriptedMonitoringService.HostAt(_time.GetUtcNow(), cpu: 10 * call) with { Host = _hostName };
        _services = postgres.CreateServices(configure: services =>
        {
            services.AddSingleton<TimeProvider>(_time);
            services.AddScoped<IMonitoringService>(_ => _monitoring);
        });
        await _services.InitializeDatabaseAsync();
    }

    public Task DisposeAsync() => _services.DisposeAsync().AsTask();

    private async Task PollAsync()
    {
        await using var scope = _services.CreateAsyncScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<MonitoringPoller>().PollAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Stored_snapshots_are_returned_by_the_history_query()
    {
        // Three polls, one persist interval (1 minute) apart.
        for (var i = 0; i < 3; i++)
        {
            await PollAsync();
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        await using var scope = _services.CreateAsyncScope();
        var history = await scope.ServiceProvider.GetRequiredService<IMetricQueries>().GetHistoryAsync(
            _hostName, new MetricHistoryRequest(_time.GetUtcNow().AddHours(-1), _time.GetUtcNow()));

        Assert.True(history.IsSuccess, history.Error?.Message);
        Assert.Equal([10.0, 20.0, 30.0], history.Value.Points.Select(point => point.CpuUsagePercent));
        Assert.All(history.Value.Points, point => Assert.Equal(25, point.Memory.UsedPercent));
        Assert.Equal(3, history.Value.Points.Select(point => point.RecordedAtUtc).Distinct().Count());
    }

    [Fact]
    public async Task The_host_is_registered_as_a_service_node_only_once()
    {
        await PollAsync();
        _time.Advance(TimeSpan.FromMinutes(1));
        await PollAsync();

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var slug = Slug.Create(_hostName);
        var node = await db.ServiceNodes.SingleAsync(n => n.Slug == slug);
        Assert.Equal(_hostName, node.Name);
        Assert.Equal(2, await db.ServerMetrics.CountAsync(metric => metric.ServiceNodeId == node.Id));
    }
}
