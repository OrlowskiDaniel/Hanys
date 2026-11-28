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

        builder.Property(metric => metric.CpuUsage)
            .HasConversion(ValueConverters.Percentage)
            .HasColumnName("cpu_usage_percent");

        // Value objects are stored inline as memory_used_bytes, memory_total_bytes, etc.
        builder.ComplexProperty(metric => metric.Memory);
        builder.ComplexProperty(metric => metric.Disk);

        builder.Property(metric => metric.Uptime)
            .HasConversion(ValueConverters.WholeSeconds)
            .HasColumnName("uptime_seconds");

        // Metrics belong to their node and are removed with it. There is no navigation:
        // metrics are queried through their repository, never loaded with the node.
        builder.HasOne<ServiceNode>()
            .WithMany()
            .HasForeignKey(metric => metric.ServiceNodeId)
            .OnDelete(DeleteBehavior.Cascade);

        // Most queries are "latest metrics for a node", newest first.
        builder.HasIndex(metric => new { metric.ServiceNodeId, metric.RecordedAtUtc })
            .IsDescending(false, true);

        // Retention deletes by age across all nodes. Rows are appended roughly in time
        // order, so a BRIN index stays tiny while still letting the purge skip fresh data.
        builder.HasIndex(metric => metric.RecordedAtUtc)
            .HasDatabaseName("ix_server_metrics_recorded_at_utc_brin")
            .HasMethod("brin");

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
