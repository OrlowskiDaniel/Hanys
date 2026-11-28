namespace Hanys.Application.Interfaces.Persistence;

/// <summary>Commits changes tracked by the repositories in the current scope.</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
