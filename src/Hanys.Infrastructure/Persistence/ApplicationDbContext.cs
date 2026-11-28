using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence;

public sealed class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : DbContext(options), IUnitOfWork
{
    public DbSet<Project> Projects => Set<Project>();

    public DbSet<ServiceNode> ServiceNodes => Set<ServiceNode>();

    public DbSet<ServerMetric> ServerMetrics => Set<ServerMetric>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
}
