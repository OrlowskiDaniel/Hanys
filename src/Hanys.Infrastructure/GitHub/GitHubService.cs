using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hanys.Application.Common;
using Hanys.Application.Interfaces.GitHub;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace Hanys.Infrastructure.GitHub;

/// <summary><see cref="IGitHubService"/> over the GitHub REST API, plus GraphQL for pins.</summary>
internal sealed partial class GitHubService(
    GitHubClient github,
    GitHubRateLimiter rateLimiter,
    IOptions<GitHubOptions> options,
    ILogger<GitHubService> logger) : IGitHubService
{
    /// <summary>100 per page x 10 pages; a guard against a pagination loop, not a real limit.</summary>
    internal const int MaxPages = 10;

    private const string PinnedQuery = """
        query($login: String!) {
          user(login: $login) {
            pinnedItems(first: 6, types: REPOSITORY) {
              nodes { ... on Repository { nameWithOwner } }
            }
          }
        }
        """;

    private string Username => options.Value.Username!;

    public bool IsConfigured => options.Value.IsConfigured;

    public GitHubRateLimit? CurrentRateLimit => rateLimiter.Get(GitHubClient.RestResource);

    public Task<Result<IReadOnlyList<GitHubRepository>>> GetPublicRepositoriesAsync(CancellationToken cancellationToken = default) =>
        CallAsync("list repositories", async ct =>
        {
            var repositories = new List<GitHubRepository>();
            string? next = $"users/{Uri.EscapeDataString(Username)}/repos?type=owner&sort=pushed&per_page=100";

            for (var page = 0; next is not null && page < MaxPages; page++)
            {
                var response = await github.GetAsync(next, GitHubRestJsonContext.Default.ListGitHubRepositoryDto, ct);
                repositories.AddRange((response.Value ?? []).Where(dto => !dto.Private).Select(ToRepository));
                next = response.NextPage?.AbsoluteUri;
            }

            return Result<IReadOnlyList<GitHubRepository>>.Success(repositories);
        }, cancellationToken);

    public Task<Result<IReadOnlyList<string>>> GetPinnedRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        if (options.Value.IsConfigured && !options.Value.HasToken)
        {
            return Task.FromResult(Result<IReadOnlyList<string>>.Failure(GitHubErrors.PinnedNotSupported));
        }

        return CallAsync("list pinned repositories", async ct =>
        {
            var data = await github.QueryGraphQlAsync(
                PinnedQuery,
                new Dictionary<string, string> { ["login"] = Username },
                GitHubGraphQlJsonContext.Default.GraphQlResponsePinnedData,
                ct);

            if (data.User is null)
            {
                return Result<IReadOnlyList<string>>.Failure(GitHubErrors.NotFound);
            }

            // Nodes are null for pinned gists, which "types: REPOSITORY" should already exclude.
            IReadOnlyList<string> names = data.User.PinnedItems.Nodes
                .Where(node => node is not null)
                .Select(node => node!.NameWithOwner)
                .ToList();
            return Result<IReadOnlyList<string>>.Success(names);
        }, cancellationToken);
    }

    public Task<Result<IReadOnlyList<GitHubLanguageShare>>> GetLanguagesAsync(string repository, CancellationToken cancellationToken = default)
    {
        var path = RepositoryPath(repository, "languages");
        return CallAsync("get languages", async ct =>
        {
            var response = await github.GetAsync(path, GitHubRestJsonContext.Default.DictionaryStringInt64, ct);
            var bytes = response.Value ?? [];
            var total = bytes.Values.Sum();

            IReadOnlyList<GitHubLanguageShare> languages = bytes
                .Where(language => language.Value > 0)
                .OrderByDescending(language => language.Value)
                .ThenBy(language => language.Key, StringComparer.Ordinal)
                .Select(language => new GitHubLanguageShare(
                    language.Key, language.Value, Math.Round(100.0 * language.Value / total, 1)))
                .ToList();
            return Result<IReadOnlyList<GitHubLanguageShare>>.Success(languages);
        }, cancellationToken);
    }

    public Task<Result<IReadOnlyList<GitHubCommit>>> GetRecentCommitsAsync(
        string repository, int count = 10, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 100);
        var path = RepositoryPath(repository, $"commits?per_page={count}");

        return CallAsync("get recent commits", async ct =>
        {
            try
            {
                var response = await github.GetAsync(path, GitHubRestJsonContext.Default.ListGitHubCommitDto, ct);
                IReadOnlyList<GitHubCommit> commits = (response.Value ?? []).Select(ToCommit).ToList();
                return Result<IReadOnlyList<GitHubCommit>>.Success(commits);
            }
            catch (GitHubApiException exception) when (exception.StatusCode == HttpStatusCode.Conflict)
            {
                // 409 "Git Repository is empty."
                return Result<IReadOnlyList<GitHubCommit>>.Success([]);
            }
        }, cancellationToken);
    }

    public Task<Result<IReadOnlyList<GitHubWeeklyCommits>>> GetCommitActivityAsync(
        string repository, CancellationToken cancellationToken = default)
    {
        var path = RepositoryPath(repository, "stats/commit_activity");
        return CallAsync("get commit activity", async ct =>
        {
            var response = await github.GetAsync(path, GitHubRestJsonContext.Default.ListGitHubCommitActivityDto, ct);

            // 202: GitHub started computing the statistics. 204: an empty repository.
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                return Result<IReadOnlyList<GitHubWeeklyCommits>>.Failure(GitHubErrors.StatisticsPending);
            }

            IReadOnlyList<GitHubWeeklyCommits> weeks = (response.Value ?? [])
                .OrderBy(week => week.Week)
                .Select(week => new GitHubWeeklyCommits(
                    DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(week.Week).UtcDateTime), week.Total))
                .ToList();
            return Result<IReadOnlyList<GitHubWeeklyCommits>>.Success(weeks);
        }, cancellationToken);
    }

    /// <summary>
    /// Runs a call and turns every GitHub problem into a fixed error. The cause is logged, not
    /// returned: GitHub's messages can mention token scopes and other details not meant for users.
    /// </summary>
    private async Task<Result<T>> CallAsync<T>(
        string operation, Func<CancellationToken, Task<Result<T>>> call, CancellationToken cancellationToken)
    {
        if (!options.Value.IsConfigured)
        {
            return Result<T>.Failure(GitHubErrors.NotConfigured);
        }

        try
        {
            return await call(cancellationToken);
        }
        catch (GitHubApiException exception)
        {
            switch (exception.Failure)
            {
                case GitHubFailure.RateLimited:
                    LogRateLimited(operation, exception.RetryAtUtc!.Value);
                    return Result<T>.Failure(GitHubErrors.RateLimited(exception.RetryAtUtc.Value));
                case GitHubFailure.Unauthorized:
                    LogUnauthorized(exception);
                    return Result<T>.Failure(GitHubErrors.Unauthorized);
                case GitHubFailure.Forbidden:
                    LogRefused(exception, operation);
                    return Result<T>.Failure(GitHubErrors.Forbidden);
                case GitHubFailure.NotFound:
                    LogNotFound(operation);
                    return Result<T>.Failure(GitHubErrors.NotFound);
                default:
                    LogFailed(exception, operation);
                    return Result<T>.Failure(GitHubErrors.Unavailable);
            }
        }
        catch (Exception exception) when (IsUnavailable(exception) && !cancellationToken.IsCancellationRequested)
        {
            LogUnavailable(exception, operation, exception.GetType().Name);
            return Result<T>.Failure(GitHubErrors.Unavailable);
        }
    }

    // Connection errors, a timeout, an open circuit breaker or unreadable JSON.
    // Programming errors (ArgumentException, NullReferenceException...) still propagate.
    private static bool IsUnavailable(Exception exception) =>
        exception is HttpRequestException
            or JsonException
            or ExecutionRejectedException
            or TaskCanceledException;

    /// <exception cref="ArgumentException">Not a valid repository name. Checked because the name
    /// becomes part of the URL path; "..", "/" or "?" would change which endpoint is called.</exception>
    private string RepositoryPath(string repository, string endpoint)
    {
        if (string.IsNullOrEmpty(repository) || !RepositoryNamePattern().IsMatch(repository) || repository is "." or "..")
        {
            throw new ArgumentException($"'{repository}' is not a valid repository name.", nameof(repository));
        }

        return $"repos/{Uri.EscapeDataString(Username ?? string.Empty)}/{repository}/{endpoint}";
    }

    private static GitHubRepository ToRepository(GitHubRepositoryDto dto) => new(
        Id: dto.Id,
        Name: dto.Name,
        FullName: dto.FullName,
        Description: string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description.Trim(),
        HtmlUrl: new Uri(dto.HtmlUrl),
        Homepage: Uri.TryCreate(dto.Homepage, UriKind.Absolute, out var homepage)
            && (homepage.Scheme == Uri.UriSchemeHttps || homepage.Scheme == Uri.UriSchemeHttp)
                ? homepage
                : null,
        PrimaryLanguage: dto.Language,
        Topics: dto.Topics ?? [],
        Statistics: new GitHubRepositoryStatistics(dto.StargazersCount, dto.ForksCount, dto.OpenIssuesCount, dto.Size),
        IsFork: dto.Fork,
        IsArchived: dto.Archived,
        DefaultBranch: dto.DefaultBranch ?? "main",
        CreatedAtUtc: dto.CreatedAt.ToUniversalTime(),
        UpdatedAtUtc: dto.UpdatedAt.ToUniversalTime(),
        PushedAtUtc: dto.PushedAt?.ToUniversalTime());

    private static GitHubCommit ToCommit(GitHubCommitDto dto)
    {
        var message = dto.Commit.Message;
        var lineEnd = message.IndexOfAny(['\r', '\n']);

        return new GitHubCommit(
            Sha: dto.Sha,
            Message: (lineEnd < 0 ? message : message[..lineEnd]).Trim(),
            AuthorName: dto.Commit.Author?.Name,
            AuthorLogin: dto.Author?.Login,
            CommittedAtUtc: (dto.Commit.Committer?.Date ?? dto.Commit.Author?.Date ?? DateTimeOffset.UnixEpoch).ToUniversalTime(),
            HtmlUrl: new Uri(dto.HtmlUrl));
    }

    // GitHub allows letters, digits, '.', '-' and '_', up to 100 characters.
    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepositoryNamePattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub rate limit reached during '{Operation}'; requests resume at {RetryAt:u}")]
    private partial void LogRateLimited(string operation, DateTimeOffset retryAt);

    [LoggerMessage(Level = LogLevel.Error, Message = "GitHub rejected the token (401). Check GitHub:Token: it may be expired or revoked")]
    private partial void LogUnauthorized(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub refused '{Operation}' (403). The token may lack access")]
    private partial void LogRefused(Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub found nothing for '{Operation}' (404)")]
    private partial void LogNotFound(string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub request '{Operation}' failed")]
    private partial void LogFailed(Exception exception, string operation);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub is unavailable for '{Operation}' ({Reason})")]
    private partial void LogUnavailable(Exception exception, string operation, string reason);
}
