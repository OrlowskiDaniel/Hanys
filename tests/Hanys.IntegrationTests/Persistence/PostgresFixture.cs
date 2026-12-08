using Hanys.Application;
using Hanys.Infrastructure;
using Hanys.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Hanys.IntegrationTests.Persistence;

/// <summary>Starts one disposable PostgreSQL container per test collection. Requires Docker.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Builds services through the real <c>AddInfrastructure</c> registration.</summary>
    /// <param name="configure">Runs after the real registrations, e.g. to replace a dependency with a fake.</param>
    /// <param name="database">A database of its own in the same container, for tests that change the schema.</param>
    public ServiceProvider CreateServices(
        bool applyMigrationsOnStartup = true, Action<IServiceCollection>? configure = null, string? database = null)
    {
        var connectionString = database is null
            ? ConnectionString
            : new NpgsqlConnectionStringBuilder(ConnectionString) { Database = database }.ConnectionString;

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"ConnectionStrings:{DatabaseOptions.ConnectionStringName}"] = connectionString,
                [$"{DatabaseOptions.SectionName}:{nameof(DatabaseOptions.ApplyMigrationsOnStartup)}"] =
                    applyMigrationsOnStartup.ToString()
            })
            .Build();

        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddLogging()
            .AddApplication()
            .AddInfrastructure();
        configure?.Invoke(services);
        return services.BuildServiceProvider(validateScopes: true);
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "PostgreSQL";
}
