using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Application.Features.ServiceHealth;

/// <summary>
/// Makes service_nodes match the configured definitions: creates new services, updates names,
/// visibility and parents. Configuration is the source of truth. Nodes whose definition was
/// removed are left alone, so their history stays queryable.
/// </summary>
public sealed partial class ServiceDefinitionSync(
    IOptions<ServiceCheckOptions> options,
    IServiceNodeRepository nodes,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ServiceDefinitionSync> logger)
{
    /// <returns>False while some service's parent isn't registered yet, so the caller can retry
    /// sooner than the normal sync interval.</returns>
    public async Task<bool> SyncAsync(CancellationToken cancellationToken)
    {
        var allParentsResolved = true;
        foreach (var definition in options.Value.Services)
        {
            var slug = Slug.Create(definition.Slug);
            var node = await nodes.GetBySlugAsync(slug, cancellationToken);
            if (node is null)
            {
                node = ServiceNode.Create(definition.Name, slug, definition.Description, timeProvider.GetUtcNow(), definition.Kind, definition.Public);
                nodes.Add(node);
                LogRegistered(definition.Slug);
            }
            else
            {
                node.UpdateDetails(definition.Name, slug, definition.Description);
                node.Classify(definition.Kind, definition.Public);
            }

            allParentsResolved &= await SyncParentAsync(node, definition, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return allParentsResolved;
    }

    private async Task<bool> SyncParentAsync(ServiceNode node, MonitoredServiceDefinition definition, CancellationToken cancellationToken)
    {
        if (definition.Parent is null)
        {
            node.DetachFromParent();
            return true;
        }

        var parent = await nodes.GetBySlugAsync(Slug.Create(definition.Parent), cancellationToken);
        if (parent is null)
        {
            // Typically the host, registered by the metrics poller after its first poll. A sync
            // shortly after attaches it; until then the service is shown without a parent.
            LogParentNotYetKnown(definition.Slug, definition.Parent);
            return false;
        }

        if (node.ParentId != parent.Id)
        {
            node.AttachTo(parent);
        }

        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Registered monitored service '{Slug}'")]
    private partial void LogRegistered(string slug);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Service '{Slug}' waits for its parent '{Parent}' to be registered")]
    private partial void LogParentNotYetKnown(string slug, string parent);
}
