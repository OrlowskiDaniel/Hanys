using Hanys.Domain.Common;

namespace Hanys.Domain.Entities;

/// <summary>
/// A public GitHub repository, as last synchronized. GitHub is the source of truth: Hanys never
/// edits these, it only mirrors them so the public site can show repositories without calling
/// GitHub on every page view.
/// </summary>
public sealed class SourceRepository
{
    public const int NameMaxLength = 100;
    public const int FullNameMaxLength = 140;
    public const int DescriptionMaxLength = 1000;
    public const int UrlMaxLength = 500;
    public const int LanguageMaxLength = 100;
    public const int BranchMaxLength = 255;
    public const int MaxRecentCommits = 20;

    private List<string> _topics = [];
    private List<RepositoryLanguage> _languages = [];
    private List<RepositoryCommit> _recentCommits = [];
    private List<WeeklyCommitCount> _commitActivity = [];

    private SourceRepository()
    {
        // Required by EF Core.
    }

    public Guid Id { get; private set; }

    /// <summary>GitHub's numeric id. Stable across renames and transfers, unlike the name.</summary>
    public long GitHubId { get; private set; }

    public string Name { get; private set; } = null!;

    /// <summary><c>owner/name</c>.</summary>
    public string FullName { get; private set; } = null!;

    /// <summary>GitHub's description, as last synchronized.</summary>
    public string? Description { get; private set; }

    /// <summary>
    /// The admin's own description, shown instead of GitHub's. Synchronization never touches it,
    /// so it survives every sync; null shows GitHub's.
    /// </summary>
    public string? CustomDescription { get; private set; }

    public DateTimeOffset? CustomDescriptionUpdatedAtUtc { get; private set; }

    /// <summary>What the public site shows.</summary>
    public string? DisplayDescription => CustomDescription ?? Description;

    public Uri HtmlUrl { get; private set; } = null!;

    public Uri? Homepage { get; private set; }

    public string? PrimaryLanguage { get; private set; }

    public IReadOnlyList<string> Topics => _topics;

    public int Stars { get; private set; }

    public int Forks { get; private set; }

    public int OpenIssues { get; private set; }

    public int SizeKilobytes { get; private set; }

    public bool IsFork { get; private set; }

    public bool IsArchived { get; private set; }

    public string DefaultBranch { get; private set; } = null!;

    /// <summary>When the repository was created on GitHub.</summary>
    public DateTimeOffset CreatedOnGitHubAtUtc { get; private set; }

    /// <summary>The last push to any branch. Null for an empty repository.</summary>
    public DateTimeOffset? PushedAtUtc { get; private set; }

    /// <summary>1-based position among the profile's pinned repositories; null when not pinned.</summary>
    public int? PinnedPosition { get; private set; }

    /// <summary>Largest share first.</summary>
    public IReadOnlyList<RepositoryLanguage> Languages => _languages;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<RepositoryCommit> RecentCommits => _recentCommits;

    /// <summary>Commits per week for the last year, oldest week first.</summary>
    public IReadOnlyList<WeeklyCommitCount> CommitActivity => _commitActivity;

    public DateTimeOffset FirstSyncedAtUtc { get; private set; }

    /// <summary>When the metadata (name, description, statistics...) was last confirmed.</summary>
    public DateTimeOffset LastSyncedAtUtc { get; private set; }

    /// <summary>When languages, commits and activity were all last refreshed; null until then.</summary>
    public DateTimeOffset? DetailsSyncedAtUtc { get; private set; }

    /// <summary>The <see cref="PushedAtUtc"/> the details were refreshed for. A newer push means
    /// they are out of date.</summary>
    public DateTimeOffset? DetailsPushedAtUtc { get; private set; }

    /// <summary>
    /// Set when the repository disappeared from the public list (deleted, renamed away or made
    /// private). Kept rather than deleted, so it returns with its history if it reappears.
    /// </summary>
    public DateTimeOffset? RemovedAtUtc { get; private set; }

    public bool IsRemoved => RemovedAtUtc is not null;

    public static SourceRepository Create(long gitHubId, SourceRepositoryInfo info, DateTimeOffset nowUtc)
    {
        if (gitHubId <= 0)
        {
            throw new DomainValidationException("GitHub id must be positive.");
        }

        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        var repository = new SourceRepository
        {
            Id = Guid.CreateVersion7(now),
            GitHubId = gitHubId,
            FirstSyncedAtUtc = now
        };

        repository.Apply(info, now);
        return repository;
    }

    /// <returns>True when anything visible changed.</returns>
    public bool Update(SourceRepositoryInfo info, DateTimeOffset nowUtc)
    {
        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        var before = Snapshot();
        var wasRemoved = IsRemoved;

        Apply(info, now);
        return wasRemoved || !before.Equals(Snapshot());
    }

    /// <returns>True when the repository was not already marked removed.</returns>
    public bool MarkRemoved(DateTimeOffset nowUtc)
    {
        if (IsRemoved)
        {
            return false;
        }

        RemovedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        PinnedPosition = null;
        return true;
    }

    /// <summary>Sets or (with blank text) clears the custom description.</summary>
    /// <returns>True when it changed.</returns>
    public bool SetCustomDescription(string? text, DateTimeOffset nowUtc)
    {
        var value = Guard.OptionalText(text, DescriptionMaxLength, "Custom description");
        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        if (value == CustomDescription)
        {
            return false;
        }

        CustomDescription = value;
        CustomDescriptionUpdatedAtUtc = now;
        return true;
    }

    public void SetPinnedPosition(int? position)
    {
        if (position is < 1)
        {
            throw new DomainValidationException("Pinned position starts at 1.");
        }

        PinnedPosition = position;
    }

    /// <summary>True when languages, commits or activity should be fetched again.</summary>
    public bool DetailsAreStale(DateTimeOffset nowUtc, TimeSpan maxAge) =>
        DetailsSyncedAtUtc is not { } synced
        || DetailsPushedAtUtc != PushedAtUtc
        || nowUtc - synced >= maxAge;

    public void UpdateLanguages(IEnumerable<RepositoryLanguage> languages) =>
        _languages = languages.OrderByDescending(language => language.Bytes).ToList();

    public void UpdateRecentCommits(IEnumerable<RepositoryCommit> commits)
    {
        var list = commits.OrderByDescending(commit => commit.CommittedAtUtc).ToList();
        if (list.Count > MaxRecentCommits)
        {
            throw new DomainValidationException($"At most {MaxRecentCommits} recent commits are kept.");
        }

        _recentCommits = list;
    }

    public void UpdateCommitActivity(IEnumerable<WeeklyCommitCount> weeks) =>
        _commitActivity = weeks.OrderBy(week => week.WeekStart).ToList();

    /// <summary>Records that every detail was refreshed for the current push.</summary>
    public void MarkDetailsSynced(DateTimeOffset nowUtc)
    {
        DetailsSyncedAtUtc = Guard.Utc(nowUtc, nameof(nowUtc));
        DetailsPushedAtUtc = PushedAtUtc;
    }

    private void Apply(SourceRepositoryInfo info, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(info);

        Name = Guard.RequiredText(info.Name, NameMaxLength, "Repository name");
        FullName = Guard.RequiredText(info.FullName, FullNameMaxLength, "Repository full name");
        // GitHub allows longer descriptions than we show; cut rather than reject the whole repository.
        Description = Truncate(Guard.OptionalText(info.Description, int.MaxValue, "Description"), DescriptionMaxLength);
        HtmlUrl = Guard.OptionalHttpUrl(info.HtmlUrl, UrlMaxLength, "Repository URL")
            ?? throw new DomainValidationException("Repository URL is required.");
        Homepage = info.Homepage is { } homepage && homepage.AbsoluteUri.Length <= UrlMaxLength
            ? Guard.OptionalHttpUrl(homepage, UrlMaxLength, "Homepage")
            : null;
        PrimaryLanguage = Guard.OptionalText(info.PrimaryLanguage, LanguageMaxLength, "Primary language");
        _topics = info.Topics.Where(topic => !string.IsNullOrWhiteSpace(topic)).Distinct().ToList();
        Stars = NotNegative(info.Stars, "Stars");
        Forks = NotNegative(info.Forks, "Forks");
        OpenIssues = NotNegative(info.OpenIssues, "Open issues");
        SizeKilobytes = NotNegative(info.SizeKilobytes, "Size");
        IsFork = info.IsFork;
        IsArchived = info.IsArchived;
        DefaultBranch = Guard.RequiredText(info.DefaultBranch, BranchMaxLength, "Default branch");
        CreatedOnGitHubAtUtc = Guard.Utc(info.CreatedAtUtc, "Created at");
        PushedAtUtc = info.PushedAtUtc?.ToUniversalTime();
        LastSyncedAtUtc = now;
        RemovedAtUtc = null;
    }

    private object Snapshot() => (
        Name, FullName, Description, HtmlUrl, Homepage, PrimaryLanguage, string.Join('\n', _topics),
        Stars, Forks, OpenIssues, SizeKilobytes, (IsFork, IsArchived, DefaultBranch, PushedAtUtc));

    private static int NotNegative(int value, string name) =>
        value < 0 ? throw new DomainValidationException($"{name} cannot be negative.") : value;

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..(maxLength - 1)].TrimEnd() + "…";
}

/// <summary>The metadata GitHub reports for a repository, in the shape the entity stores.</summary>
public sealed record SourceRepositoryInfo(
    string Name,
    string FullName,
    string? Description,
    Uri HtmlUrl,
    Uri? Homepage,
    string? PrimaryLanguage,
    IReadOnlyList<string> Topics,
    int Stars,
    int Forks,
    int OpenIssues,
    int SizeKilobytes,
    bool IsFork,
    bool IsArchived,
    string DefaultBranch,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? PushedAtUtc);

/// <param name="Percentage">0 to 100.</param>
public sealed record RepositoryLanguage(string Name, long Bytes, double Percentage);

/// <param name="Message">First line only.</param>
public sealed record RepositoryCommit(
    string Sha,
    string Message,
    string? AuthorName,
    string? AuthorLogin,
    DateTimeOffset CommittedAtUtc,
    Uri Url);

public sealed record WeeklyCommitCount(DateOnly WeekStart, int Commits);
