using Hanys.Application.Features.Audit;
using Hanys.Application.Features.Blog;
using Hanys.Application.Features.GitHubSync;
using Hanys.Application.Features.Maintenance;
using Hanys.Application.Features.Management;
using Hanys.Application.Features.Metrics;
using Hanys.Application.Features.Monitoring;
using Hanys.Application.Features.Projects;
using Hanys.Application.Features.Resume;
using Hanys.Application.Features.ServiceHealth;
using Hanys.Application.Features.ServiceNodes;
using Hanys.Application.Features.SiteStatus;
using Hanys.Application.Features.Topology;
using Hanys.Application.Interfaces.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hanys.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        // The web host replaces this with the signed-in admin.
        services.TryAddScoped<ICurrentActor, SystemActor>();
        services.AddScoped<AuditTrail>();
        services.AddScoped<IAuditQueries, AuditQueries>();
        services.AddSingleton<MaintenanceState>();
        services.AddScoped<MaintenanceService>();

        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<IBlogService, BlogService>();
        services.AddScoped<IServiceStatusQueries, ServiceStatusQueries>();
        services.AddScoped<IMetricQueries, MetricQueries>();
        services.AddScoped<MetricRetentionService>();

        // The state outlives polls (singleton); each poll gets its own scope for the DbContext.
        services.AddSingleton<MonitoringState>();
        services.AddScoped<MonitoringPoller>();
        services.AddSingleton<ILiveMonitoringQueries, LiveMonitoringQueries>();
        services.AddSingleton<IPublicMonitoringFeed, PublicMonitoringFeed>();

        services.AddSingleton<ServiceHealthTracker>();
        services.AddScoped<ServiceHealthChecker>();
        services.AddScoped<ServiceDefinitionSync>();
        services.AddSingleton<TopologyState>();

        services.AddSingleton<GitHubSyncState>();
        services.AddScoped<GitHubSynchronizer>();
        services.AddScoped<IRepositoryQueries, RepositoryQueries>();
        services.AddScoped<RepositoryAdministration>();
        services.AddScoped<ContainerManagement>();

        services.AddScoped<IPublicStatusQueries, PublicStatusQueries>();
        services.AddSingleton<IResumeQueries, ResumeQueries>();

        return services;
    }
}
