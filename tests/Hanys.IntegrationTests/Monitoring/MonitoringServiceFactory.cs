using Hanys.Application;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Infrastructure;
using Hanys.Infrastructure.Monitoring.Prometheus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Hanys.IntegrationTests.Monitoring;

/// <summary>
/// Builds IMonitoringService through the real AddInfrastructure() registration: same typed
/// client, same resilience pipeline. Only the network (primary handler) is replaced, and retry
/// back-off is removed so tests stay fast.
/// </summary>
internal static class MonitoringServiceFactory
{
    public static (ServiceProvider Services, IMonitoringService Monitoring) Create(
        StubPrometheusHandler stub,
        IDictionary<string, string?>? settings = null,
        Action<HttpStandardResilienceOptions>? resilience = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Monitoring:Prometheus:BaseUrl"] = "http://prometheus.test:9090",
            // AddInfrastructure also registers persistence; it's never used in these tests.
            ["ConnectionStrings:Hanys"] = "Host=unused",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .AddLogging()
            .AddApplication()
            .AddInfrastructure();

        services.AddHttpClient<PrometheusClient>().ConfigurePrimaryHttpMessageHandler(() => stub);
        services.PostConfigureAll<HttpStandardResilienceOptions>(options =>
        {
            options.Retry.Delay = TimeSpan.Zero;
            resilience?.Invoke(options);
        });

        var provider = services.BuildServiceProvider(validateScopes: true);
        var monitoring = provider.CreateScope().ServiceProvider.GetRequiredService<IMonitoringService>();
        return (provider, monitoring);
    }
}
