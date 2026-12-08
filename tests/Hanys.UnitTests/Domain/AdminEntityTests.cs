using Hanys.Domain.Common;
using Hanys.Domain.Entities;
using Hanys.Domain.Enums;

namespace Hanys.UnitTests.Domain;

public sealed class MaintenanceModeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Starts_disabled_as_the_single_row_changed_by_the_system()
    {
        var mode = MaintenanceMode.CreateDisabled(Now);

        Assert.Equal(MaintenanceMode.SingletonId, mode.Id);
        Assert.False(mode.IsEnabled);
        Assert.Null(mode.Message);
        Assert.Equal("system", mode.ChangedBy);
        Assert.Equal(Now, mode.ChangedAtUtc);
    }

    [Fact]
    public void Set_records_who_changed_it_and_when_in_utc()
    {
        var mode = MaintenanceMode.CreateDisabled(Now);
        var later = new DateTimeOffset(2026, 12, 8, 11, 0, 0, TimeSpan.FromHours(1));

        mode.Set(true, "  Upgrading the database.  ", " octo-admin ", later);

        Assert.True(mode.IsEnabled);
        Assert.Equal("Upgrading the database.", mode.Message);
        Assert.Equal("octo-admin", mode.ChangedBy);
        Assert.Equal(later.ToUniversalTime(), mode.ChangedAtUtc);
        Assert.Equal(TimeSpan.Zero, mode.ChangedAtUtc.Offset);
    }

    [Fact]
    public void A_blank_message_is_stored_as_none()
    {
        var mode = MaintenanceMode.CreateDisabled(Now);

        mode.Set(true, "   ", "octo-admin", Now);

        Assert.Null(mode.Message);
    }

    [Fact]
    public void Message_and_actor_are_validated()
    {
        var mode = MaintenanceMode.CreateDisabled(Now);

        Assert.Throws<DomainValidationException>(() =>
            mode.Set(true, new string('x', MaintenanceMode.MessageMaxLength + 1), "octo-admin", Now));
        Assert.Throws<DomainValidationException>(() => mode.Set(true, null, " ", Now));
        Assert.Throws<DomainValidationException>(() => mode.Set(true, null, "octo-admin", default));
    }
}

public sealed class AuditLogEntryRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_entry_without_an_actor_id_is_allowed_for_system_actions()
    {
        var entry = AuditLogEntry.Create(Now, null, "system", "github.sync_requested", null, null);

        Assert.Null(entry.ActorId);
        Assert.Equal("system", entry.ActorName);
        Assert.Null(entry.Target);
        Assert.Null(entry.Details);
    }

    [Fact]
    public void Ids_sort_in_the_order_entries_happened()
    {
        // Version 7 GUIDs start with the timestamp, so the primary key index is also a time index.
        var first = AuditLogEntry.Create(Now, null, "system", "a", null, null);
        var second = AuditLogEntry.Create(Now.AddMilliseconds(5), null, "system", "b", null, null);

        Assert.Equal(7, first.Id.Version);
        Assert.True(first.Id.CompareTo(second.Id) < 0);
    }

    [Fact]
    public void Time_is_stored_in_utc() =>
        Assert.Equal(TimeSpan.Zero,
            AuditLogEntry.Create(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(1)), null, "system", "a", null, null)
                .OccurredAtUtc.Offset);

    [Fact]
    public void An_overlong_action_code_is_a_bug_and_is_rejected()
    {
        // Unlike free text, the action is a fixed code chosen by the code, never cut.
        Assert.Throws<DomainValidationException>(() =>
            AuditLogEntry.Create(Now, null, "system", new string('a', AuditLogEntry.ActionMaxLength + 1), null, null));
    }

    [Fact]
    public void A_blank_actor_name_is_rejected() =>
        Assert.Throws<DomainValidationException>(() => AuditLogEntry.Create(Now, null, "  ", "a", null, null));
}

public sealed class ServiceStatusChangeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_change_records_both_states_and_a_short_reason()
    {
        var nodeId = Guid.NewGuid();

        var change = ServiceStatusChange.Create(nodeId, ServiceStatus.Healthy, ServiceStatus.Unavailable, Now, " timeout ");

        Assert.Equal(nodeId, change.ServiceNodeId);
        Assert.Equal(ServiceStatus.Healthy, change.FromStatus);
        Assert.Equal(ServiceStatus.Unavailable, change.ToStatus);
        Assert.Equal("timeout", change.Reason);
    }

    [Fact]
    public void A_change_needs_a_node_and_a_time()
    {
        Assert.Throws<DomainValidationException>(() =>
            ServiceStatusChange.Create(Guid.Empty, ServiceStatus.Unknown, ServiceStatus.Healthy, Now, null));
        Assert.Throws<DomainValidationException>(() =>
            ServiceStatusChange.Create(Guid.NewGuid(), ServiceStatus.Unknown, ServiceStatus.Healthy, default, null));
    }

    [Fact]
    public void Reasons_are_short_codes_not_raw_error_text() =>
        Assert.Throws<DomainValidationException>(() => ServiceStatusChange.Create(
            Guid.NewGuid(), ServiceStatus.Healthy, ServiceStatus.Unavailable, Now,
            "Connection refused (10.0.0.12:5432) while connecting to postgres.internal.lan"));
}

public sealed class RepositorySyncRunRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(RepositorySyncOutcome.Failed)]
    [InlineData(RepositorySyncOutcome.Partial)]
    public void Failed_and_partial_runs_keep_their_error_code(RepositorySyncOutcome outcome)
    {
        var run = RepositorySyncRun.Record(Now, Now.AddSeconds(1), outcome, RepositorySyncCounts.None, "github.rate_limited", 0);

        Assert.Equal("github.rate_limited", run.ErrorCode);
        Assert.Equal(0, run.RateLimitRemaining);
    }

    [Fact]
    public void A_blank_error_code_does_not_count_as_one() =>
        Assert.Throws<DomainValidationException>(() =>
            RepositorySyncRun.Record(Now, Now, RepositorySyncOutcome.Failed, RepositorySyncCounts.None, "  ", null));

    [Fact]
    public void Counts_are_required() =>
        Assert.Throws<ArgumentNullException>(() =>
            RepositorySyncRun.Record(Now, Now, RepositorySyncOutcome.Succeeded, null!, null, null));
}
