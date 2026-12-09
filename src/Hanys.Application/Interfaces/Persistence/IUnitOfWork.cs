namespace Hanys.Application.Interfaces.Persistence;

/// <summary>Commits changes tracked by the repositories in the current scope.</summary>
public interface IUnitOfWork
{
    /// <exception cref="Common.UniqueConstraintViolationException">A unique constraint was violated.</exception>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
