using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class BlogPostConfiguration : IEntityTypeConfiguration<BlogPost>
{
    public void Configure(EntityTypeBuilder<BlogPost> builder)
    {
        builder.HasKey(post => post.Id);
        builder.Property(post => post.Id).ValueGeneratedNever();

        builder.Property(post => post.Title).HasMaxLength(BlogPost.TitleMaxLength);
        builder.Property(post => post.Slug)
            .HasConversion(ValueConverters.Slug)
            .HasMaxLength(Slug.MaxLength);
        builder.Property(post => post.Summary).HasMaxLength(BlogPost.SummaryMaxLength);
        builder.Property(post => post.Content).HasMaxLength(BlogPost.ContentMaxLength);
        builder.Property(post => post.Category).HasMaxLength(BlogPost.CategoryMaxLength);
        builder.Property(post => post.CategorySlug)
            .HasConversion(ValueConverters.Slug)
            .HasMaxLength(Slug.MaxLength);
        builder.Ignore(post => post.IsPublished);

        builder.ToTable(table => table.HasCheckConstraint("ck_blog_posts_reading_minutes", "reading_minutes >= 1"));

        builder.HasIndex(post => post.Slug).IsUnique();
        // The public list: published posts, pinned first, newest first.
        builder.HasIndex(post => new { post.IsPinned, post.PublishedAtUtc });
    }
}
