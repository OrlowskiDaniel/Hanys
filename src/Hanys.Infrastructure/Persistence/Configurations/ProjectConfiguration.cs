using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.HasKey(project => project.Id);
        builder.Property(project => project.Id).ValueGeneratedNever();

        builder.Property(project => project.Name).HasMaxLength(120);
        builder.Property(project => project.Slug).HasMaxLength(120);
        builder.Property(project => project.Summary).HasMaxLength(1000);
        builder.Property(project => project.RepositoryUrl).HasMaxLength(500);

        builder.HasIndex(project => project.Slug).IsUnique();
        builder.HasIndex(project => project.DisplayOrder);
    }
}
