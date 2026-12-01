using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Hanys.Web.Security;

/// <summary>
/// Which proxies in front of the app (e.g. cloudflared) may report the real client address.
/// Rate limiting and usage logs key on that address, so it must not be spoofable: forwarded
/// headers are ignored unless the request comes straight from a listed proxy or network. With
/// nothing listed (the default), the connection's own address is used.
/// </summary>
public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";

    /// <summary>Header carrying the client address. Cloudflare sets <c>CF-Connecting-IP</c>.</summary>
    public string ClientIpHeader { get; set; } = ForwardedHeadersDefaults.XForwardedForHeaderName;

    /// <summary>Proxy addresses, e.g. <c>172.18.0.5</c>.</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>Proxy networks in CIDR form, e.g. a Docker network <c>172.18.0.0/16</c>.</summary>
    public List<string> KnownNetworks { get; set; } = [];

    public bool IsConfigured => KnownProxies.Count > 0 || KnownNetworks.Count > 0;

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(ClientIpHeader))
        {
            yield return $"{SectionName}:{nameof(ClientIpHeader)} is required.";
        }

        foreach (var proxy in KnownProxies.Where(proxy => !IPAddress.TryParse(proxy, out _)))
        {
            yield return $"{SectionName}:{nameof(KnownProxies)} has an invalid IP address: '{proxy}'.";
        }

        foreach (var network in KnownNetworks.Where(network => !System.Net.IPNetwork.TryParse(network, out _)))
        {
            yield return $"{SectionName}:{nameof(KnownNetworks)} has an invalid CIDR network: '{network}'.";
        }
    }
}

internal static class ReverseProxySetup
{
    /// <summary>Applies forwarded client addresses from trusted proxies only; does nothing when none are configured.</summary>
    public static WebApplication UseTrustedForwardedHeaders(this WebApplication app)
    {
        var options = app.Configuration.GetSection(ReverseProxyOptions.SectionName).Get<ReverseProxyOptions>() ?? new();
        var problems = options.Validate().ToList();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }

        if (!options.IsConfigured)
        {
            return app;
        }

        var forwarded = new ForwardedHeadersOptions
        {
            // The client address and the scheme. The proxy ends TLS, so without the scheme the app
            // thinks it's on http: the GitHub sign-in callback URL would be http, and HTTPS
            // redirection would loop. The host stays as the app sees it.
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardedForHeaderName = options.ClientIpHeader,
            ForwardLimit = 1
        };
        // The defaults trust loopback; only what's configured is trusted.
        forwarded.KnownProxies.Clear();
        forwarded.KnownIPNetworks.Clear();
        options.KnownProxies.ForEach(proxy => forwarded.KnownProxies.Add(IPAddress.Parse(proxy)));
        options.KnownNetworks.ForEach(network => forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network)));

        app.UseForwardedHeaders(forwarded);
        return app;
    }
}
