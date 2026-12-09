using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class ServiceNodeConfiguration : IEntityTypeConfiguration<ServiceNode>
{
    public void Configure(EntityTypeBuilder<ServiceNode> builder)
    {
        builder.HasKey(node => node.Id);
        builder.Property(node => node.Id).ValueGeneratedNever();

        builder.Property(node => node.Name).HasMaxLength(ServiceNode.NameMaxLength);
        builder.Property(node => node.Slug)
            .HasConversion(ValueConverters.Slug)
            .HasMaxLength(Slug.MaxLength);
        builder.Property(node => node.Description).HasMaxLength(ServiceNode.DescriptionMaxLength);
        builder.Property(node => node.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(node => node.Kind).HasConversion<string>().HasMaxLength(16);

        builder.HasIndex(node => node.Slug).IsUnique();

        // Topology tree. Restrict so a parent can't be deleted while it still has children.
        builder.HasOne(node => node.Parent)
            .WithMany(parent => parent.Children)
            .HasForeignKey(node => node.ParentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Navigation(node => node.Children).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
