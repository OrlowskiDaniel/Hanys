using System.Collections.Concurrent;
using System.Text.Json;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Contracts.Realtime;
using Hanys.Domain.ValueObjects;
using Hanys.Web.Realtime;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Realtime;

/// <summary>
/// A real SignalR client against the real app, in-process. Polling is switched off and the
/// test drives <see cref="MonitoringState"/> itself, so every push is one the test caused.
/// No database or Prometheus is needed.
/// </summary>
public sealed class MonitoringHubTests : IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Hanys", "Host=unused");
        builder.UseSetting("Monitoring:Polling:Enabled", "false");
        builder.UseSetting("Monitoring:Polling:Interval", "00:00:01");
        builder.UseSetting("Monitoring:Polling:StaleAfter", "00:00:01");
        builder.UseSetting("Monitoring:Public:StatusCheckInterval", "00:00:01");
        builder.UseSetting("Monitoring:Public:Containers:0", "web");
        builder.UseSetting("MetricRetention:Enabled", "false");
    });

    private readonly List<HubConnection> _connections = [];
    private MonitoringState _state = null!;

    public Task InitializeAsync()
    {
        _state = _factory.Services.GetRequiredService<MonitoringState>();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var connection in _connections)
        {
            await connection.DisposeAsync();
        }

        await _factory.DisposeAsync();
    }

    /// <summary>A connected client that records every update it receives, as raw JSON.</summary>
    private async Task<(HubConnection Connection, BlockingCollection<JsonElement> Updates)> ConnectAsync()
    {
        var server = _factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, MonitoringHubContract.Path.TrimStart('/')), options =>
            {
                options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        var updates = new BlockingCollection<JsonElement>();
        connection.On<JsonElement>(MonitoringHubContract.MonitoringUpdatedEvent, update => updates.Add(update.Clone()));
        await connection.StartAsync();
        _connections.Add(connection);
        return (connection, updates);
    }

    private static JsonElement Next(BlockingCollection<JsonElement> updates)
    {
        Assert.True(updates.TryTake(out var update, TimeSpan.FromSeconds(10)), "No monitoring update arrived within 10s.");
        return update;
    }

    private void PublishSnapshot(double cpu, params string[] containers) =>
        _state.RecordSuccess(new MonitoringSnapshot(
            [new HostMetrics("docker-host", DateTimeOffset.UtcNow, Percentage.Create(cpu), ResourceUsage.Create(4, 16), ResourceUsage.Create(1, 2), TimeSpan.FromHours(1))],
            containers.Select(name => new ContainerMetrics(name, $"{name}:9.9.9", "secret-project", name, true,
                ContainerHealth.Healthy, 0.5, 1024, null, TimeSpan.FromMinutes(1), TimeSpan.Zero, DateTimeOffset.UtcNow)).ToList(),
            DateTimeOffset.UtcNow));

    private static double Cpu(JsonElement update) => update.GetProperty("hosts")[0].GetProperty("cpuPercent").GetDouble();

    [Fact]
    public async Task A_new_client_gets_the_current_state_immediately()
    {
        PublishSnapshot(cpu: 42, "web");

        var (_, updates) = await ConnectAsync();

        var update = Next(updates);
        Assert.Equal("Healthy", update.GetProperty("status").GetString());
        Assert.Equal(42, Cpu(update));
    }

    [Fact]
    public async Task A_client_connecting_before_any_data_is_told_monitoring_is_starting()
    {
        var (_, updates) = await ConnectAsync();

        var update = Next(updates);
        Assert.Equal("Starting", update.GetProperty("status").GetString());
        Assert.Equal(0, update.GetProperty("hosts").GetArrayLength());
    }

    [Fact]
    public async Task New_data_is_broadcast_to_every_connected_client()
    {
        PublishSnapshot(cpu: 1, "web");
        var (_, first) = await ConnectAsync();
        var (_, second) = await ConnectAsync();
        Next(first);
        Next(second);

        PublishSnapshot(cpu: 77, "web");

        Assert.Equal(77, Cpu(Next(first)));
        Assert.Equal(77, Cpu(Next(second)));
    }

    [Fact]
    public async Task A_status_change_without_new_data_is_broadcast()
    {
        PublishSnapshot(cpu: 5, "web");
        var (_, updates) = await ConnectAsync();
        Assert.Equal("Healthy", Next(updates).GetProperty("status").GetString());

        // No further polls: after StaleAfter (1s) the data goes stale, and the next status
        // check (every 1s) must tell clients without waiting for a poll that may never come.
        var update = Next(updates);

        Assert.Equal("Unavailable", update.GetProperty("status").GetString());
        Assert.True(update.GetProperty("isStale").GetBoolean());
    }

    [Fact]
    public async Task Nothing_is_resent_while_nothing_changes()
    {
        // Regression: found in a live run. The broadcaster forgot what it had sent while nobody
        // was connected, then repeated the state a client had just received on connect.
        var (_, updates) = await ConnectAsync();
        Next(updates); // "Starting" on connect.

        await Task.Delay(TimeSpan.FromSeconds(2.5)); // Two status checks, nothing changed.

        Assert.Empty(updates);
    }

    [Fact]
    public async Task A_disconnected_client_is_dropped_and_the_others_keep_receiving()
    {
        var connections = _factory.Services.GetRequiredService<MonitoringConnections>();
        var (leaving, leavingUpdates) = await ConnectAsync();
        var (_, staying) = await ConnectAsync();
        Next(leavingUpdates);
        Next(staying);
        Assert.Equal(2, connections.Count);

        await leaving.StopAsync();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (connections.Count != 1 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, connections.Count);
        PublishSnapshot(cpu: 33, "web");
        Assert.Equal(33, Cpu(Next(staying)));
    }

    [Fact]
    public async Task Only_allow_listed_containers_and_no_internal_details_are_sent()
    {
        PublishSnapshot(cpu: 1, "web", "vaultwarden");

        var (_, updates) = await ConnectAsync();
        var update = Next(updates);

        var container = Assert.Single(update.GetProperty("containers").EnumerateArray());
        Assert.Equal("web", container.GetProperty("name").GetString());
        var raw = update.GetRawText();
        Assert.DoesNotContain("vaultwarden", raw);
        Assert.DoesNotContain("9.9.9", raw);           // image version
        Assert.DoesNotContain("secret-project", raw);  // Compose project
    }

    [Fact]
    public async Task Blazor_components_get_the_same_updates_without_any_hub_connection()
    {
        // The dashboard page subscribes in-process; it must not depend on a SignalR hub client existing.
        var live = _factory.Services.GetRequiredService<ILiveMonitoringUpdates>();
        var received = new BlockingCollection<MonitoringUpdate>();
        using var subscription = live.Subscribe(update =>
        {
            received.Add(update);
            return Task.CompletedTask;
        });
        Assert.Equal(0, _factory.Services.GetRequiredService<MonitoringConnections>().Count);

        PublishSnapshot(cpu: 61, "web", "vaultwarden");

        Assert.True(received.TryTake(out var update, TimeSpan.FromSeconds(10)));
        Assert.Equal(61, update.Hosts[0].CpuPercent);
        Assert.Equal(["web"], update.Containers.Select(container => container.Name)); // Same sanitizing.
    }

    [Fact]
    public async Task The_hub_is_read_only()
    {
        var (connection, _) = await ConnectAsync();

        var error = await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync<object>("GetCurrent"));

        Assert.Contains("Method does not exist", error.Message);
    }

    [Fact]
    public async Task An_oversized_client_message_closes_the_connection()
    {
        // The hub accepts at most 4 KB per message: clients have nothing to send but protocol frames.
        var (connection, _) = await ConnectAsync();
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += error => { closed.TrySetResult(error); return Task.CompletedTask; };

        _ = connection.SendAsync("GetCurrent", new string('x', 64 * 1024)).ContinueWith(_ => { }, TaskScheduler.Default);

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(HubConnectionState.Disconnected, connection.State);
    }

    [Fact]
    public async Task Other_clients_keep_receiving_after_one_is_cut_off()
    {
        var (abusive, _) = await ConnectAsync();
        var (_, updates) = await ConnectAsync();
        Next(updates); // the initial "starting" state

        _ = abusive.SendAsync("GetCurrent", new string('x', 64 * 1024)).ContinueWith(_ => { }, TaskScheduler.Default);
        PublishSnapshot(cpu: 7, "web");

        Assert.Equal(7, Cpu(Next(updates)));
    }
}
