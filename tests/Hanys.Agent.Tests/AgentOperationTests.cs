using System.Net;
using System.Net.Http.Json;
using Hanys.Agent.Docker;
using Hanys.Contracts.Agent;

namespace Hanys.Agent.Tests;

/// <summary>What a correctly signed request may do: only what the allowlist permits, and safely.</summary>
public sealed class AgentOperationTests : IAsyncLifetime
{
    private readonly AgentHost _host = new();
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = _host.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<HttpResponseMessage> RestartAsync(string name) =>
        _client.SendAsync(_host.Signed(HttpMethod.Post, AgentProtocol.RestartPath(name)));

    [Fact]
    public async Task Only_allowlisted_containers_are_listed_with_what_each_may_have_done()
    {
        var response = await _client.SendAsync(_host.Signed(HttpMethod.Get, AgentProtocol.ContainersPath));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var containers = (await response.Content.ReadFromJsonAsync<AgentContainersResponse>())!.Containers;
        Assert.Equal(["hanys-grafana", "hanys-postgres", "hanys-prometheus"], containers.Select(container => container.Name));
        Assert.DoesNotContain(containers, container => container.Name == "hanys-web");
        Assert.Equal([AgentOperation.Inspect], containers[0].Operations);
        Assert.Equal("missing", containers[1].State);
        Assert.Equal(("running", "healthy"), (containers[2].State, containers[2].Health));
        Assert.Equal([AgentOperation.Inspect, AgentOperation.Restart], containers[2].Operations);
    }

    [Fact]
    public async Task An_allowlisted_container_is_restarted_once_with_the_configured_stop_timeout()
    {
        var response = await RestartAsync("hanys-prometheus");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<AgentRestartResponse>();
        Assert.Equal("hanys-prometheus", body!.Name);
        Assert.Equal(["inspect:hanys-prometheus", "restart:hanys-prometheus:10"], _host.Docker.Calls);
    }

    [Theory]
    [InlineData("hanys-web")] // exists in Docker, not on the allowlist
    [InlineData("hanys-grafana")] // on the allowlist, but only for Inspect
    [InlineData("Hanys-Prometheus")] // names match exactly, not case-insensitively
    public async Task Anything_not_allowlisted_for_restart_is_refused_without_touching_Docker(string name)
    {
        var response = await RestartAsync(name);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(AgentErrorCodes.NotAllowed, await Http.CodeAsync(response));
        Assert.Empty(_host.Docker.Calls);
    }

    [Theory]
    [InlineData("-leading-dash")]
    [InlineData("has%20space")]
    [InlineData("dots..%2Fup")]
    public async Task Invalid_container_names_are_refused(string name)
    {
        var response = await RestartAsync(name);

        // 400 from the name check, or 404 when the name doesn't even route; never a signature failure.
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound, $"Got {response.StatusCode}.");
        Assert.Equal(0, _host.Docker.Restarts);
    }

    [Fact]
    public async Task An_allowlisted_name_that_Docker_resolves_to_another_container_is_not_restarted()
    {
        // Docker matches id prefixes too. If "hanys-postgres" doesn't exist but resolves to
        // another container, the agent must not restart that one.
        _host.Docker.ResolvesTo = ("hanys-postgres", "hanys-web");

        var response = await RestartAsync("hanys-postgres");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _host.Docker.Restarts);
    }

    [Fact]
    public async Task A_container_that_doesnt_exist_is_not_found()
    {
        var response = await RestartAsync("hanys-postgres");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(AgentErrorCodes.NotFound, await Http.CodeAsync(response));
    }

    [Fact]
    public async Task A_container_cant_be_restarted_again_during_its_cooldown()
    {
        Assert.Equal(HttpStatusCode.OK, (await RestartAsync("hanys-prometheus")).StatusCode);

        var again = await RestartAsync("hanys-prometheus");
        Assert.Equal(HttpStatusCode.TooManyRequests, again.StatusCode);
        Assert.Equal(AgentErrorCodes.CoolingDown, await Http.CodeAsync(again));
        Assert.Equal("120", again.Headers.RetryAfter?.Delta?.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));

        _host.Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await RestartAsync("hanys-prometheus")).StatusCode);
        Assert.Equal(2, _host.Docker.Restarts);
    }

    [Fact]
    public async Task Restarts_run_one_at_a_time()
    {
        _host.Docker.Add(new DockerContainer("hanys-postgres", "running", null, AgentHost.Start));
        _host.Docker.HoldRestart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = RestartAsync("hanys-prometheus");
        while (_host.Docker.Restarts == 0)
        {
            await Task.Delay(5);
        }

        var second = await RestartAsync("hanys-postgres");
        _host.Docker.HoldRestart.SetResult();

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(AgentErrorCodes.Busy, await Http.CodeAsync(second));
        Assert.Equal(HttpStatusCode.OK, (await first).StatusCode);
    }

    [Fact]
    public async Task Docker_being_unreachable_is_a_503_and_a_Docker_error_a_502()
    {
        _host.Docker.Fail = new DockerUnavailableException("socket missing");
        var unreachable = await RestartAsync("hanys-prometheus");
        var listUnreachable = await _client.SendAsync(_host.Signed(HttpMethod.Get, AgentProtocol.ContainersPath));

        _host.Docker.Fail = new DockerFailedException(HttpStatusCode.InternalServerError);
        var failed = await RestartAsync("hanys-prometheus");

        Assert.Equal((HttpStatusCode.ServiceUnavailable, AgentErrorCodes.DockerUnavailable), (unreachable.StatusCode, await Http.CodeAsync(unreachable)));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, listUnreachable.StatusCode);
        Assert.Equal((HttpStatusCode.BadGateway, AgentErrorCodes.DockerFailed), (failed.StatusCode, await Http.CodeAsync(failed)));
    }

    [Fact]
    public async Task A_failed_restart_doesnt_start_a_cooldown()
    {
        _host.Docker.Fail = new DockerUnavailableException("socket missing");
        await RestartAsync("hanys-prometheus");
        _host.Docker.Fail = null;

        Assert.Equal(HttpStatusCode.OK, (await RestartAsync("hanys-prometheus")).StatusCode);
    }

    [Fact]
    public async Task Other_methods_on_known_paths_do_nothing()
    {
        var delete = await _client.SendAsync(_host.Signed(HttpMethod.Delete, "/v1/containers/hanys-prometheus"));
        var getRestart = await _client.SendAsync(_host.Signed(HttpMethod.Get, AgentProtocol.RestartPath("hanys-prometheus")));

        Assert.NotEqual(HttpStatusCode.OK, delete.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, getRestart.StatusCode);
        Assert.Equal(0, _host.Docker.Restarts);
    }
}
