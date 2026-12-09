using System.Collections.Concurrent;
using System.Diagnostics;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Contracts.Responses;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Persistence;
using Hanys.Web.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Realtime;

/// <summary>The real broadcaster: structure from PostgreSQL, live status from the health tracker.</summary>
[Collection(PostgresCollection.Name)]
public sealed class TopologyBroadcasterTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly BlockingCollection<TopologyResponse> _received = [];
    private ServiceProvider _services = null!;
    private TopologyBroadcaster _broadcaster = null!;
    private IDisposable? _subscription;

    private string Slug(string name) => $"{name}-{_suffix}";

    public async Task InitializeAsync()
    {
        _services = postgres.CreateServices(configure: services =>
        {
            services.AddSingleton<TopologyUpdates>();
            services.AddSingleton<TopologyBroadcaster>();
        });
        await _services.InitializeDatabaseAsync();

        await using (var scope = _services.CreateAsyncScope())
        {
            var nodes = scope.ServiceProvider.GetRequiredService<IServiceNodeRepository>();
            var host = ServiceNode.Create("Host", Domain.ValueObjects.Slug.Create(Slug("host")), null, DateTimeOffset.UtcNow, ServiceNodeKind.Host, isPublic: true);
            var app = ServiceNode.Create("App", Domain.ValueObjects.Slug.Create(Slug("app")), null, DateTimeOffset.UtcNow, ServiceNodeKind.Service, isPublic: true);
            var secret = ServiceNode.Create("Secret", Domain.ValueObjects.Slug.Create(Slug("secret")), null, DateTimeOffset.UtcNow);
            app.AttachTo(host);
            secret.AttachTo(host);
            nodes.Add(host);
            nodes.Add(app);
            nodes.Add(secret);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        _subscription = _services.GetRequiredService<TopologyUpdates>().Subscribe(update =>
        {
            _received.Add(update);
            return Task.CompletedTask;
        });
        _broadcaster = _services.GetRequiredService<TopologyBroadcaster>();
        await _broadcaster.StartAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        _subscription?.Dispose();
        await _broadcaster.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
    }

    private TopologyResponse NextMatching(Func<TopologyResponse, bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (_received.TryTake(out var update, TimeSpan.FromMilliseconds(200)) && condition(update))
            {
                return update;
            }
        }

        throw new Xunit.Sdk.XunitException($"No topology update with {what} within 10 s.");
    }

    [Fact]
    public void The_structure_is_loaded_from_the_database_and_only_public_nodes_are_published()
    {
        var topology = NextMatching(t => t.IsLoaded && t.Nodes.Any(n => n.Slug == Slug("app")), "the seeded nodes");

        Assert.Equal(Slug("host"), topology.Nodes.Single(n => n.Slug == Slug("app")).ParentSlug);
        Assert.DoesNotContain(topology.Nodes, n => n.Slug == Slug("secret"));
    }

    [Fact]
    public void A_status_change_is_pushed_as_soon_as_the_check_records_it()
    {
        NextMatching(t => t.IsLoaded && t.Nodes.Any(n => n.Slug == Slug("app")), "the seeded nodes");
        var tracker = _services.GetRequiredService<ServiceHealthTracker>();
        var service = new MonitoredServiceDefinition { Slug = Slug("app"), Name = "App", FailureThreshold = 1 };
        var stopwatch = Stopwatch.StartNew();

        tracker.Record(service, new ProbeResult(false, TimeSpan.FromSeconds(5), "timeout"), DateTimeOffset.UtcNow);

        var update = NextMatching(t => t.Nodes.Any(n => n.Slug == Slug("app") && n.Status == "Unavailable"), "the app down");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"took {stopwatch.Elapsed}"); // Event-driven, not the 10 s idle loop.
        Assert.Equal("timeout", update.Nodes.Single(n => n.Slug == Slug("app")).Live.LastResult);
    }
}
