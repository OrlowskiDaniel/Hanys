namespace Hanys.Application.Common;

/// <summary>
/// Thrown by <see cref="Interfaces.Persistence.IUnitOfWork"/> when a save breaks a unique constraint,
/// for example when two requests claim the same slug at the same time.
/// </summary>
public sealed class UniqueConstraintViolationException(string? constraintName, Exception innerException)
    : Exception($"A unique constraint was violated ({constraintName ?? "unknown"}).", innerException)
{
    public string? ConstraintName { get; } = constraintName;
}
