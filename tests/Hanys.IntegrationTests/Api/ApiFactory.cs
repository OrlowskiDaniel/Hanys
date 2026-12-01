using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.Api;

/// <summary>
/// The real app in-process, with every background job off so responses only reflect what the
/// test set up. Without a connection string the database is never reached.
/// </summary>
internal static class ApiFactory
{
    public static WebApplicationFactory<Program> Create(
        string connectionString = "Host=unused",
        IDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null,
        string environment = "Testing") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            if (services is not null)
            {
                builder.ConfigureServices(services);
            }

            var values = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Hanys"] = connectionString,
                ["Database:ApplyMigrationsOnStartup"] = (connectionString != "Host=unused").ToString(),
                ["Database:MaxRetryCount"] = "0",
                ["Monitoring:Polling:Enabled"] = "false",
                ["Monitoring:ServiceChecks:Enabled"] = "false",
                ["MetricRetention:Enabled"] = "false",
                ["GitHub:Sync:Enabled"] = "false",
                ["Monitoring:Public:Containers:0"] = "web",
            };
            foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            {
                values[key] = value;
            }

            builder.ConfigureAppConfiguration(configuration =>
            {
                // Tests describe their own résumé. Config lists merge by index, so the real
                // resume.json would leak entries into theirs.
                foreach (var source in configuration.Sources.OfType<JsonConfigurationSource>().Where(IsResumeFile).ToList())
                {
                    configuration.Sources.Remove(source);
                }

                // Added last, so it wins over appsettings, user secrets and environment
                // variables: a Development-mode test never reaches a real database.
                configuration.AddInMemoryCollection(values);
            });
        });

    private static bool IsResumeFile(JsonConfigurationSource source) =>
        string.Equals(source.Path, "resume.json", StringComparison.OrdinalIgnoreCase);
}
