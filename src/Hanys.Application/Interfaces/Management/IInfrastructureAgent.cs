using Hanys.Application.Common;

namespace Hanys.Application.Interfaces.Management;

/// <param name="State">Docker's state, e.g. <c>running</c>; <c>missing</c> if the container doesn't exist.</param>
public sealed record ManagedContainer(string Name, string State, string? Health, DateTimeOffset? StartedAtUtc, bool CanRestart);

public sealed record ContainerRestart(string Name, DateTimeOffset RestartedAtUtc, TimeSpan Duration);

/// <summary>
/// The private management agent: the only way Hanys touches Docker. The agent decides what's
/// allowed; this side can only ask.
/// </summary>
public interface IInfrastructureAgent
{
    /// <summary>False when no agent is configured; every call then fails with <see cref="AgentErrors.NotConfigured"/>.</summary>
    bool IsConfigured { get; }

    Task<Result<IReadOnlyList<ManagedContainer>>> ListContainersAsync(CancellationToken cancellationToken = default);

    Task<Result<ContainerRestart>> RestartContainerAsync(string name, CancellationToken cancellationToken = default);
}

public static class AgentErrors
{
    public static readonly Error NotConfigured = Error.Unavailable("agent.not_configured", "No management agent is configured.");
    public static readonly Error Unreachable = Error.Unavailable("agent.unreachable", "The management agent could not be reached.");
    public static readonly Error Rejected = Error.Unavailable("agent.rejected", "The management agent rejected this app's signature. Check that both sides use the same key.");
    public static readonly Error NotAllowed = new("agent.not_allowed", "The agent doesn't allow that operation on that container.", ErrorType.Validation);
    public static readonly Error NotFound = Error.NotFound("agent.container_not_found", "No container has that name.");
    public static readonly Error Busy = Error.Conflict("agent.busy", "Another operation is in progress. Try again in a moment.");
    public static readonly Error CoolingDown = Error.Conflict("agent.cooling_down", "That container was restarted recently. Wait a couple of minutes.");
    public static readonly Error DockerUnavailable = Error.Unavailable("agent.docker_unavailable", "The agent couldn't reach Docker.");
    public static readonly Error Failed = Error.Unavailable("agent.failed", "The agent or Docker reported an error.");
}
