using Hanys.Application;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Infrastructure;
using Hanys.Infrastructure.GitHub;
using Hanys.IntegrationTests.Monitoring;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Time.Testing;

namespace Hanys.IntegrationTests.GitHub;

/// <summary>
/// Builds IGitHubService through the real AddInfrastructure() registration. Only the network is
/// replaced, retry back-off is removed, and the clock is fake so rate-limit resets can be tested.
/// </summary>
internal static class GitHubServiceFactory
{
    public const string Username = "octo-dev";
    public const string Token = "test-token";

    public static GitHubTestHost Create(StubPrometheusHandler stub, IDictionary<string, string?>? settings = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["GitHub:Username"] = Username,
            ["GitHub:Token"] = Token,
            ["GitHub:ApiBaseUrl"] = "https://api.github.test",
            ["ConnectionStrings:Hanys"] = "Host=unused",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .AddSingleton<TimeProvider>(clock)
            .AddLogging()
            .AddApplication()
            .AddInfrastructure();

        services.AddHttpClient<GitHubClient>().ConfigurePrimaryHttpMessageHandler(() => stub);
        services.PostConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);

        var provider = services.BuildServiceProvider(validateScopes: true);
        var github = provider.CreateScope().ServiceProvider.GetRequiredService<IGitHubService>();
        return new GitHubTestHost(provider, github, clock);
    }
}

internal sealed record GitHubTestHost(ServiceProvider Services, IGitHubService GitHub, FakeTimeProvider Clock) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Services.DisposeAsync();
}
