using Hanys.Application.Features.Monitoring;
using Hanys.Contracts.Realtime;
using Hanys.Web.Realtime;
using Microsoft.Extensions.Logging.Abstractions;
using static Hanys.IntegrationTests.Components.ComponentTestData;

namespace Hanys.IntegrationTests.Components;

public sealed class LiveMonitoringUpdatesTests
{
    private readonly LiveMonitoringUpdates _updates = new(new StubFeed(), NullLogger<LiveMonitoringUpdates>.Instance);

    [Fact]
    public async Task Subscribers_receive_published_updates_until_they_unsubscribe()
    {
        var received = new List<double?>();
        var subscription = _updates.Subscribe(update =>
        {
            received.Add(update.Hosts[0].CpuPercent);
            return Task.CompletedTask;
        });

        await _updates.PublishAsync(Healthy(cpu: 1));
        subscription.Dispose();
        await _updates.PublishAsync(Healthy(cpu: 2));

        Assert.Equal([1.0], received);
        Assert.Equal(0, _updates.SubscriberCount);
    }

    [Fact]
    public async Task One_failing_subscriber_does_not_stop_the_others()
    {
        // e.g. a browser tab whose circuit closed between the snapshot and the delivery.
        var delivered = false;
        _updates.Subscribe(_ => throw new ObjectDisposedException("circuit"));
        _updates.Subscribe(_ =>
        {
            delivered = true;
            return Task.CompletedTask;
        });

        await _updates.PublishAsync(Healthy());

        Assert.True(delivered);
    }

    [Fact]
    public void Disposing_a_subscription_twice_is_harmless()
    {
        var subscription = _updates.Subscribe(_ => Task.CompletedTask);

        subscription.Dispose();
        subscription.Dispose();

        Assert.Equal(0, _updates.SubscriberCount);
    }

    private sealed class StubFeed : IPublicMonitoringFeed
    {
        public MonitoringUpdate GetCurrent() => Empty("Starting");
    }
}
