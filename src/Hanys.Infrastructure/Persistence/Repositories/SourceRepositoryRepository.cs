using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence.Repositories;

internal sealed class SourceRepositoryRepository(ApplicationDbContext dbContext) : ISourceRepositoryRepository
{
    public async Task<IReadOnlyList<SourceRepository>> ListAllForSyncAsync(CancellationToken cancellationToken = default) =>
        await dbContext.SourceRepositories.ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SourceRepository>> ListActiveAsync(CancellationToken cancellationToken = default) =>
        await dbContext.SourceRepositories
            .AsNoTracking()
            .Where(repository => repository.RemovedAtUtc == null)
            .ToListAsync(cancellationToken);

    public Task<int> CountActiveAsync(CancellationToken cancellationToken = default) =>
        dbContext.SourceRepositories.CountAsync(repository => repository.RemovedAtUtc == null, cancellationToken);

    public Task<SourceRepository?> GetByGitHubIdAsync(long gitHubId, CancellationToken cancellationToken = default) =>
        dbContext.SourceRepositories.SingleOrDefaultAsync(repository => repository.GitHubId == gitHubId, cancellationToken);

    public void Add(SourceRepository repository) => dbContext.SourceRepositories.Add(repository);
}

internal sealed class RepositorySyncRunRepository(ApplicationDbContext dbContext) : IRepositorySyncRunRepository
{
    public void Add(RepositorySyncRun run) => dbContext.RepositorySyncRuns.Add(run);

    public Task<RepositorySyncRun?> GetLatestAsync(CancellationToken cancellationToken = default) =>
        dbContext.RepositorySyncRuns
            .AsNoTracking()
            .OrderByDescending(run => run.StartedAtUtc)
            .ThenByDescending(run => run.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<int> DeleteAllButLatestAsync(int keep, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(keep, 1);

        // The id of the oldest run worth keeping; ids grow with start time, so everything below it goes.
        var cutoff = await dbContext.RepositorySyncRuns
            .OrderByDescending(run => run.Id)
            .Skip(keep - 1)
            .Select(run => (long?)run.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return cutoff is null
            ? 0
            : await dbContext.RepositorySyncRuns.Where(run => run.Id < cutoff).ExecuteDeleteAsync(cancellationToken);
    }
}
