using Hanys.Application.Common;
using Hanys.Application.Interfaces.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hanys.Infrastructure.Persistence;

/// <summary>
/// Commits the scope's <see cref="ApplicationDbContext"/> and translates PostgreSQL unique
/// violations into an application exception, so the application layer never sees Npgsql types.
/// </summary>
internal sealed class UnitOfWork(ApplicationDbContext dbContext) : IUnitOfWork
{
    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            throw new UniqueConstraintViolationException(postgres.ConstraintName, exception);
        }
    }
}
