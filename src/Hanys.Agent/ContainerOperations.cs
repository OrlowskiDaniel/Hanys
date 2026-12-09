using System.Collections.Concurrent;
using System.Diagnostics;
using Hanys.Agent.Docker;
using Hanys.Contracts.Agent;
using Microsoft.Extensions.Options;

namespace Hanys.Agent;

public enum OperationOutcome
{
    Succeeded,
    InvalidName,
    NotAllowed,
    NotFound,
    Busy,
    CoolingDown,
    DockerUnavailable,
    DockerFailed
}

public sealed record OperationResult<T>(OperationOutcome Outcome, T? Value = default, TimeSpan? RetryAfter = null);

/// <summary>
/// The agent's operations, each checked against the allowlist before Docker is called. Restarts
/// run one at a time across the agent, and each container has a cooldown, so a stuck button or a
/// replayed-then-rejected request can't turn into a restart loop.
/// </summary>
public sealed partial class ContainerOperations(
    IDockerEngine docker,
    RestartGuard guard,
    IOptions<AgentOptions> options,
    TimeProvider timeProvider,
    ILogger<ContainerOperations> logger)
{
    /// <summary>Every allowlisted container with its state. Containers that don't exist show as <c>missing</c>.</summary>
    public async Task<OperationResult<IReadOnlyList<AgentContainerResponse>>> ListAsync(string keyId, string? clientIp, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var containers = new List<AgentContainerResponse>();
        try
        {
            foreach (var (name, policy) in options.Value.Containers.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                var operations = policy.Operations.Distinct().Order().ToList();
                if (!operations.Contains(AgentOperation.Inspect))
                {
                    containers.Add(new AgentContainerResponse(name, "not-inspectable", null, null, operations));
                    continue;
                }

                var container = await docker.InspectAsync(name, cancellationToken);
                containers.Add(container is not null && container.Name == name
                    ? new AgentContainerResponse(name, container.State, container.Health, container.StartedAtUtc, operations)
                    : new AgentContainerResponse(name, "missing", null, null, operations));
            }
        }
        catch (Exception exception) when (exception is DockerUnavailableException or DockerFailedException)
        {
            var outcome = exception is DockerUnavailableException ? OperationOutcome.DockerUnavailable : OperationOutcome.DockerFailed;
            Log(AgentOperation.Inspect, "*", keyId, clientIp, outcome, started, exception);
            return new(outcome);
        }

        Log(AgentOperation.Inspect, "*", keyId, clientIp, OperationOutcome.Succeeded, started);
        return new(OperationOutcome.Succeeded, containers);
    }

    public async Task<OperationResult<AgentRestartResponse>> RestartAsync(string name, string keyId, string? clientIp, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var settings = options.Value;

        if (!AgentOptions.IsValidContainerName(name))
        {
            return Finish(new(OperationOutcome.InvalidName), "(invalid)");
        }

        if (!settings.Allows(name, AgentOperation.Restart))
        {
            return Finish(new(OperationOutcome.NotAllowed), name);
        }

        if (!await guard.Gate.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            return Finish(new(OperationOutcome.Busy), name);
        }

        try
        {
            var now = timeProvider.GetUtcNow();
            if (guard.LastRestart.TryGetValue(name, out var last) && now - last < settings.RestartCooldown)
            {
                return Finish(new(OperationOutcome.CoolingDown, RetryAfter: settings.RestartCooldown - (now - last)), name);
            }

            // Docker resolves a name or an id prefix. Check that the name really belongs to a
            // container called exactly that, so an allowlisted string can't reach another one.
            var container = await docker.InspectAsync(name, cancellationToken);
            if (container is null || container.Name != name)
            {
                return Finish(new(OperationOutcome.NotFound), name);
            }

            if (!await docker.RestartAsync(name, settings.RestartStopTimeoutSeconds, cancellationToken))
            {
                return Finish(new(OperationOutcome.NotFound), name);
            }

            var finished = timeProvider.GetUtcNow();
            guard.LastRestart[name] = finished;
            return Finish(new(OperationOutcome.Succeeded,
                new AgentRestartResponse(name, finished, Stopwatch.GetElapsedTime(started).TotalMilliseconds)), name);
        }
        catch (DockerUnavailableException exception)
        {
            return Finish(new(OperationOutcome.DockerUnavailable), name, exception);
        }
        catch (DockerFailedException exception)
        {
            return Finish(new(OperationOutcome.DockerFailed), name, exception);
        }
        finally
        {
            guard.Gate.Release();
        }

        OperationResult<AgentRestartResponse> Finish(OperationResult<AgentRestartResponse> result, string target, Exception? exception = null)
        {
            Log(AgentOperation.Restart, target, keyId, clientIp, result.Outcome, started, exception);
            return result;
        }
    }

    private void Log(AgentOperation operation, string container, string keyId, string? clientIp, OperationOutcome outcome, long started, Exception? exception = null)
    {
        var durationMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (outcome == OperationOutcome.Succeeded)
        {
            LogOperation(logger, LogLevel.Information, operation, container, keyId, clientIp, outcome, durationMs, null);
        }
        else
        {
            LogOperation(logger, outcome is OperationOutcome.DockerFailed or OperationOutcome.DockerUnavailable ? LogLevel.Error : LogLevel.Warning,
                operation, container, keyId, clientIp, outcome, durationMs, exception);
        }
    }

    [LoggerMessage(Message = "Agent operation {Operation} on {Container} by key {KeyId} from {ClientIp}: {Outcome} in {DurationMs:F0} ms")]
    private static partial void LogOperation(ILogger logger, LogLevel level, AgentOperation operation, string container, string keyId,
        string? clientIp, OperationOutcome outcome, double durationMs, Exception? exception);
}

/// <summary>State that outlives a request (singleton): the one-at-a-time gate and each container's last restart.</summary>
public sealed class RestartGuard
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public ConcurrentDictionary<string, DateTimeOffset> LastRestart { get; } = new(StringComparer.Ordinal);
}
