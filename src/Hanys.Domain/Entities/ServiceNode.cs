using Hanys.Domain.Common;
using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;

namespace Hanys.Domain.Entities;

/// <summary>
/// A node in the homelab topology: a host, a container or a service.
/// Nodes form a tree, for example a host that runs several containers.
/// </summary>
/// <remarks>
/// Metrics are not a navigation on this type: they are high-volume time series and are
/// read through their own repository instead of being loaded with the node.
/// </remarks>
public sealed class ServiceNode
{
    public const int NameMaxLength = 120;
    public const int DescriptionMaxLength = 1000;

    private readonly List<ServiceNode> _children = [];

    private ServiceNode()
    {
        // Required by EF Core.
    }

    public Guid Id { get; private set; }

    public string Name { get; private set; } = null!;

    public Slug Slug { get; private set; } = null!;

    public string? Description { get; private set; }

    public ServiceStatus Status { get; private set; }

    public ServiceNodeKind Kind { get; private set; }

    /// <summary>
    /// Whether the node may appear on the public site. False by default: a configured service is
    /// only shown once it's explicitly marked public, because its name says what software runs there.
    /// </summary>
    public bool IsPublic { get; private set; }

    public Guid? ParentId { get; private set; }

    public ServiceNode? Parent { get; private set; }

    public IReadOnlyCollection<ServiceNode> Children => _children.AsReadOnly();

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public static ServiceNode Create(
        string name,
        Slug slug,
        string? description,
        DateTimeOffset nowUtc,
        ServiceNodeKind kind = ServiceNodeKind.Service,
        bool isPublic = false)
    {
        var now = Guard.Utc(nowUtc, nameof(nowUtc));
        var node = new ServiceNode
        {
            Id = Guid.CreateVersion7(now),
            Status = ServiceStatus.Unknown,
            CreatedAtUtc = now
        };
        node.Classify(kind, isPublic);

        node.UpdateDetails(name, slug, description);
        return node;
    }

    public void UpdateDetails(string name, Slug slug, string? description)
    {
        ArgumentNullException.ThrowIfNull(slug);

        Name = Guard.RequiredText(name, NameMaxLength, "Service node name");
        Slug = slug;
        Description = Guard.OptionalText(description, DescriptionMaxLength, "Service node description");
    }

    public void Classify(ServiceNodeKind kind, bool isPublic)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new DomainValidationException($"Unknown service node kind '{kind}'.");
        }

        Kind = kind;
        IsPublic = isPublic;
    }

    /// <summary>
    /// Applies a health-check result. Returns the transition to store as history, or null when
    /// the status didn't change (history records transitions, not every check).
    /// </summary>
    public ServiceStatusChange? RecordStatus(ServiceStatus status, DateTimeOffset atUtc, string? reason)
    {
        var previous = Status;
        return ChangeStatus(status) ? ServiceStatusChange.Create(Id, previous, status, atUtc, reason) : null;
    }

    /// <returns><see langword="true"/> when the status actually changed.</returns>
    public bool ChangeStatus(ServiceStatus status)
    {
        if (!Enum.IsDefined(status))
        {
            throw new DomainValidationException($"Unknown service status '{status}'.");
        }

        if (Status == status)
        {
            return false;
        }

        Status = status;
        return true;
    }

    /// <summary>
    /// Moves this node under <paramref name="parent"/>, rejecting moves that would create a cycle.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The parent's ancestor chain is not fully loaded, so a cycle could not be ruled out.
    /// </exception>
    public void AttachTo(ServiceNode parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        for (var ancestor = parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Id == Id)
            {
                throw new DomainValidationException("A service node cannot be its own ancestor.");
            }

            // A foreign key without its navigation means the chain was cut off while loading.
            // Refuse rather than risk missing a cycle further up.
            if (ancestor.Parent is null && ancestor.ParentId is not null)
            {
                throw new InvalidOperationException(
                    $"The ancestors of service node '{ancestor.Slug}' are not loaded, so the move cannot be validated.");
            }
        }

        Parent?._children.Remove(this);
        Parent = parent;
        ParentId = parent.Id;
        parent._children.Add(this);
    }

    public void DetachFromParent()
    {
        Parent?._children.Remove(this);
        Parent = null;
        ParentId = null;
    }
}
