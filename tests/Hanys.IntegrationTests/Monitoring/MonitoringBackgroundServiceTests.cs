using Hanys.Application;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Infrastructure;
using Hanys.Infrastructure.BackgroundJobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.IntegrationTests.Monitoring;

/// <summary>
/// The real hosted service, wired by AddInfrastructure, driven by a fake clock so schedules can
/// be checked without waiting. Persistence is off, so no database is needed.
/// </summary>
public sealed class MonitoringBackgroundServiceTests : IAsyncLifetime
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly ScriptedMonitoringService _monitoring = new();
    private ServiceProvider _services = null!;
    private MonitoringBackgroundService _service = null!;
    private MonitoringState _state = null!;

    public Task InitializeAsync()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Hanys"] = "Host=unused",
            ["Monitoring:Polling:Interval"] = Interval.ToString(),
            ["Monitoring:Polling:MaxBackoff"] = "00:02:00",
            ["Monitoring:Polling:PersistMetrics"] = "false",
        }).Build();

        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddSingleton<TimeProvider>(_time) // Before AddApplication, which only adds the system clock if none is set.
            .AddLogging()
            .AddApplication()
            .AddInfrastructure();
        services.AddScoped<IMonitoringService>(_ => _monitoring);

        _services = services.BuildServiceProvider(validateScopes: true);
        _service = _services.GetServices<IHostedService>().OfType<MonitoringBackgroundService>().Single();
        _state = _services.GetRequiredService<MonitoringState>();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _service.StopAsync(CancellationToken.None);
        await _services.DisposeAsync();
    }

    /// <summary>The loop runs on the thread pool; wait (in real time) for it to catch up.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    /// <summary>Gives the loop a moment to (wrongly) run, so "nothing happened" can be asserted.</summary>
    private static Task SettleAsync() => Task.Delay(100);

    [Fact]
    public async Task Polls_at_start_up_and_then_every_interval()
    {
        _monitoring.Host = call => ScriptedMonitoringService.HostAt(_time.GetUtcNow(), call);

        await _service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _monitoring.Calls == 1, "first poll at start-up");
        Assert.Equal(MonitoringHealth.Healthy, _state.GetStatus().Health);

        _time.Advance(Interval - TimeSpan.FromSeconds(1));
        await SettleAsync();
        Assert.Equal(1, _monitoring.Calls);

        _time.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => _monitoring.Calls == 2, "second poll after one interval");
    }

    [Fact]
    public async Task Backs_off_while_prometheus_is_unavailable_and_recovers()
    {
        _monitoring.Down = true;
        await _service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _monitoring.Calls == 1, "first poll");

        // One failure: the next poll waits 30s, not 15s.
        _time.Advance(Interval);
        await SettleAsync();
        Assert.Equal(1, _monitoring.Calls);
        _time.Advance(Interval);
        await WaitUntilAsync(() => _monitoring.Calls == 2, "poll after 30s back-off");

        // Prometheus is back: the poll after the 60s back-off succeeds, then normal pace resumes.
        _monitoring.Down = false;
        _time.Advance(TimeSpan.FromSeconds(60));
        await WaitUntilAsync(() => _state.GetStatus().Health == MonitoringHealth.Healthy, "recovery");
        _time.Advance(Interval);
        await WaitUntilAsync(() => _monitoring.Calls == 4, "normal interval after recovery");
    }

    [Fact]
    public async Task An_unexpected_exception_does_not_stop_polling()
    {
        _monitoring.Throw = new InvalidOperationException("bug in a poll");
        await _service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _monitoring.Calls == 1, "crashing poll");
        await WaitUntilAsync(() => _state.GetStatus().LastErrorCode == "monitoring.poll_failed", "failure recorded");

        _monitoring.Throw = null;
        _time.Advance(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => _state.GetStatus().Health == MonitoringHealth.Healthy, "next poll succeeds");
    }

    [Fact]
    public async Task Stops_promptly_while_waiting_for_the_next_poll()
    {
        await _service.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => _monitoring.Calls == 1, "first poll");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        await _service.StopAsync(CancellationToken.None);

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"took {stopwatch.Elapsed}");
        Assert.True(_service.ExecuteTask!.IsCompletedSuccessfully);
    }
}
