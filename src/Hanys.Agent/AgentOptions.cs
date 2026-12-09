using System.Text.RegularExpressions;
using Hanys.Contracts.Agent;

namespace Hanys.Agent;

/// <summary>
/// Everything the agent may do, and who may ask. This file is the security boundary: the web
/// app can only request what's listed here, whatever it sends.
/// </summary>
public sealed partial class AgentOptions
{
    public const string SectionName = "Agent";

    /// <summary>
    /// Shared secrets by key id, base64, at least 32 bytes each. More than one allows rotating
    /// without downtime: add the new key, switch the web app, remove the old one.
    /// </summary>
    public Dictionary<string, string> Keys { get; set; } = [];

    /// <summary>
    /// The allowlist: exact container names and what each may have done to it. A container not
    /// listed here can't be inspected or touched. There are no wildcards and no ids.
    /// </summary>
    public Dictionary<string, ContainerPolicy> Containers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>How far a request's timestamp may be from the agent's clock.</summary>
    public TimeSpan AllowedClockSkew { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Minimum time between two restarts of the same container.</summary>
    public TimeSpan RestartCooldown { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How long Docker waits for a clean stop before killing the container.</summary>
    public int RestartStopTimeoutSeconds { get; set; } = 10;

    /// <summary>Requests per minute per client address, signed or not.</summary>
    public int RequestsPerMinute { get; set; } = 30;

    public DockerOptions Docker { get; set; } = new();

    public static bool IsValidContainerName(string? name) => name is not null && ContainerName().IsMatch(name);

    public IEnumerable<string> Validate()
    {
        if (Keys.Count == 0)
        {
            yield return $"{SectionName}:{nameof(Keys)} needs at least one key. Generate one with: openssl rand -base64 32";
        }

        foreach (var (id, secret) in Keys)
        {
            if (!KeyId().IsMatch(id))
            {
                yield return $"{SectionName}:{nameof(Keys)} has an invalid key id '{id}' (letters, digits, '-' and '_', up to 64).";
            }

            if (AgentProtocol.DecodeSecret(secret) is null)
            {
                yield return $"{SectionName}:{nameof(Keys)}:{id} must be base64 of at least {AgentProtocol.MinimumSecretBytes} random bytes.";
            }
        }

        foreach (var (name, policy) in Containers)
        {
            if (!IsValidContainerName(name))
            {
                yield return $"{SectionName}:{nameof(Containers)} has an invalid container name '{name}'.";
            }

            if (policy.Operations.Count == 0)
            {
                yield return $"{SectionName}:{nameof(Containers)}:{name} lists no operations.";
            }
        }

        if (AllowedClockSkew <= TimeSpan.Zero || AllowedClockSkew > TimeSpan.FromMinutes(5))
        {
            yield return $"{SectionName}:{nameof(AllowedClockSkew)} must be between 0 and 5 minutes.";
        }

        if (RestartCooldown < TimeSpan.Zero)
        {
            yield return $"{SectionName}:{nameof(RestartCooldown)} cannot be negative.";
        }

        if (RestartStopTimeoutSeconds is < 0 or > 120)
        {
            yield return $"{SectionName}:{nameof(RestartStopTimeoutSeconds)} must be between 0 and 120.";
        }

        if (RequestsPerMinute < 1)
        {
            yield return $"{SectionName}:{nameof(RequestsPerMinute)} must be at least 1.";
        }

        foreach (var problem in Docker.Validate())
        {
            yield return problem;
        }
    }

    public bool Allows(string container, AgentOperation operation) =>
        Containers.TryGetValue(container, out var policy) && policy.Operations.Contains(operation);

    // Docker's own rule for container names.
    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,127}$")]
    private static partial Regex ContainerName();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex KeyId();
}

public sealed class ContainerPolicy
{
    public List<AgentOperation> Operations { get; set; } = [];
}

public sealed class DockerOptions
{
    /// <summary>
    /// <c>unix:///var/run/docker.sock</c>, or <c>http://host:port</c> for a socket proxy, which
    /// is the recommended setup: the proxy only lets container calls through.
    /// </summary>
    public Uri Endpoint { get; set; } = new("unix:///var/run/docker.sock");

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    public IEnumerable<string> Validate()
    {
        if (Endpoint.Scheme is not ("unix" or "http" or "https"))
        {
            yield return "Agent:Docker:Endpoint must be unix:///path/to/docker.sock or an http(s) URL.";
        }

        if (Timeout <= TimeSpan.Zero)
        {
            yield return "Agent:Docker:Timeout must be positive.";
        }
    }
}
