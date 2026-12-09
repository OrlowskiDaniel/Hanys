namespace Hanys.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";
    public const string ConnectionStringName = "Hanys";

    /// <summary>
    /// Read from <c>ConnectionStrings:Hanys</c>. Never commit it: use user secrets
    /// locally and the <c>ConnectionStrings__Hanys</c> environment variable in containers.
    /// </summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Apply pending EF Core migrations when the application starts.</summary>
    public bool ApplyMigrationsOnStartup { get; set; }

    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>Retries for transient failures such as PostgreSQL still starting up.</summary>
    public int MaxRetryCount { get; set; } = 3;
}
