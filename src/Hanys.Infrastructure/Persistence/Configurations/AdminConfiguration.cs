using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class AuditLogEntryConfiguration : IEntityTypeConfiguration<AuditLogEntry>
{
    public void Configure(EntityTypeBuilder<AuditLogEntry> builder)
    {
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).ValueGeneratedNever();
        builder.Property(entry => entry.ActorName).HasMaxLength(AuditLogEntry.ActorNameMaxLength);
        builder.Property(entry => entry.Action).HasMaxLength(AuditLogEntry.ActionMaxLength);
        builder.Property(entry => entry.Target).HasMaxLength(AuditLogEntry.TargetMaxLength);
        builder.Property(entry => entry.Details).HasMaxLength(AuditLogEntry.DetailsMaxLength);

        // Read newest first.
        builder.HasIndex(entry => entry.OccurredAtUtc).IsDescending();
    }
}

internal sealed class MaintenanceModeConfiguration : IEntityTypeConfiguration<MaintenanceMode>
{
    public void Configure(EntityTypeBuilder<MaintenanceMode> builder)
    {
        builder.ToTable("maintenance_mode", table =>
            table.HasCheckConstraint("ck_maintenance_mode_single_row", $"id = {MaintenanceMode.SingletonId}"));
        builder.HasKey(mode => mode.Id);
        builder.Property(mode => mode.Id).ValueGeneratedNever();
        builder.Property(mode => mode.Message).HasMaxLength(MaintenanceMode.MessageMaxLength);
        builder.Property(mode => mode.ChangedBy).HasMaxLength(MaintenanceMode.ChangedByMaxLength);
    }
}
