using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Hanys.Agent;
using Hanys.Agent.Docker;
using Hanys.Contracts.Agent;
using Hanys.Infrastructure.Management;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.Agent.Tests;

/// <summary>
/// The real agent in-process with a fake Docker. The allowlist: Prometheus may be inspected and
/// restarted, Grafana only inspected, Postgres may be restarted but doesn't exist in Docker.
/// </summary>
internal sealed class AgentHost : IAsyncDisposable
{
    public const string KeyId = "hanys-web";
    public static readonly byte[] Secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    public static readonly DateTimeOffset Start = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    public AgentHost(IDictionary<string, string?>? settings = null)
    {
        var values = Settings(settings);

        Docker.Add(new DockerContainer("hanys-prometheus", "running", "healthy", Start.AddDays(-1)));
        Docker.Add(new DockerContainer("hanys-grafana", "running", null, Start.AddHours(-3)));
        Docker.Add(new DockerContainer("hanys-web", "running", null, Start.AddHours(-3)));

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(values));
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(Time);
                services.AddSingleton<IDockerEngine>(Docker);
            });
        });
    }

    /// <summary>The agent's test configuration: a valid baseline with <paramref name="overrides"/> applied.</summary>
    public static Dictionary<string, string?> Settings(IDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            [$"Agent:Keys:{KeyId}"] = Convert.ToBase64String(Secret),
            ["Agent:Containers:hanys-prometheus:Operations:0"] = "Inspect",
            ["Agent:Containers:hanys-prometheus:Operations:1"] = "Restart",
            ["Agent:Containers:hanys-grafana:Operations:0"] = "Inspect",
            ["Agent:Containers:hanys-postgres:Operations:0"] = "Inspect",
            ["Agent:Containers:hanys-postgres:Operations:1"] = "Restart",
            ["Agent:RequestsPerMinute"] = "1000",
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        return values;
    }

    public WebApplicationFactory<Program> Factory { get; }

    public FakeTimeProvider Time { get; } = new(Start);

    public FakeDocker Docker { get; } = new();

    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>A hand-signed request, so tests can sign one thing and send another.</summary>
    public HttpRequestMessage Signed(
        HttpMethod method,
        string path,
        string? signPath = null,
        byte[]? body = null,
        string keyId = KeyId,
        byte[]? secret = null,
        long? timestamp = null,
        string? nonce = null)
    {
        var uri = new Uri("http://localhost" + path);
        var signUri = new Uri("http://localhost" + (signPath ?? path));
        var ts = timestamp ?? Time.GetUtcNow().ToUnixTimeSeconds();
        var n = nonce ?? AgentProtocol.NewNonce();
        var canonical = AgentProtocol.CanonicalRequest(method.Method, signUri.AbsolutePath, signUri.Query, ts, n, body ?? []);

        var request = new HttpRequestMessage(method, uri);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
        }

        request.Headers.Add(AgentProtocol.KeyIdHeader, keyId);
        request.Headers.Add(AgentProtocol.TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(AgentProtocol.NonceHeader, n);
        request.Headers.Add(AgentProtocol.SignatureHeader, AgentProtocol.Sign(secret ?? Secret, canonical));
        return request;
    }

    /// <summary>The web app's real client, signing with <paramref name="secret"/>, wired to this agent.</summary>
    public ManagementAgentClient WebClient(byte[]? secret = null)
    {
        var options = Options.Create(new ManagementAgentOptions
        {
            BaseUrl = new Uri("http://localhost"),
            KeyId = KeyId,
            Secret = Convert.ToBase64String(secret ?? Secret)
        });
        var signing = new AgentSigningHandler(options, Time) { InnerHandler = Factory.Server.CreateHandler() };
        return new ManagementAgentClient(new HttpClient(signing) { BaseAddress = new Uri("http://localhost") }, options,
            NullLogger<ManagementAgentClient>.Instance);
    }

    public ValueTask DisposeAsync() => Factory.DisposeAsync();
}

/// <summary>Docker with scripted containers. Records every call.</summary>
internal sealed class FakeDocker : IDockerEngine
{
    private readonly Dictionary<string, DockerContainer> _containers = new(StringComparer.Ordinal);

    public List<string> Calls { get; } = [];

    public Exception? Fail { get; set; }

    /// <summary>When set, restarts wait on it (to hold one in progress).</summary>
    public TaskCompletionSource? HoldRestart { get; set; }

    /// <summary>When set, inspecting this name answers with another container (Docker's id-prefix matching).</summary>
    public (string Asked, string Actual)? ResolvesTo { get; set; }

    public void Add(DockerContainer container) => _containers[container.Name] = container;

    public Task<DockerContainer?> InspectAsync(string name, CancellationToken cancellationToken)
    {
        lock (Calls) { Calls.Add("inspect:" + name); }
        if (Fail is { } failure)
        {
            throw failure;
        }

        if (ResolvesTo is { } alias && alias.Asked == name)
        {
            return Task.FromResult(_containers.GetValueOrDefault(alias.Actual));
        }

        return Task.FromResult(_containers.GetValueOrDefault(name));
    }

    public async Task<bool> RestartAsync(string name, int stopTimeoutSeconds, CancellationToken cancellationToken)
    {
        lock (Calls) { Calls.Add($"restart:{name}:{stopTimeoutSeconds}"); }
        if (HoldRestart is { } hold)
        {
            await hold.Task;
        }

        return _containers.ContainsKey(name);
    }

    public int Restarts
    {
        get { lock (Calls) { return Calls.Count(call => call.StartsWith("restart:", StringComparison.Ordinal)); } }
    }
}

internal static class Http
{
    public static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<AgentErrorResponse>())?.Code;

    public static HttpStatusCode Status(this HttpResponseMessage response) => response.StatusCode;
}
