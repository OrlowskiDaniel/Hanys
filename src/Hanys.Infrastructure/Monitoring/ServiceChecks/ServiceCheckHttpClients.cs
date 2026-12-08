using System.Net;
using System.Net.Security;
using Hanys.Application.Features.ServiceHealth;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.Monitoring.ServiceChecks;

/// <summary>
/// One named HttpClient per monitored service ("service-check:{slug}"), configured from that
/// service's definition. The definitions come from configuration, so the clients are configured
/// on demand by name here rather than registered one by one at start-up.
/// <list type="bullet">
/// <item>Own timeout (and connect timeout): a hanging service only affects its own check.</item>
/// <item>No retries: a health check reports what it sees. Retrying would hide flakiness.</item>
/// <item>Redirects aren't followed: a 302 to a login page already proves the service answers.</item>
/// <item>No cookies, its own connection pool, and per-service headers.</item>
/// <item>Self-signed TLS only when that service opts in with AllowInvalidCertificate.</item>
/// </list>
/// </summary>
internal sealed class ServiceCheckHttpClients(IOptionsMonitor<ServiceCheckOptions> options)
    : IConfigureNamedOptions<HttpClientFactoryOptions>
{
    public const string Prefix = "service-check:";

    public static string NameFor(string slug) => Prefix + slug;

    public void Configure(string? name, HttpClientFactoryOptions factoryOptions)
    {
        if (name is null || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return; // Not one of ours.
        }

        var slug = name[Prefix.Length..];
        if (options.CurrentValue.Services.FirstOrDefault(s => s.Slug == slug) is not { } service)
        {
            return;
        }

        factoryOptions.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = new SocketsHttpHandler
        {
            ConnectTimeout = service.Timeout,
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = service.AllowInvalidCertificate
#pragma warning disable CA5359 // Opt-in per service, only for self-signed internal services you control.
                ? new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
#pragma warning restore CA5359
                : new SslClientAuthenticationOptions()
        });

        factoryOptions.HttpClientActions.Add(client =>
        {
            client.Timeout = service.Timeout;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Hanys-HealthCheck/1.0");
            foreach (var (header, value) in service.Headers)
            {
                if (string.Equals(header, "Host", StringComparison.OrdinalIgnoreCase))
                {
                    client.DefaultRequestHeaders.Host = value;
                }
                else
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation(header, value);
                }
            }
        });
    }

    public void Configure(HttpClientFactoryOptions options) => Configure(Options.DefaultName, options);
}
