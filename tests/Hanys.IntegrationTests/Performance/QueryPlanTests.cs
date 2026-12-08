using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Hanys.Application.Interfaces.Persistence;
using Hanys.Domain.Entities;
using Hanys.Infrastructure.Persistence;
using Hanys.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Performance;

/// <summary>
/// Guards the hot database queries against full table scans. The real EF Core queries run
/// against a month of metric history; an interceptor asks PostgreSQL to EXPLAIN each one with
/// the same SQL and parameters. A missing index or an unindexable rewrite fails here, long
/// before the table is big enough for anyone to notice in production.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class QueryPlanTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const int NodeCount = 4;
    private const int SamplesPerNode = 30_000; // ~5 days at one sample per 15 s.

    private readonly string _database = "plans_" + Guid.NewGuid().ToString("N")[..12];
    private readonly ExplainInterceptor _explain = new();
    private ServiceProvider _services = null!;
    private AsyncServiceScope _scope;
    private readonly List<ServiceNode> _nodes = [];
    private static readonly DateTimeOffset End = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    public async Task InitializeAsync()
    {
        _services = postgres.CreateServices(
            database: _database,
            configure: services => services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(_explain)));
        await _services.InitializeDatabaseAsync();
        _scope = _services.CreateAsyncScope();

        var db = _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        for (var i = 0; i < NodeCount; i++)
        {
            var node = TestData.Node($"host{i}");
            _nodes.Add(node);
            db.ServiceNodes.Add(node);
        }

        await db.SaveChangesAsync();

        // Bulk data straight in SQL: EF would take far longer to insert 120k rows. Only constants
        // from this class are formatted into it.
        var seed = string.Create(CultureInfo.InvariantCulture, $"""
            INSERT INTO server_metrics (service_node_id, recorded_at_utc, cpu_usage_percent, memory_used_bytes,
                memory_total_bytes, disk_used_bytes, disk_total_bytes, uptime_seconds)
            SELECT node.id, TIMESTAMPTZ '{End:O}' - make_interval(secs => s * 15), random() * 100, 4e9, 16e9, 1e11, 5e11, s
            FROM service_nodes node CROSS JOIN generate_series(1, {SamplesPerNode}) AS s;

            INSERT INTO service_status_changes (service_node_id, from_status, to_status, changed_at_utc, reason)
            SELECT node.id, 'Healthy', 'Degraded', TIMESTAMPTZ '{End:O}' - make_interval(mins => s * 7), 'slow'
            FROM service_nodes node CROSS JOIN generate_series(1, 2000) AS s;

            ANALYZE server_metrics;
            ANALYZE service_status_changes;
            """);
        await db.Database.ExecuteSqlRawAsync(seed);
        _explain.Enabled = true;
    }

    public async Task DisposeAsync()
    {
        _explain.Enabled = false;
        await _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureDeletedAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    private T Repository<T>() where T : notnull => _scope.ServiceProvider.GetRequiredService<T>();

    [Fact]
    public async Task The_latest_metric_of_a_node_is_read_through_the_node_time_index()
    {
        await Repository<IServerMetricRepository>().GetLatestAsync(_nodes[1].Id);

        AssertUsesIndexOn("server_metrics", "ix_server_metrics_service_node_id_recorded_at_utc");
    }

    [Fact]
    public async Task A_history_window_is_read_through_the_node_time_index()
    {
        await Repository<IServerMetricRepository>().GetRangeAsync(_nodes[2].Id, End.AddHours(-24), End);

        AssertUsesIndexOn("server_metrics", "ix_server_metrics_service_node_id_recorded_at_utc");
    }

    [Fact]
    public async Task Status_history_is_read_through_its_node_time_index()
    {
        await Repository<IServiceStatusChangeRepository>().GetHistoryAsync(_nodes[0].Id, End.AddDays(-7), End);

        AssertNoSequentialScanOf("service_status_changes");
    }

    [Fact]
    public async Task Retention_deletes_old_metrics_without_scanning_the_whole_table()
    {
        await Repository<IServerMetricRepository>().DeleteRecordedBeforeAsync(End.AddDays(-30), batchSize: 1000);

        AssertNoSequentialScanOf("server_metrics");
    }

    private void AssertUsesIndexOn(string table, string index)
    {
        AssertNoSequentialScanOf(table);
        Assert.Contains(_explain.Plans, plan => PlanNodes(plan).Any(node =>
            node.TryGetProperty("Index Name", out var name) && name.GetString() == index));
    }

    private void AssertNoSequentialScanOf(string table)
    {
        Assert.NotEmpty(_explain.Plans);
        var scans = _explain.Plans.SelectMany(PlanNodes)
            .Where(node => node.GetProperty("Node Type").GetString() == "Seq Scan"
                && node.TryGetProperty("Relation Name", out var relation) && relation.GetString() == table)
            .ToArray();
        Assert.True(scans.Length == 0, $"Sequential scan of {table}:\n{string.Join("\n", _explain.Plans)}");
    }

    private static IEnumerable<JsonElement> PlanNodes(string plan)
    {
        var stack = new Stack<JsonElement>([JsonElement.Parse(plan)[0].GetProperty("Plan")]);
        while (stack.TryPop(out var node))
        {
            yield return node;
            if (node.TryGetProperty("Plans", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    stack.Push(child);
                }
            }
        }
    }

    /// <summary>Runs EXPLAIN for each query EF sends, with the same SQL, parameters and transaction.</summary>
    private sealed class ExplainInterceptor : DbCommandInterceptor
    {
        public bool Enabled { get; set; }

        public List<string> Plans { get; } = [];

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await ExplainAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await ExplainAsync(command, cancellationToken);
            return result;
        }

        private async Task ExplainAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (!Enabled || !command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                && !command.CommandText.TrimStart().StartsWith("DELETE", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            await using var explain = command.Connection!.CreateCommand();
            explain.Transaction = command.Transaction;
            explain.CommandText = "EXPLAIN (FORMAT JSON) " + command.CommandText;
            foreach (DbParameter parameter in command.Parameters)
            {
                var copy = explain.CreateParameter();
                copy.ParameterName = parameter.ParameterName;
                copy.Value = parameter.Value;
                copy.DbType = parameter.DbType;
                explain.Parameters.Add(copy);
            }

            Plans.Add((string)(await explain.ExecuteScalarAsync(cancellationToken))!);
        }
    }
}
