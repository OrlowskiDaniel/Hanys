using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Hanys.Application;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.ServiceHealth;

/// <summary>The real probe and its per-service HttpClients, against real sockets.</summary>
public sealed class ServiceProbeTests(FakeServiceServer server) : IClassFixture<FakeServiceServer>, IAsyncDisposable
{
    private ServiceProvider? _services;

    /// <summary>Wires the definitions through AddInfrastructure, so each gets its named client.</summary>
    private IServiceProbe Probe(params MonitoredServiceDefinition[] definitions)
    {
        _services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:Hanys"] = "Host=unused" }).Build())
            .AddLogging()
            .AddApplication()
            .AddInfrastructure()
            .Configure<ServiceCheckOptions>(options => options.Services = [.. definitions])
            .BuildServiceProvider();
        return _services.GetRequiredService<IServiceProbe>();
    }

    private MonitoredServiceDefinition Http(string path, Action<MonitoredServiceDefinition>? configure = null)
    {
        var definition = new MonitoredServiceDefinition
        {
            Slug = "svc-" + path.Trim('/'), Name = path, Url = server.Url(path), Timeout = TimeSpan.FromSeconds(2)
        };
        configure?.Invoke(definition);
        return definition;
    }

    private async Task<ProbeResult> CheckAsync(MonitoredServiceDefinition definition) =>
        await Probe(definition).ProbeAsync(definition, CancellationToken.None);

    [Fact]
    public async Task A_healthy_endpoint_is_up()
    {
        var result = await CheckAsync(Http("/ok"));

        Assert.True(result.Succeeded);
        Assert.Equal("ok", result.Code);
    }

    [Theory]
    [InlineData("/down", "http_503")]
    [InlineData("/teapot", "http_418")]
    public async Task An_error_status_is_down_with_its_code(string path, string code)
    {
        var result = await CheckAsync(Http(path));

        Assert.False(result.Succeeded);
        Assert.Equal(code, result.Code);
    }

    [Fact]
    public async Task A_redirect_counts_as_up_and_is_not_followed()
    {
        // A login redirect proves the app answers; following it would hit a 404 here.
        Assert.True((await CheckAsync(Http("/login"))).Succeeded);
    }

    [Fact]
    public async Task Expected_status_codes_can_be_configured()
    {
        Assert.True((await CheckAsync(Http("/teapot", d => d.ExpectedStatusCodes = [418]))).Succeeded);
        Assert.False((await CheckAsync(Http("/ok", d => d.ExpectedStatusCodes = [204]))).Succeeded);
    }

    [Fact]
    public async Task Per_service_headers_are_sent()
    {
        Assert.False((await CheckAsync(Http("/needs-header"))).Succeeded);
        Assert.True((await CheckAsync(Http("/needs-header", d => d.Headers["X-Probe"] = "secret"))).Succeeded);
    }

    [Fact]
    public async Task A_hanging_service_times_out_after_its_own_timeout()
    {
        var stopwatch = Stopwatch.StartNew();

        var result = await CheckAsync(Http("/hang", d => d.Timeout = TimeSpan.FromMilliseconds(500)));

        Assert.Equal("timeout", result.Code);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(400), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_slow_answer_still_succeeds_and_reports_its_duration()
    {
        var result = await CheckAsync(Http("/slow"));

        Assert.True(result.Succeeded);
        Assert.True(result.Duration >= TimeSpan.FromMilliseconds(600), $"{result.Duration}");
    }

    [Fact]
    public async Task Nothing_listening_is_a_connection_failure_with_no_address_in_the_code()
    {
        var definition = new MonitoredServiceDefinition
        {
            Slug = "gone", Name = "Gone", Url = new Uri($"http://127.0.0.1:{FakeServiceServer.ClosedPort()}/"), Timeout = TimeSpan.FromSeconds(4)
        };

        var result = await CheckAsync(definition);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Code, new[] { "connection_failed", "timeout" }); // Windows retries refused connects for ~2 s.
        Assert.DoesNotContain("127.0.0.1", result.Code);
    }

    [Fact]
    public async Task An_unknown_host_is_a_dns_error()
    {
        var result = await CheckAsync(new MonitoredServiceDefinition
        {
            Slug = "nowhere", Name = "Nowhere", Url = new Uri("http://hanys-does-not-exist.invalid/"), Timeout = TimeSpan.FromSeconds(4)
        });

        Assert.Equal("dns_error", result.Code);
    }

    [Fact]
    public async Task A_tcp_check_succeeds_on_an_open_port_and_fails_on_a_closed_one()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var open = new MonitoredServiceDefinition
        {
            Slug = "db", Name = "DB", Type = ServiceCheckType.Tcp, Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port
        };
        var closed = new MonitoredServiceDefinition
        {
            Slug = "db-closed", Name = "DB", Type = ServiceCheckType.Tcp, Host = "127.0.0.1", Port = FakeServiceServer.ClosedPort(),
            Timeout = TimeSpan.FromSeconds(4)
        };
        var probe = Probe(open, closed);

        Assert.True((await probe.ProbeAsync(open, CancellationToken.None)).Succeeded);
        Assert.False((await probe.ProbeAsync(closed, CancellationToken.None)).Succeeded);
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }
    }
}
