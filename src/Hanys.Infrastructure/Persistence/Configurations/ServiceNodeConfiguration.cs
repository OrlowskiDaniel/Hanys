using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class ServiceNodeConfiguration : IEntityTypeConfiguration<ServiceNode>
{
    public void Configure(EntityTypeBuilder<ServiceNode> builder)
    {
        builder.HasKey(node => node.Id);
        builder.Property(node => node.Id).ValueGeneratedNever();

        builder.Property(node => node.Name).HasMaxLength(120);
        builder.Property(node => node.Slug).HasMaxLength(120);
        builder.Property(node => node.Description).HasMaxLength(1000);
        builder.Property(node => node.Status).HasConversion<string>().HasMaxLength(32);

        builder.HasIndex(node => node.Slug).IsUnique();

        // Topology tree. Restrict so a parent can't be deleted while it still has children.
        builder.HasOne(node => node.Parent)
            .WithMany(parent => parent.Children)
            .HasForeignKey(node => node.ParentId)
            .OnDelete(DeleteBehavior.Restrict);

        // Metrics belong to their node and are removed with it.
        builder.HasMany(node => node.Metrics)
            .WithOne(metric => metric.ServiceNode)
            .HasForeignKey(metric => metric.ServiceNodeId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
