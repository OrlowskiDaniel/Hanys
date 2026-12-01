using System.Text.Json;
using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Hanys.Infrastructure.Persistence.Configurations;

internal sealed class SourceRepositoryConfiguration : IEntityTypeConfiguration<SourceRepository>
{
    public void Configure(EntityTypeBuilder<SourceRepository> builder)
    {
        builder.HasKey(repository => repository.Id);
        builder.Property(repository => repository.Id).ValueGeneratedNever();
        builder.Property(repository => repository.GitHubId).HasColumnName("github_id");
        builder.Property(repository => repository.CreatedOnGitHubAtUtc).HasColumnName("created_on_github_at_utc");
        builder.HasIndex(repository => repository.GitHubId).IsUnique();

        builder.Property(repository => repository.Name).HasMaxLength(SourceRepository.NameMaxLength);
        builder.Property(repository => repository.FullName).HasMaxLength(SourceRepository.FullNameMaxLength);
        builder.Property(repository => repository.Description).HasMaxLength(SourceRepository.DescriptionMaxLength);
        builder.Property(repository => repository.CustomDescription).HasMaxLength(SourceRepository.DescriptionMaxLength);
        builder.Ignore(repository => repository.DisplayDescription);
        builder.Property(repository => repository.HtmlUrl)
            .HasConversion(url => url.AbsoluteUri, value => new Uri(value))
            .HasMaxLength(SourceRepository.UrlMaxLength);
        builder.Property(repository => repository.Homepage)
            .HasConversion(new UriToStringConverter())
            .HasMaxLength(SourceRepository.UrlMaxLength);
        builder.Property(repository => repository.PrimaryLanguage).HasMaxLength(SourceRepository.LanguageMaxLength);
        builder.Property(repository => repository.DefaultBranch).HasMaxLength(SourceRepository.BranchMaxLength);

        // Topics as a native text[]; the small detail lists as jsonb. They are always read and
        // written whole with their repository, so separate tables would only add joins.
        builder.Ignore(repository => repository.Topics);
        builder.Property<List<string>>("_topics").HasColumnName("topics");

        Json<RepositoryLanguage>(builder, nameof(SourceRepository.Languages), "_languages", "languages");
        Json<RepositoryCommit>(builder, nameof(SourceRepository.RecentCommits), "_recentCommits", "recent_commits");
        Json<WeeklyCommitCount>(builder, nameof(SourceRepository.CommitActivity), "_commitActivity", "commit_activity");

        builder.Ignore(repository => repository.IsRemoved);
    }

    private static void Json<T>(EntityTypeBuilder<SourceRepository> builder, string property, string field, string column)
    {
        builder.Ignore(property);
        builder.Property<List<T>>(field)
            .HasColumnName(column)
            .HasColumnType("jsonb")
            .HasConversion(JsonColumn<T>.Converter, JsonColumn<T>.Comparer);
    }

    private static class JsonColumn<T>
    {
        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

        public static readonly ValueConverter<List<T>, string> Converter = new(
            value => JsonSerializer.Serialize(value, Options),
            json => JsonSerializer.Deserialize<List<T>>(json, Options) ?? new List<T>());

        // The domain replaces these lists rather than mutating them; compare by content anyway,
        // so an identical refresh doesn't issue an UPDATE.
        public static readonly ValueComparer<List<T>> Comparer = new(
            (left, right) => left!.SequenceEqual(right!),
            list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item)),
            list => list.ToList());
    }
}

internal sealed class RepositorySyncRunConfiguration : IEntityTypeConfiguration<RepositorySyncRun>
{
    public void Configure(EntityTypeBuilder<RepositorySyncRun> builder)
    {
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).UseIdentityAlwaysColumn();
        builder.Property(run => run.Outcome).HasConversion<string>().HasMaxLength(16);
        builder.Property(run => run.ErrorCode).HasMaxLength(RepositorySyncRun.ErrorCodeMaxLength);
        builder.Ignore(run => run.Duration);

        // "The latest run" and pruning to the most recent N.
        builder.HasIndex(run => run.StartedAtUtc).IsDescending();
    }
}
