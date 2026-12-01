using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Hanys.Contracts.Agent;

/// <summary>
/// The wire protocol between the web app and the management agent. Every request (except the
/// agent's own liveness probe) is signed with HMAC-SHA256 over a canonical form of the request:
/// <code>
/// METHOD \n PATH \n QUERY \n TIMESTAMP \n NONCE \n hex(SHA-256(body))
/// </code>
/// The timestamp bounds how long a captured request stays valid, the nonce makes each request
/// usable once, and the body hash means nothing can be changed in transit.
/// </summary>
public static class AgentProtocol
{
    public const string KeyIdHeader = "X-Hanys-Key";
    public const string TimestampHeader = "X-Hanys-Timestamp";
    public const string NonceHeader = "X-Hanys-Nonce";
    public const string SignatureHeader = "X-Hanys-Signature";

    /// <summary>Shortest accepted shared secret, in bytes (256 bits, the HMAC-SHA256 block strength).</summary>
    public const int MinimumSecretBytes = 32;

    public const string ContainersPath = "/v1/containers";

    public static string RestartPath(string containerName) => $"{ContainersPath}/{containerName}/restart";

    /// <summary>The string that is signed. <paramref name="query"/> includes the leading '?' or is empty.</summary>
    public static string CanonicalRequest(string method, string path, string query, long timestamp, string nonce, ReadOnlySpan<byte> body) =>
        string.Join('\n',
            method.ToUpperInvariant(),
            path,
            query,
            timestamp.ToString(CultureInfo.InvariantCulture),
            nonce,
            Convert.ToHexStringLower(SHA256.HashData(body)));

    /// <returns>The signature, base64-encoded.</returns>
    public static string Sign(byte[] secret, string canonicalRequest) =>
        Convert.ToBase64String(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(canonicalRequest)));

    /// <summary>Constant-time comparison, so response timing reveals nothing about the right signature.</summary>
    public static bool Verify(byte[] secret, string canonicalRequest, string signature)
    {
        Span<byte> provided = stackalloc byte[HMACSHA256.HashSizeInBytes];
        if (!Convert.TryFromBase64String(signature, provided, out var written) || written != HMACSHA256.HashSizeInBytes)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(canonicalRequest));
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    /// <summary>A fresh 128-bit random nonce, base64url without padding.</summary>
    public static string NewNonce() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Decodes a base64 secret; null if it isn't valid base64 or is shorter than <see cref="MinimumSecretBytes"/>.</summary>
    public static byte[]? DecodeSecret(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(base64.Trim());
            return bytes.Length >= MinimumSecretBytes ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>Operations the agent can be allowed to perform on a container.</summary>
public enum AgentOperation
{
    /// <summary>Read the container's state (running, health, start time).</summary>
    Inspect,

    Restart
}

/// <param name="State">Docker's state: <c>running</c>, <c>exited</c>, <c>restarting</c>...; <c>missing</c> if no such container exists.</param>
/// <param name="Health">Docker's health check result (<c>healthy</c>, <c>unhealthy</c>, <c>starting</c>), or null without one.</param>
/// <param name="Operations">What this container is allowed, besides being listed.</param>
public sealed record AgentContainerResponse(
    string Name,
    string State,
    string? Health,
    DateTimeOffset? StartedAtUtc,
    IReadOnlyList<AgentOperation> Operations);

public sealed record AgentContainersResponse(IReadOnlyList<AgentContainerResponse> Containers);

public sealed record AgentRestartResponse(string Name, DateTimeOffset RestartedAtUtc, double DurationMs);

/// <summary>The agent's error body. <c>Code</c> is stable; the message is for people.</summary>
public sealed record AgentErrorResponse(string Code, string Message);

/// <summary>Stable error codes returned by the agent.</summary>
public static class AgentErrorCodes
{
    public const string Unauthorized = "unauthorized";
    public const string NotAllowed = "operation_not_allowed";
    public const string InvalidName = "invalid_container_name";
    public const string NotFound = "container_not_found";
    public const string Busy = "busy";
    public const string CoolingDown = "cooling_down";
    public const string DockerUnavailable = "docker_unavailable";
    public const string DockerFailed = "docker_failed";
    public const string RateLimited = "rate_limited";
}
