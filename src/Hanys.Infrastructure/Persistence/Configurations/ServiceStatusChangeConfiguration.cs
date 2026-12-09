using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class ServiceStatusChangeConfiguration : IEntityTypeConfiguration<ServiceStatusChange>
{
    public void Configure(EntityTypeBuilder<ServiceStatusChange> builder)
    {
        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).UseIdentityAlwaysColumn();
        builder.Property(change => change.FromStatus).HasConversion<string>().HasMaxLength(32);
        builder.Property(change => change.ToStatus).HasConversion<string>().HasMaxLength(32);
        builder.Property(change => change.Reason).HasMaxLength(ServiceStatusChange.ReasonMaxLength);

        // History belongs to its node and goes with it.
        builder.HasOne<ServiceNode>()
            .WithMany()
            .HasForeignKey(change => change.ServiceNodeId)
            .OnDelete(DeleteBehavior.Cascade);

        // "Changes for this service in this window" and "the last change before it".
        builder.HasIndex(change => new { change.ServiceNodeId, change.ChangedAtUtc }).IsDescending(false, true);
    }
}
