using System.Net;

namespace Hanys.Web.Api.Security;

/// <summary>
/// The client's IP address, as seen after trusted forwarded headers were applied
/// (see <see cref="Hanys.Web.Security.ReverseProxyOptions"/>).
/// </summary>
internal static class ClientAddress
{
    /// <summary>Key for per-client limits. Clients without an address share one bucket.</summary>
    public static string PartitionKey(HttpContext context) =>
        Normalize(context.Connection.RemoteIpAddress)?.ToString() ?? "unknown";

    /// <summary>
    /// The address with its host part removed, for logs: IPv4 to /24 (<c>203.0.113.0</c>), IPv6
    /// to /48. Enough to spot one network hammering the API, without storing who a visitor is.
    /// </summary>
    public static string Anonymized(IPAddress? address)
    {
        if (Normalize(address) is not { } ip)
        {
            return "unknown";
        }

        var bytes = ip.GetAddressBytes();
        var keep = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 3 : 6;
        for (var i = keep; i < bytes.Length; i++)
        {
            bytes[i] = 0;
        }

        return new IPAddress(bytes).ToString();
    }

    private static IPAddress? Normalize(IPAddress? address) =>
        address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
}
