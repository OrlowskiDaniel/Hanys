namespace Hanys.Application.Interfaces.Identity;

/// <summary>Who is making a change, for the audit log.</summary>
/// <param name="Id">The account id, or null for the system.</param>
public sealed record Actor(Guid? Id, string Name)
{
    public static readonly Actor System = new(null, "system");
}

/// <summary>The signed-in admin in the current scope. The web layer provides it.</summary>
public interface ICurrentActor
{
    Task<Actor> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>The default outside a web request: background jobs and tests act as the system.</summary>
internal sealed class SystemActor : ICurrentActor
{
    public Task<Actor> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Actor.System);
}
