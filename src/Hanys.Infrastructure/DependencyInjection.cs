using System.Net;
using System.Net.Http.Headers;
using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Features.Metrics;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Interfaces.GitHub;
using Hanys.Application.Interfaces.Management;
using Hanys.Application.Interfaces.Monitoring;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Infrastructure.BackgroundJobs;
using Hanys.Infrastructure.GitHub;
using Hanys.Infrastructure.Management;
using Hanys.Infrastructure.Monitoring;
using Hanys.Infrastructure.Monitoring.Prometheus;
using Hanys.Infrastructure.Monitoring.ServiceChecks;
using Hanys.Infrastructure.Persistence;
using Hanys.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.AddPersistence();
        services.AddMonitoring();
        services.AddGitHub();
        services.AddBackgroundJobs();
        services.AddManagementAgent();
        return services;
    }

    private static void AddManagementAgent(this IServiceCollection services)
    {
        services.AddOptions<ManagementAgentOptions>()
            .BindConfiguration(ManagementAgentOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ManagementAgentOptions>, OptionsValidator<ManagementAgentOptions>>(
            _ => new OptionsValidator<ManagementAgentOptions>(options => options.Validate()));

        services.AddTransient<AgentSigningHandler>();
        services.AddHttpClient<IInfrastructureAgent, ManagementAgentClient>((serviceProvider, client) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<ManagementAgentOptions>>().Value;
                // Unconfigured: never used (the client checks first), but HttpClient wants an address.
                client.BaseAddress = options.BaseUrl ?? new Uri("http://agent.invalid");
                client.Timeout = options.Timeout;
            })
            .AddHttpMessageHandler<AgentSigningHandler>();
    }

    private static void AddPersistence(this IServiceCollection services)
    {
        // Configuration is read lazily so test hosts and environment variables can override it.
        services.AddOptions<DatabaseOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                configuration.GetSection(DatabaseOptions.SectionName).Bind(options);
                options.ConnectionString =
                    configuration.GetConnectionString(DatabaseOptions.ConnectionStringName) ?? options.ConnectionString;
            })
            .Validate(options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                $"Connection string 'ConnectionStrings:{DatabaseOptions.ConnectionStringName}' is not configured. " +
                "Set it with 'dotnet user-secrets' locally or the 'ConnectionStrings__Hanys' environment variable.")
            .Validate(options => options.CommandTimeoutSeconds > 0,
                $"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.CommandTimeoutSeconds)} must be greater than zero.")
            .Validate(options => options.MaxRetryCount >= 0,
                $"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.MaxRetryCount)} cannot be negative.")
            .ValidateOnStart();

        services.AddDbContext<ApplicationDbContext>((serviceProvider, builder) =>
            builder.UseHanysNpgsql(serviceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value));

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IBlogPostRepository, BlogPostRepository>();
        services.AddScoped<IServiceNodeRepository, ServiceNodeRepository>();
        services.AddScoped<IServerMetricRepository, ServerMetricRepository>();
        services.AddScoped<IServiceStatusChangeRepository, ServiceStatusChangeRepository>();
        services.AddScoped<ISourceRepositoryRepository, SourceRepositoryRepository>();
        services.AddScoped<IRepositorySyncRunRepository, RepositorySyncRunRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IMaintenanceModeRepository, MaintenanceModeRepository>();
    }

    private static void AddMonitoring(this IServiceCollection services)
    {
        services.AddOptions<PrometheusOptions>()
            .BindConfiguration(PrometheusOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PrometheusOptions>, OptionsValidator<PrometheusOptions>>(
            _ => new OptionsValidator<PrometheusOptions>(options => options.Validate()));

        // Typed client from IHttpClientFactory: pooled handlers, DNS refresh, and one place to
        // configure how Hanys talks to Prometheus.
        services.AddHttpClient<PrometheusClient>((serviceProvider, client) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<PrometheusOptions>>().Value;
                // Relative request paths only resolve under the base path if it ends with '/'.
                client.BaseAddress = new Uri(options.BaseUrl.AbsoluteUri.TrimEnd('/') + "/");
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                // The resilience pipeline below enforces the real timeouts. This is only a backstop.
                client.Timeout = options.TotalTimeout + TimeSpan.FromSeconds(5);
            })
            // Outermost to innermost: total timeout -> retry -> circuit breaker -> per-attempt timeout.
            .AddStandardResilienceHandler()
            .Configure((HttpStandardResilienceOptions resilience, IServiceProvider serviceProvider) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<PrometheusOptions>>().Value;

                resilience.TotalRequestTimeout.Timeout = options.TotalTimeout;
                resilience.AttemptTimeout.Timeout = options.AttemptTimeout;

                // Retries cover blips such as a Prometheus restart. Short, jittered back-off:
                // the caller is a dashboard poll, so a fast "unavailable" beats a long wait.
                resilience.Retry.MaxRetryAttempts = options.MaxRetryAttempts;
                resilience.Retry.Delay = TimeSpan.FromMilliseconds(500);
                resilience.Retry.DisableForUnsafeHttpMethods();

                // The defaults (100 requests in 30s before tripping) suit busy services. Hanys
                // makes a few calls per poll, so trip after a handful of failures and then fail
                // fast for 15s instead of hammering a struggling Prometheus.
                // The breaker counts attempts, retries included. Requiring two calls' worth means
                // one call's retries can never trip it on their own (otherwise the breaker would
                // silently cap MaxRetryAttempts); it opens once a second call also fails.
                resilience.CircuitBreaker.MinimumThroughput = 2 * (options.MaxRetryAttempts + 1);
                resilience.CircuitBreaker.FailureRatio = 0.5;
                resilience.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
                // The resilience library requires at least twice the attempt timeout.
                resilience.CircuitBreaker.SamplingDuration =
                    TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(30).Ticks, options.AttemptTimeout.Ticks * 2));
            });

        services.AddScoped<IMonitoringService, PrometheusMonitoringService>();

        // Service health checks: definitions from configuration, one named HttpClient per service.
        services.AddOptions<ServiceCheckOptions>()
            .BindConfiguration(ServiceCheckOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ServiceCheckOptions>, OptionsValidator<ServiceCheckOptions>>(
            _ => new OptionsValidator<ServiceCheckOptions>(options => options.Validate()));
        services.AddSingleton<IConfigureOptions<HttpClientFactoryOptions>, ServiceCheckHttpClients>();
        services.AddSingleton<IServiceProbe, ServiceProbe>();
    }

    private static void AddGitHub(this IServiceCollection services)
    {
        services.AddOptions<GitHubOptions>()
            .BindConfiguration(GitHubOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GitHubOptions>, OptionsValidator<GitHubOptions>>(
            _ => new OptionsValidator<GitHubOptions>(options => options.Validate()));

        // Rate limits and ETags must outlive the transient typed client.
        services.AddSingleton<GitHubRateLimiter>();
        services.AddSingleton<GitHubResponseCache>();

        services.AddHttpClient<GitHubClient>((serviceProvider, client) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<GitHubOptions>>().Value;
                client.BaseAddress = new Uri(options.ApiBaseUrl.AbsoluteUri.TrimEnd('/') + "/");
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                // GitHub rejects requests without a User-Agent.
                client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Hanys", "1.0"));
                client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
                if (options.HasToken)
                {
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
                }

                client.Timeout = options.TotalTimeout + TimeSpan.FromSeconds(5);
            })
            // Same pipeline as Prometheus: total timeout -> retry -> circuit breaker -> attempt timeout.
            .AddStandardResilienceHandler()
            .Configure((HttpStandardResilienceOptions resilience, IServiceProvider serviceProvider) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<GitHubOptions>>().Value;

                resilience.TotalRequestTimeout.Timeout = options.TotalTimeout;
                resilience.AttemptTimeout.Timeout = options.AttemptTimeout;

                // A 429 is a rate limit, not a blip: retrying spends more of the limit and can
                // turn a secondary limit into a ban. GitHubRateLimiter handles it instead, so it
                // is neither retried nor counted by the circuit breaker.
                resilience.Retry.ShouldHandle = args => ValueTask.FromResult(IsTransient(args.Outcome));
                resilience.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(IsTransient(args.Outcome));
                resilience.Retry.MaxRetryAttempts = options.MaxRetryAttempts;
                resilience.Retry.Delay = TimeSpan.FromSeconds(1);
                resilience.Retry.DisableForUnsafeHttpMethods();

                resilience.CircuitBreaker.MinimumThroughput = 2 * (options.MaxRetryAttempts + 1);
                resilience.CircuitBreaker.FailureRatio = 0.5;
                resilience.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
                resilience.CircuitBreaker.SamplingDuration =
                    TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(60).Ticks, options.AttemptTimeout.Ticks * 2));

                static bool IsTransient(Polly.Outcome<HttpResponseMessage> outcome) =>
                    HttpClientResiliencePredicates.IsTransient(outcome)
                    && outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests;
            });

        services.AddScoped<IGitHubService, GitHubService>();

        services.AddOptions<GitHubSyncOptions>()
            .BindConfiguration(GitHubSyncOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GitHubSyncOptions>, OptionsValidator<GitHubSyncOptions>>(
            _ => new OptionsValidator<GitHubSyncOptions>(options => options.Validate()));

        // In-process cache for the repository list (no distributed cache: one app instance).
        // Entries set their own expiry from GitHub:Sync:CacheDuration and are cleared by tag
        // after every sync.
        services.AddHybridCache(cache =>
        {
            cache.MaximumPayloadBytes = 4 * 1024 * 1024;
            cache.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(5),
                LocalCacheExpiration = TimeSpan.FromMinutes(5)
            };
        });

        services.AddHostedService<GitHubSyncBackgroundService>();
    }

    private static void AddBackgroundJobs(this IServiceCollection services)
    {
        services.AddOptions<MetricRetentionOptions>()
            .BindConfiguration(MetricRetentionOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MetricRetentionOptions>, OptionsValidator<MetricRetentionOptions>>(
            _ => new OptionsValidator<MetricRetentionOptions>(options => options.Validate()));

        services.AddHostedService<MetricRetentionBackgroundService>();
        services.AddHostedService<MaintenanceStateLoader>();

        services.AddOptions<MonitoringPollingOptions>()
            .BindConfiguration(MonitoringPollingOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MonitoringPollingOptions>, OptionsValidator<MonitoringPollingOptions>>(
            _ => new OptionsValidator<MonitoringPollingOptions>(options => options.Validate()));
        services.AddHostedService<MonitoringBackgroundService>();
        services.AddHostedService<ServiceHealthCheckBackgroundService>();

        services.AddOptions<PublicMonitoringOptions>()
            .BindConfiguration(PublicMonitoringOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PublicMonitoringOptions>, OptionsValidator<PublicMonitoringOptions>>(
            _ => new OptionsValidator<PublicMonitoringOptions>(options => options.Validate()));
    }

    /// <summary>Reports every problem from an options class's own Validate() method at start-up.</summary>
    private sealed class OptionsValidator<TOptions>(Func<TOptions, IEnumerable<string>> validate)
        : IValidateOptions<TOptions> where TOptions : class
    {
        public ValidateOptionsResult Validate(string? name, TOptions options)
        {
            var errors = validate(options).ToList();
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
