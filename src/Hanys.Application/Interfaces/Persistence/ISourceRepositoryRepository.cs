using Hanys.Domain.Entities;

namespace Hanys.Application.Interfaces.Persistence;

/// <summary>Synchronized GitHub repositories (<see cref="SourceRepository"/>).</summary>
public interface ISourceRepositoryRepository
{
    /// <summary>Every repository, removed ones included, tracked for updates. For the synchronizer.</summary>
    Task<IReadOnlyList<SourceRepository>> ListAllForSyncAsync(CancellationToken cancellationToken = default);

    /// <summary>Read-only list of the repositories that are not removed.</summary>
    Task<IReadOnlyList<SourceRepository>> ListActiveAsync(CancellationToken cancellationToken = default);

    Task<int> CountActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>Tracked for updates, removed or not; null if never synchronized.</summary>
    Task<SourceRepository?> GetByGitHubIdAsync(long gitHubId, CancellationToken cancellationToken = default);

    void Add(SourceRepository repository);
}

public interface IRepositorySyncRunRepository
{
    void Add(RepositorySyncRun run);

    /// <summary>The most recently started run, or null if none was recorded.</summary>
    Task<RepositorySyncRun?> GetLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes all but the <paramref name="keep"/> most recent runs, immediately (not on
    /// SaveChanges).</summary>
    /// <returns>The number of runs deleted.</returns>
    Task<int> DeleteAllButLatestAsync(int keep, CancellationToken cancellationToken = default);
}
