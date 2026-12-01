using System.Net;
using System.Text;
using Hanys.Contracts.Agent;

namespace Hanys.Agent.Tests;

/// <summary>Who may talk to the agent: only correctly signed, fresh, never-seen requests.</summary>
public sealed class AgentAuthenticationTests : IAsyncLifetime
{
    private readonly AgentHost _host = new();
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = _host.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private Task<HttpResponseMessage> RestartPrometheus(Func<HttpRequestMessage>? build = null) =>
        _client.SendAsync(build?.Invoke() ?? _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus")));

    private async Task AssertRejectedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(AgentErrorCodes.Unauthorized, await Http.CodeAsync(response));
        Assert.Equal(0, _host.Docker.Restarts);
    }

    [Fact]
    public async Task The_liveness_probe_needs_no_signature_and_says_nothing_else()
    {
        var response = await _client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", await response.Content.ReadAsStringAsync());
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public async Task An_unsigned_request_is_refused_before_Docker_is_touched()
    {
        await AssertRejectedAsync(await _client.PostAsync(AgentProtocol.RestartPath("hanys-prometheus"), null));
        await AssertRejectedAsync(await _client.GetAsync(AgentProtocol.ContainersPath));
        Assert.Empty(_host.Docker.Calls);
    }

    [Fact]
    public async Task Unknown_paths_are_refused_unless_signed_so_nothing_is_revealed()
    {
        await AssertRejectedAsync(await _client.GetAsync("/v1/images"));

        var signed = await _client.SendAsync(_host.Signed(HttpMethod.Get, "/v1/images"));
        Assert.Equal(HttpStatusCode.NotFound, signed.StatusCode);
    }

    [Fact]
    public async Task An_unknown_key_id_is_refused() =>
        await AssertRejectedAsync(await RestartPrometheus(() =>
            _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"), keyId: "someone-else")));

    [Fact]
    public async Task A_signature_made_with_another_secret_is_refused() =>
        await AssertRejectedAsync(await RestartPrometheus(() =>
            _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"), secret: new byte[32])));

    [Fact]
    public async Task A_signed_request_cant_be_pointed_at_another_container() =>
        await AssertRejectedAsync(await RestartPrometheus(() =>
            _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-postgres"), signPath: AgentProtocol.RestartPath("hanys-prometheus"))));

    [Fact]
    public async Task A_changed_query_string_breaks_the_signature() =>
        await AssertRejectedAsync(await RestartPrometheus(() =>
            _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus") + "?t=0", signPath: AgentProtocol.RestartPath("hanys-prometheus"))));

    [Fact]
    public async Task A_changed_body_breaks_the_signature()
    {
        var request = _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"), body: Encoding.UTF8.GetBytes("{}"));
        request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes("{\"force\":true}"));

        await AssertRejectedAsync(await _client.SendAsync(request));
    }

    [Fact]
    public async Task A_changed_method_breaks_the_signature()
    {
        var request = _host.Signed(HttpMethod.Get, AgentProtocol.RestartPath("hanys-prometheus"));
        request.Method = HttpMethod.Post;

        await AssertRejectedAsync(await _client.SendAsync(request));
    }

    [Theory]
    [InlineData(-61)]
    [InlineData(61)]
    public async Task A_timestamp_outside_the_allowed_skew_is_refused(int offsetSeconds) =>
        await AssertRejectedAsync(await RestartPrometheus(() => _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"),
            timestamp: _host.Time.GetUtcNow().AddSeconds(offsetSeconds).ToUnixTimeSeconds())));

    [Fact]
    public async Task A_captured_request_can_only_be_used_once()
    {
        const string nonce = "fixed-nonce-0123456789";
        var timestamp = _host.Time.GetUtcNow().ToUnixTimeSeconds();
        HttpRequestMessage Capture() => _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"), timestamp: timestamp, nonce: nonce);

        var first = await RestartPrometheus(Capture);
        var replay = await RestartPrometheus(Capture);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal(1, _host.Docker.Restarts);
    }

    [Fact]
    public async Task A_malformed_signature_or_nonce_is_refused()
    {
        var badSignature = _host.Signed(HttpMethod.Get, AgentProtocol.ContainersPath);
        badSignature.Headers.Remove(AgentProtocol.SignatureHeader);
        badSignature.Headers.Add(AgentProtocol.SignatureHeader, "not base64!");
        await AssertRejectedAsync(await _client.SendAsync(badSignature));

        await AssertRejectedAsync(await _client.SendAsync(_host.Signed(HttpMethod.Get, AgentProtocol.ContainersPath, nonce: "short")));
    }

    [Fact]
    public async Task Every_rejection_looks_the_same_to_the_caller()
    {
        var bodies = new[]
        {
            await _client.PostAsync(AgentProtocol.RestartPath("hanys-prometheus"), null),
            await RestartPrometheus(() => _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"), keyId: "nope")),
            await RestartPrometheus(() => _host.Signed(HttpMethod.Post, AgentProtocol.RestartPath("hanys-prometheus"), secret: new byte[32])),
        };

        var texts = await Task.WhenAll(bodies.Select(response => response.Content.ReadAsStringAsync()));
        Assert.Single(texts.Distinct());
    }

    [Fact]
    public async Task Requests_are_rate_limited_per_client_signed_or_not()
    {
        await using var host = new AgentHost(new Dictionary<string, string?> { ["Agent:RequestsPerMinute"] = "3" });
        using var client = host.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            await client.GetAsync(AgentProtocol.ContainersPath);
        }

        var limited = await client.SendAsync(host.Signed(HttpMethod.Get, AgentProtocol.ContainersPath));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(AgentErrorCodes.RateLimited, await Http.CodeAsync(limited));
    }
}
