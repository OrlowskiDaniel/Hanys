using Hanys.Domain.Enums;
using Hanys.Domain.ValueObjects;

namespace Hanys.Application.Features.ServiceHealth;

public enum ServiceCheckType
{
    /// <summary>GET a URL; any response below 400 (or one of ExpectedStatusCodes) counts as up.</summary>
    Http,

    /// <summary>Open a TCP connection (for non-HTTP services such as PostgreSQL).</summary>
    Tcp
}

/// <summary>The monitored services, from configuration. Configuration is the source of truth:
/// definitions are synced into service_nodes at start-up and every few minutes.</summary>
public sealed class ServiceCheckOptions
{
    public const string SectionName = "Monitoring:ServiceChecks";

    public bool Enabled { get; set; } = true;

    /// <summary>How often definitions are re-synced into the database (e.g. to attach a service
    /// to its host once that host has been registered by the metrics poller).</summary>
    public TimeSpan SyncInterval { get; set; } = TimeSpan.FromMinutes(5);

    public List<MonitoredServiceDefinition> Services { get; set; } = [];

    public IEnumerable<string> Validate()
    {
        if (SyncInterval < TimeSpan.FromSeconds(10))
        {
            yield return $"{SectionName}:{nameof(SyncInterval)} must be at least 10 seconds.";
        }

        foreach (var duplicate in Services.GroupBy(s => s.Slug, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            yield return $"{SectionName}:{nameof(Services)} defines '{duplicate.Key}' more than once.";
        }

        for (var i = 0; i < Services.Count; i++)
        {
            foreach (var error in Services[i].Validate())
            {
                yield return $"{SectionName}:{nameof(Services)}:{i} ({Services[i].Slug}): {error}";
            }
        }
    }
}

/// <summary>One monitored service: what it is, where it sits in the topology, and how to check it.</summary>
public sealed class MonitoredServiceDefinition
{
    /// <summary>Stable id, e.g. "prometheus". Also the service's node slug.</summary>
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>Slug of the node this runs on, e.g. "docker-host". Attached once that node exists.</summary>
    public string? Parent { get; set; }

    public ServiceNodeKind Kind { get; set; } = ServiceNodeKind.Service;

    /// <summary>Slugs of services this one needs to work, e.g. Grafana depends on Prometheus.
    /// Shown as arrows on the topology (only when both ends are public).</summary>
    public List<string> DependsOn { get; set; } = [];

    /// <summary>Show on the public site. False unless set: names reveal what software runs where.</summary>
    public bool Public { get; set; }

    public ServiceCheckType Type { get; set; } = ServiceCheckType.Http;

    /// <summary>For HTTP checks. Internal addresses are fine: they're never sent to browsers.</summary>
    public Uri? Url { get; set; }

    /// <summary>For TCP checks.</summary>
    public string? Host { get; set; }

    /// <summary>For TCP checks.</summary>
    public int Port { get; set; }

    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A check taking longer than this fails. Each service has its own, so a hanging
    /// service never delays the others.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A successful answer slower than this marks the service Degraded. Unset, it's 2 s or half
    /// the Timeout, whichever is shorter, so a short Timeout doesn't need a matching SlowAfter.
    /// </summary>
    public TimeSpan? SlowAfter { get; set; }

    public TimeSpan EffectiveSlowAfter => SlowAfter ?? TimeSpan.FromTicks(Math.Min(TimeSpan.FromSeconds(2).Ticks, Timeout.Ticks / 2));

    /// <summary>Consecutive failed checks before the service is Unavailable, so one dropped
    /// packet doesn't flap the status.</summary>
    public int FailureThreshold { get; set; } = 2;

    /// <summary>HTTP: status codes that count as up. Empty means anything below 400.</summary>
    public List<int> ExpectedStatusCodes { get; set; } = [];

    /// <summary>HTTP: extra request headers, e.g. a Host header for a reverse proxy.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>HTTPS: accept self-signed certificates. Only for internal services you control.</summary>
    public bool AllowInvalidCertificate { get; set; }

    public IEnumerable<string> Validate()
    {
        if (!Hanys.Domain.ValueObjects.Slug.TryCreate(Slug, out var slug) || slug.Value != Slug)
        {
            yield return "Slug must be lowercase letters, digits and single hyphens.";
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            yield return "Name is required.";
        }

        if (Parent is not null && !Hanys.Domain.ValueObjects.Slug.TryCreate(Parent, out _))
        {
            yield return "Parent must be a valid slug.";
        }

        if (DependsOn.Any(dependency => !Hanys.Domain.ValueObjects.Slug.TryCreate(dependency, out _)))
        {
            yield return "DependsOn must only contain valid slugs.";
        }

        if (DependsOn.Contains(Slug, StringComparer.OrdinalIgnoreCase))
        {
            yield return "A service cannot depend on itself.";
        }

        switch (Type)
        {
            case ServiceCheckType.Http when Url is not { IsAbsoluteUri: true } || (Url.Scheme != Uri.UriSchemeHttp && Url.Scheme != Uri.UriSchemeHttps):
                yield return "Http checks need an absolute http or https Url.";
                break;
            case ServiceCheckType.Tcp when string.IsNullOrWhiteSpace(Host) || Port is < 1 or > 65535:
                yield return "Tcp checks need a Host and a Port between 1 and 65535.";
                break;
        }

        if (Interval < TimeSpan.FromSeconds(5))
        {
            yield return "Interval must be at least 5 seconds.";
        }

        if (Timeout <= TimeSpan.Zero || Timeout >= Interval)
        {
            yield return "Timeout must be positive and shorter than Interval.";
        }

        if (SlowAfter is { } slowAfter && (slowAfter <= TimeSpan.Zero || slowAfter > Timeout))
        {
            yield return "SlowAfter must be positive and no longer than Timeout.";
        }

        if (FailureThreshold is < 1 or > 10)
        {
            yield return "FailureThreshold must be between 1 and 10.";
        }

        if (ExpectedStatusCodes.Any(code => code is < 100 or > 599))
        {
            yield return "ExpectedStatusCodes must be HTTP status codes (100-599).";
        }
    }
}
