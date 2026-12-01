using System.Globalization;
using Hanys.Application.Common;
using Hanys.Application.Features.Audit;
using Hanys.Application.Interfaces.Management;
using Hanys.Application.Interfaces.Persistence;

namespace Hanys.Application.Features.Management;

/// <summary>
/// Container operations for the admin area. Every restart attempt is audited with its outcome,
/// successful or not: a failed restart of a production container is worth knowing about too.
/// The agent keeps its own log of the same operations.
/// </summary>
public sealed class ContainerManagement(IInfrastructureAgent agent, AuditTrail audit, IUnitOfWork unitOfWork)
{
    public bool IsConfigured => agent.IsConfigured;

    public Task<Result<IReadOnlyList<ManagedContainer>>> ListAsync(CancellationToken cancellationToken = default) =>
        agent.ListContainersAsync(cancellationToken);

    public async Task<Result<ContainerRestart>> RestartAsync(string name, CancellationToken cancellationToken = default)
    {
        var result = await agent.RestartContainerAsync(name, cancellationToken);

        // Not configured means nothing was attempted; there's nothing to record.
        if (result.IsSuccess || result.Error != AgentErrors.NotConfigured)
        {
            if (result.IsSuccess)
            {
                await audit.RecordAsync(AuditActions.ContainerRestarted, name,
                    $"Took {result.Value.Duration.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s.", cancellationToken);
            }
            else
            {
                await audit.RecordAsync(AuditActions.ContainerRestartFailed, name, result.Error.Code, cancellationToken);
            }

            // CancellationToken.None: the restart happened (or was refused) whether or not the
            // admin's page is still open, so the record must be written.
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }

        return result;
    }
}
