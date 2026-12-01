using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : DbContext(options)
{
    public DbSet<Project> Projects => Set<Project>();

    public DbSet<ServiceNode> ServiceNodes => Set<ServiceNode>();

    public DbSet<ServerMetric> ServerMetrics => Set<ServerMetric>();

    public DbSet<ServiceStatusChange> ServiceStatusChanges => Set<ServiceStatusChange>();

    public DbSet<SourceRepository> SourceRepositories => Set<SourceRepository>();

    public DbSet<RepositorySyncRun> RepositorySyncRuns => Set<RepositorySyncRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
}
