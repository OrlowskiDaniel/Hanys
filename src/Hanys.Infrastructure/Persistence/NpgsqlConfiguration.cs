using Microsoft.EntityFrameworkCore;

namespace Hanys.Infrastructure.Persistence;

internal static class NpgsqlConfiguration
{
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    /// <summary>Shared by runtime DI and the design-time factory so both build the same model.</summary>
    public static DbContextOptionsBuilder UseHanysNpgsql(this DbContextOptionsBuilder builder, DatabaseOptions options) =>
        builder
            .UseNpgsql(options.ConnectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable(MigrationsHistoryTable);
                npgsql.CommandTimeout(options.CommandTimeoutSeconds);
                npgsql.EnableRetryOnFailure(options.MaxRetryCount);
            })
            .UseSnakeCaseNamingConvention();
}
