using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hanys.Infrastructure.Persistence;

/// <summary>
/// Used only by <c>dotnet ef</c>. Adding a migration never connects to the database,
/// so a passwordless local default is enough. Set <c>ConnectionStrings__Hanys</c> to run
/// <c>dotnet ef database update</c> against a real server.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    private const string LocalDefault = "Host=localhost;Port=15432;Database=hanys;Username=hanys";

    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Hanys");

        var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
        builder.UseHanysNpgsql(new DatabaseOptions
        {
            ConnectionString = string.IsNullOrWhiteSpace(connectionString) ? LocalDefault : connectionString
        });

        return new ApplicationDbContext(builder.Options);
    }
}
