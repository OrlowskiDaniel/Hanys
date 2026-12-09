using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.Extensions.Caching.Hybrid;

namespace Hanys.Application.Features.GitHubSync;

/// <summary>A synchronized repository as the admin area shows it.</summary>
public sealed record AdminRepositoryView(
    long GitHubId,
    string FullName,
    string HtmlUrl,
    string? GitHubDescription,
    string? CustomDescription,
    DateTimeOffset? CustomDescriptionUpdatedAtUtc,
    bool IsArchived,
    int? PinnedPosition);

/// <summary>
/// Admin actions on synchronized repositories: description overrides and "Sync now". GitHub
/// stays the source of truth for everything else.
/// </summary>
public sealed class RepositoryAdministration(
    ISourceRepositoryRepository repositories,
    IUnitOfWork unitOfWork,
    AuditTrail audit,
    HybridCache cache,
    GitHubSyncState syncState,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<AdminRepositoryView>> ListAsync(CancellationToken cancellationToken = default) =>
        (await repositories.ListActiveAsync(cancellationToken))
        .OrderBy(repository => repository.PinnedPosition ?? int.MaxValue)
        .ThenBy(repository => repository.Name, StringComparer.OrdinalIgnoreCase)
        .Select(repository => new AdminRepositoryView(
            repository.GitHubId,
            repository.FullName,
            repository.HtmlUrl.AbsoluteUri,
            repository.Description,
            repository.CustomDescription,
            repository.CustomDescriptionUpdatedAtUtc,
            repository.IsArchived,
            repository.PinnedPosition))
        .ToList();

    /// <summary>Sets the public description; blank text goes back to GitHub's.</summary>
    public async Task<Result> SetDescriptionAsync(long gitHubId, string? text, CancellationToken cancellationToken = default)
    {
        if (text?.Trim().Length > SourceRepository.DescriptionMaxLength)
        {
            var errors = new ValidationErrors();
            errors.Add("description", $"Description must be at most {SourceRepository.DescriptionMaxLength} characters.");
            return errors.ToError();
        }

        var repository = await repositories.GetByGitHubIdAsync(gitHubId, cancellationToken);
        if (repository is null || repository.IsRemoved)
        {
            return Error.NotFound("repository.not_found", $"Repository {gitHubId} was not found.");
        }

        if (!repository.SetCustomDescription(text, timeProvider.GetUtcNow()))
        {
            return Result.Success();
        }

        await audit.RecordAsync(
            repository.CustomDescription is null ? AuditActions.RepositoryDescriptionCleared : AuditActions.RepositoryDescriptionSet,
            repository.FullName,
            repository.CustomDescription,
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // The public list is cached; show the new text on the next page view.
        await cache.RemoveByTagAsync(GitHubSynchronizer.CacheTag, cancellationToken);
        return Result.Success();
    }

    /// <summary>Asks the scheduler for a run now. Audited only when accepted.</summary>
    public async Task<ManualSyncRequest> RequestSyncAsync(CancellationToken cancellationToken = default)
    {
        var outcome = syncState.RequestRun(timeProvider.GetUtcNow());
        if (outcome == ManualSyncRequest.Accepted)
        {
            await audit.RecordAsync(AuditActions.GitHubSyncRequested, "github", cancellationToken: cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return outcome;
    }
}
