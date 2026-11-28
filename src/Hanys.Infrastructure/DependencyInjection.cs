using Hanys.Application.Features.Metrics;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Infrastructure.BackgroundJobs;
using Hanys.Infrastructure.Persistence;
using Hanys.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClient();
        services.AddPersistence();
        services.AddBackgroundJobs();
        return services;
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

        services.AddScoped<IUnitOfWork>(serviceProvider => serviceProvider.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<IProjectRepository, ProjectRepository>();
        services.AddScoped<IServiceNodeRepository, ServiceNodeRepository>();
        services.AddScoped<IServerMetricRepository, ServerMetricRepository>();
    }

    private static void AddBackgroundJobs(this IServiceCollection services)
    {
        services.AddOptions<MetricRetentionOptions>()
            .BindConfiguration(MetricRetentionOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<MetricRetentionOptions>, MetricRetentionOptionsValidator>();

        services.AddHostedService<MetricRetentionBackgroundService>();
    }

    private sealed class MetricRetentionOptionsValidator : IValidateOptions<MetricRetentionOptions>
    {
        public ValidateOptionsResult Validate(string? name, MetricRetentionOptions options)
        {
            var errors = options.Validate().ToList();
            return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
        }
    }
}
