using Hanys.Domain.Entities;
using Hanys.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence;

/// <summary>
/// The application's data plus the ASP.NET Core Identity tables (users, roles, logins), so both
/// live in one database and one migration history.
/// </summary>
public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Project> Projects => Set<Project>();

    public DbSet<BlogPost> BlogPosts => Set<BlogPost>();

    public DbSet<ServiceNode> ServiceNodes => Set<ServiceNode>();

    public DbSet<ServerMetric> ServerMetrics => Set<ServerMetric>();

    public DbSet<ServiceStatusChange> ServiceStatusChanges => Set<ServiceStatusChange>();

    public DbSet<SourceRepository> SourceRepositories => Set<SourceRepository>();

    public DbSet<RepositorySyncRun> RepositorySyncRuns => Set<RepositorySyncRun>();

    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();

    public DbSet<MaintenanceMode> MaintenanceModes => Set<MaintenanceMode>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Identity's own model first; the configurations below may refine it.
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
