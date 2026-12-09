using Hanys.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hanys.IntegrationTests.Persistence;

/// <summary>
/// EF Core migrations against a real PostgreSQL: the model and the migrations agree, and every
/// migration can be applied one by one, rolled back and applied again. Each test gets a database
/// of its own, so changing the schema doesn't disturb the other tests in the container.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MigrationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string _database = "migrations_" + Guid.NewGuid().ToString("N")[..12];
    private ServiceProvider _services = null!;
    private AsyncServiceScope _scope;

    private ApplicationDbContext Db => _scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    private IMigrator Migrator => Db.GetService<IMigrator>();

    public Task InitializeAsync()
    {
        _services = postgres.CreateServices(applyMigrationsOnStartup: false, database: _database);
        _scope = _services.CreateAsyncScope();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await Db.Database.EnsureDeletedAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    [Fact]
    public void The_model_has_no_changes_missing_from_the_migrations()
    {
        // Fails when an entity or configuration changed without `dotnet ef migrations add`.
        Assert.False(Db.Database.HasPendingModelChanges(),
            "The EF Core model differs from the last migration. Add a migration.");
    }

    [Fact]
    public void Migrations_are_listed_in_chronological_order()
    {
        var migrations = Db.Database.GetMigrations().ToArray();

        Assert.NotEmpty(migrations);
        Assert.Equal(migrations.Order(StringComparer.Ordinal), migrations);
        Assert.Equal(migrations.Length, migrations.Distinct().Count());
        Assert.All(migrations, id => Assert.Matches(@"^\d{14}_[A-Z][A-Za-z0-9]+$", id));
    }

    [Fact]
    public async Task Migrate_creates_the_database_from_nothing()
    {
        await Db.Database.MigrateAsync();

        Assert.Empty(await Db.Database.GetPendingMigrationsAsync());
        Assert.Equal(Db.Database.GetMigrations(), await Db.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Each_migration_applies_on_top_of_the_previous_one()
    {
        foreach (var migration in Db.Database.GetMigrations())
        {
            await Migrator.MigrateAsync(migration);

            Assert.Equal(migration, (await Db.Database.GetAppliedMigrationsAsync()).Last());
        }

        Assert.Empty(await Db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Every_migration_can_be_rolled_back_and_reapplied()
    {
        var migrations = Db.Database.GetMigrations().ToArray();
        await Db.Database.MigrateAsync();

        // Down, one step at a time, to the empty database...
        for (var i = migrations.Length - 2; i >= -1; i--)
        {
            await Migrator.MigrateAsync(i >= 0 ? migrations[i] : Migration.InitialDatabase);
        }

        Assert.Empty(await Db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await UserTablesAsync());

        // ...and back up again.
        await Db.Database.MigrateAsync();
        Assert.Empty(await Db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task The_schema_after_migrating_matches_the_model()
    {
        await Db.Database.MigrateAsync();

        var tables = await UserTablesAsync();
        var expected = Db.Model.GetEntityTypes()
            .Where(entity => entity.GetTableName() is not null && entity.GetViewName() is null)
            .Select(entity => entity.GetTableName()!)
            .Distinct()
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, tables.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_idempotent_deployment_script_can_be_generated()
    {
        // The script a deploy can run against any version of the database.
        var script = Migrator.GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        Assert.All(Db.Database.GetMigrations(), id => Assert.Contains(id, script, StringComparison.Ordinal));
    }

    private async Task<List<string>> UserTablesAsync()
    {
        await using var connection = new NpgsqlConnection(Db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE'",
            connection);
        await using var reader = await command.ExecuteReaderAsync();
        var tables = new List<string>();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        // EF's own history table (named by the snake_case convention) is not part of the model.
        return tables.Where(table => !table.Contains("migrations_history", StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
