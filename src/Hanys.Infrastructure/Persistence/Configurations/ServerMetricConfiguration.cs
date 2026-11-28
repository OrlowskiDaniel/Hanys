using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class ServerMetricConfiguration : IEntityTypeConfiguration<ServerMetric>
{
    public void Configure(EntityTypeBuilder<ServerMetric> builder)
    {
        builder.HasKey(metric => metric.Id);
        builder.Property(metric => metric.Id).UseIdentityAlwaysColumn();

        // Most queries are "latest metrics for a node", newest first.
        builder.HasIndex(metric => new { metric.ServiceNodeId, metric.RecordedAtUtc })
            .IsDescending(false, true);

        builder.ToTable(table =>
        {
            table.HasCheckConstraint("ck_server_metrics_cpu_usage_percent",
                "cpu_usage_percent >= 0 AND cpu_usage_percent <= 100");
            table.HasCheckConstraint("ck_server_metrics_memory",
                "memory_used_bytes >= 0 AND memory_used_bytes <= memory_total_bytes");
            table.HasCheckConstraint("ck_server_metrics_disk",
                "disk_used_bytes >= 0 AND disk_used_bytes <= disk_total_bytes");
            table.HasCheckConstraint("ck_server_metrics_uptime_seconds", "uptime_seconds >= 0");
        });
    }
}
