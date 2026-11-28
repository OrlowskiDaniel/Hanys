using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class ProjectConfiguration : IEntityTypeConfiguration<Project>
{
    public void Configure(EntityTypeBuilder<Project> builder)
    {
        builder.HasKey(project => project.Id);
        builder.Property(project => project.Id).ValueGeneratedNever();

        builder.Property(project => project.Name).HasMaxLength(Project.NameMaxLength);
        builder.Property(project => project.Slug)
            .HasConversion(ValueConverters.Slug)
            .HasMaxLength(Slug.MaxLength);
        builder.Property(project => project.Summary).HasMaxLength(Project.SummaryMaxLength);
        builder.Property(project => project.RepositoryUrl)
            .HasConversion(new UriToStringConverter())
            .HasMaxLength(Project.RepositoryUrlMaxLength);

        builder.HasIndex(project => project.Slug).IsUnique();
        builder.HasIndex(project => project.DisplayOrder);
    }
}
