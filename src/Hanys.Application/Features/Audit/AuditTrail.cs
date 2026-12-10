using Hanys.Application.Interfaces.Identity;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;

namespace Hanys.Application.Features.Audit;

/// <summary>Stable action codes stored in the audit log.</summary>
public static class AuditActions
{
    public const string SignedIn = "auth.signed_in";
    public const string SignInDenied = "auth.sign_in_denied";
    public const string SignedOut = "auth.signed_out";
    public const string ProjectCreated = "project.created";
    public const string ProjectUpdated = "project.updated";
    public const string ProjectDeleted = "project.deleted";
    public const string BlogPostCreated = "blog.created";
    public const string BlogPostUpdated = "blog.updated";
    public const string BlogPostDeleted = "blog.deleted";
    public const string BlogPostPublished = "blog.published";
    public const string BlogPostUnpublished = "blog.unpublished";
    public const string BlogPostPinned = "blog.pinned";
    public const string BlogPostUnpinned = "blog.unpinned";
    public const string RepositoryDescriptionSet = "repository.description_set";
    public const string RepositoryDescriptionCleared = "repository.description_cleared";
    public const string MaintenanceEnabled = "maintenance.enabled";
    public const string MaintenanceDisabled = "maintenance.disabled";
    public const string GitHubSyncRequested = "github.sync_requested";
    public const string ContainerRestarted = "infra.container_restarted";
    public const string ContainerRestartFailed = "infra.container_restart_failed";
}

/// <summary>
/// Adds audit entries to the current unit of work. The caller saves, so an entry is stored in
/// the same transaction as the change it describes: no change without its entry, and no entry
/// for a change that failed.
/// </summary>
public sealed class AuditTrail(IAuditLogRepository entries, ICurrentActor currentActor, TimeProvider timeProvider)
{
    public async Task RecordAsync(string action, string? target, string? details = null, CancellationToken cancellationToken = default) =>
        Record(await currentActor.GetAsync(cancellationToken), action, target, details);

    public void Record(Actor actor, string action, string? target, string? details = null) =>
        entries.Add(AuditLogEntry.Create(timeProvider.GetUtcNow(), actor.Id, actor.Name, action, target, details));
}

public sealed record AuditEntryView(
    DateTimeOffset OccurredAtUtc,
    string ActorName,
    string Action,
    string? Target,
    string? Details);

public interface IAuditQueries
{
    Task<IReadOnlyList<AuditEntryView>> ListRecentAsync(int take, CancellationToken cancellationToken = default);
}

internal sealed class AuditQueries(IAuditLogRepository entries) : IAuditQueries
{
    public const int MaxTake = 500;

    public async Task<IReadOnlyList<AuditEntryView>> ListRecentAsync(int take, CancellationToken cancellationToken = default) =>
        (await entries.ListRecentAsync(Math.Clamp(take, 1, MaxTake), cancellationToken))
        .Select(entry => new AuditEntryView(entry.OccurredAtUtc, entry.ActorName, entry.Action, entry.Target, entry.Details))
        .ToList();
}
