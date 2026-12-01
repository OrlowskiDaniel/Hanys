using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;

namespace Hanys.IntegrationTests.Api;

/// <summary>
/// The real app in-process, with every background job off so responses only reflect what the
/// test set up. Without a connection string the database is never reached.
/// </summary>
internal static class ApiFactory
{
    public static WebApplicationFactory<Program> Create(
        string connectionString = "Host=unused",
        IDictionary<string, string?>? settings = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:Hanys", connectionString);
            builder.UseSetting("Database:ApplyMigrationsOnStartup", (connectionString != "Host=unused").ToString());
            builder.UseSetting("Monitoring:Polling:Enabled", "false");
            builder.UseSetting("Monitoring:ServiceChecks:Enabled", "false");
            builder.UseSetting("MetricRetention:Enabled", "false");
            builder.UseSetting("GitHub:Sync:Enabled", "false");
            builder.UseSetting("Monitoring:Public:Containers:0", "web");
            builder.ConfigureAppConfiguration(configuration =>
            {
                // Tests describe their own résumé. Config lists merge by index, so the real
                // resume.json would leak entries into theirs.
                foreach (var source in configuration.Sources.OfType<JsonConfigurationSource>().Where(IsResumeFile).ToList())
                {
                    configuration.Sources.Remove(source);
                }

                // Added last, so it wins over appsettings.json.
                configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
            });
        });

    private static bool IsResumeFile(JsonConfigurationSource source) =>
        string.Equals(source.Path, "resume.json", StringComparison.OrdinalIgnoreCase);
}
