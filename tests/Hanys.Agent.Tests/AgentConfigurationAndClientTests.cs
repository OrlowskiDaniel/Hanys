using System.Net;
using System.Text;
using Hanys.Agent.Docker;
using Hanys.Application.Interfaces.Management;
using Hanys.Contracts.Agent;
using Hanys.Infrastructure.Management;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hanys.Agent.Tests;

/// <summary>Startup validation, the Docker client, and the web app's client against the real agent.</summary>
public sealed class AgentConfigurationAndClientTests
{
    [Theory]
    [InlineData("Agent:Keys:hanys-web", "")] // no usable key
    [InlineData("Agent:Keys:hanys-web", "c2hvcnQ=")] // "short": under 32 bytes
    [InlineData("Agent:Containers:bad name!:Operations:0", "Restart")]
    [InlineData("Agent:AllowedClockSkew", "01:00:00")]
    [InlineData("Agent:Docker:Endpoint", "ftp://docker")]
    public async Task The_agent_refuses_to_start_with_unsafe_settings(string key, string value)
    {
        await using var host = new AgentHost(new Dictionary<string, string?> { [key] = value });

        // Only "it doesn't start" is checked here. When a host fails to start, the test server
        // sometimes surfaces an ObjectDisposedException from its own teardown instead of the
        // validation error (seen on CI runners), so the reason is checked by the test below.
        Assert.ThrowsAny<Exception>(() => host.CreateClient());
    }

    [Theory]
    [InlineData("Agent:Keys:hanys-web", "")]
    [InlineData("Agent:Keys:hanys-web", "c2hvcnQ=")]
    [InlineData("Agent:Containers:bad name!:Operations:0", "Restart")]
    [InlineData("Agent:AllowedClockSkew", "01:00:00")]
    [InlineData("Agent:Docker:Endpoint", "ftp://docker")]
    public void Unsafe_settings_are_rejected_with_the_setting_named(string key, string value)
    {
        // The same binding and validator the agent runs at start-up (ValidateOnStart).
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(AgentHost.Settings(new Dictionary<string, string?> { [key] = value })).Build();
        var options = configuration.GetSection(AgentOptions.SectionName).Get<AgentOptions>() ?? new AgentOptions();

        var result = new AgentOptionsValidator().Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
        Assert.Contains("Agent:", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_baseline_settings_are_valid() =>
        Assert.True(new AgentOptionsValidator().Validate(
            Options.DefaultName,
            new ConfigurationBuilder().AddInMemoryCollection(AgentHost.Settings()).Build()
                .GetSection(AgentOptions.SectionName).Get<AgentOptions>()!).Succeeded);

    [Fact]
    public async Task The_web_apps_client_signs_requests_the_agent_accepts()
    {
        await using var host = new AgentHost();
        var client = host.WebClient();

        var list = await client.ListContainersAsync();
        var restart = await client.RestartContainerAsync("hanys-prometheus");

        Assert.True(list.IsSuccess);
        Assert.Equal([false, true, true], list.Value.Select(container => container.CanRestart));
        Assert.True(restart.IsSuccess);
        Assert.Equal("hanys-prometheus", restart.Value.Name);
    }

    [Fact]
    public async Task The_web_apps_client_turns_agent_refusals_into_clear_errors()
    {
        await using var host = new AgentHost();
        var client = host.WebClient();

        Assert.Equal(AgentErrors.NotAllowed, (await client.RestartContainerAsync("hanys-web")).Error);
        Assert.Equal(AgentErrors.NotFound, (await client.RestartContainerAsync("hanys-postgres")).Error);
        await client.RestartContainerAsync("hanys-prometheus");
        Assert.Equal(AgentErrors.CoolingDown, (await client.RestartContainerAsync("hanys-prometheus")).Error);

        host.Docker.Fail = new DockerUnavailableException("down");
        Assert.Equal(AgentErrors.DockerUnavailable, (await client.ListContainersAsync()).Error);
        Assert.Equal(AgentErrors.Rejected, (await host.WebClient(secret: new byte[32]).ListContainersAsync()).Error);
    }

    [Fact]
    public async Task An_unreachable_or_unconfigured_agent_is_reported_not_thrown()
    {
        var options = Options.Create(new ManagementAgentOptions
        {
            BaseUrl = new Uri("http://127.0.0.1:9"),
            KeyId = "k",
            Secret = Convert.ToBase64String(new byte[32])
        });
        var unreachable = new ManagementAgentClient(
            new HttpClient(new AgentSigningHandler(options, TimeProvider.System) { InnerHandler = new ThrowingHandler() })
            { BaseAddress = options.Value.BaseUrl },
            options, NullLogger<ManagementAgentClient>.Instance);
        var unconfigured = new ManagementAgentClient(new HttpClient(), Options.Create(new ManagementAgentOptions()),
            NullLogger<ManagementAgentClient>.Instance);

        Assert.Equal(AgentErrors.Unreachable, (await unreachable.RestartContainerAsync("hanys-prometheus")).Error);
        Assert.Equal(AgentErrors.NotConfigured, (await unconfigured.RestartContainerAsync("hanys-prometheus")).Error);
        Assert.False(unconfigured.IsConfigured);
    }

    [Theory]
    [InlineData("http://agent:8080", null, null, false)] // partly configured
    [InlineData("http://agent:8080", "web", "c2hvcnQ=", false)] // secret too short
    [InlineData(null, null, null, true)] // off
    [InlineData("http://agent:8080", "web", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=", true)]
    public void The_web_apps_agent_settings_are_all_or_nothing(string? url, string? keyId, string? secret, bool valid)
    {
        var options = new ManagementAgentOptions { BaseUrl = url is null ? null : new Uri(url), KeyId = keyId, Secret = secret };

        Assert.Equal(valid, !options.Validate().Any());
    }

    [Fact]
    public void Signatures_cover_every_part_of_the_request()
    {
        var secret = new byte[32];
        var baseline = AgentProtocol.CanonicalRequest("POST", "/v1/containers/a/restart", "", 100, "nonce-0123456789", []);
        var signature = AgentProtocol.Sign(secret, baseline);

        Assert.True(AgentProtocol.Verify(secret, baseline, signature));
        Assert.All(new[]
        {
            AgentProtocol.CanonicalRequest("GET", "/v1/containers/a/restart", "", 100, "nonce-0123456789", []),
            AgentProtocol.CanonicalRequest("POST", "/v1/containers/b/restart", "", 100, "nonce-0123456789", []),
            AgentProtocol.CanonicalRequest("POST", "/v1/containers/a/restart", "?t=1", 100, "nonce-0123456789", []),
            AgentProtocol.CanonicalRequest("POST", "/v1/containers/a/restart", "", 101, "nonce-0123456789", []),
            AgentProtocol.CanonicalRequest("POST", "/v1/containers/a/restart", "", 100, "nonce-0123456780", []),
            AgentProtocol.CanonicalRequest("POST", "/v1/containers/a/restart", "", 100, "nonce-0123456789", "x"u8),
        }, changed => Assert.False(AgentProtocol.Verify(secret, changed, signature)));
    }

    [Fact]
    public async Task The_Docker_client_reads_inspect_results_and_maps_failures()
    {
        var handler = new StubDockerHandler();
        var docker = new DockerEngineClient(new HttpClient(handler) { BaseAddress = new Uri("http://docker") });

        handler.Respond(HttpStatusCode.OK, """
            {"Name":"/hanys-prometheus","State":{"Status":"running","Running":true,"StartedAt":"2026-12-01T10:00:00.123456789Z","Health":{"Status":"healthy"}}}
            """);
        var container = await docker.InspectAsync("hanys-prometheus", CancellationToken.None);
        Assert.Equal(new DockerContainer("hanys-prometheus", "running", "healthy", new DateTimeOffset(2026, 12, 1, 10, 0, 0, 123, TimeSpan.Zero).AddTicks(4567)), container);
        Assert.Equal("/v1.41/containers/hanys-prometheus/json", handler.LastPath);

        handler.Respond(HttpStatusCode.NotFound, """{"message":"No such container"}""");
        Assert.Null(await docker.InspectAsync("gone", CancellationToken.None));

        handler.Respond(HttpStatusCode.NoContent, "");
        Assert.True(await docker.RestartAsync("hanys-prometheus", 10, CancellationToken.None));
        Assert.Equal("/v1.41/containers/hanys-prometheus/restart?t=10", handler.LastPath);

        handler.Respond(HttpStatusCode.InternalServerError, """{"message":"boom"}""");
        await Assert.ThrowsAsync<DockerFailedException>(() => docker.RestartAsync("hanys-prometheus", 10, CancellationToken.None));

        handler.Throw = true;
        await Assert.ThrowsAsync<DockerUnavailableException>(() => docker.InspectAsync("hanys-prometheus", CancellationToken.None));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused");
    }

    private sealed class StubDockerHandler : HttpMessageHandler
    {
        private HttpStatusCode _status;
        private string _body = "";

        public string? LastPath { get; private set; }

        public bool Throw { get; set; }

        public void Respond(HttpStatusCode status, string body) => (_status, _body) = (status, body);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastPath = request.RequestUri!.PathAndQuery;
            if (Throw)
            {
                throw new HttpRequestException("No such file or directory");
            }

            return Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_body, Encoding.UTF8, "application/json") });
        }
    }
}
