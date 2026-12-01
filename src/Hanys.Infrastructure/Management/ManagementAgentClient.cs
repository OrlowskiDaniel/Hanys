using System.Net;
using System.Net.Http.Json;
using Hanys.Application.Common;
using Hanys.Application.Interfaces.Management;
using Hanys.Contracts.Agent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hanys.Infrastructure.Management;

/// <summary>
/// Where the management agent is and the key this app signs with. Keep the secret out of
/// appsettings: user secrets locally, an environment variable
/// (<c>Management__Agent__Secret</c>) in deployment. Without all three values the feature is off.
/// </summary>
public sealed class ManagementAgentOptions
{
    public const string SectionName = "Management:Agent";

    /// <summary>The agent on the private network, e.g. <c>http://hanys-agent:8080</c>.</summary>
    public Uri? BaseUrl { get; set; }

    public string? KeyId { get; set; }

    /// <summary>Base64, the same value as the agent's <c>Agent:Keys:&lt;KeyId&gt;</c>.</summary>
    public string? Secret { get; set; }

    /// <summary>A restart includes Docker's stop timeout, so this is generous.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    public bool IsConfigured => BaseUrl is not null && !string.IsNullOrWhiteSpace(KeyId) && !string.IsNullOrWhiteSpace(Secret);

    public IEnumerable<string> Validate()
    {
        var anySet = BaseUrl is not null || !string.IsNullOrWhiteSpace(KeyId) || !string.IsNullOrWhiteSpace(Secret);
        if (!anySet)
        {
            yield break;
        }

        if (!IsConfigured)
        {
            yield return $"{SectionName} is partly configured: set BaseUrl, KeyId and Secret, or none of them.";
            yield break;
        }

        if (BaseUrl!.Scheme is not ("http" or "https") || !BaseUrl.IsAbsoluteUri)
        {
            yield return $"{SectionName}:BaseUrl must be an absolute http(s) URL.";
        }

        if (AgentProtocol.DecodeSecret(Secret) is null)
        {
            yield return $"{SectionName}:Secret must be base64 of at least {AgentProtocol.MinimumSecretBytes} random bytes.";
        }

        if (Timeout <= TimeSpan.Zero)
        {
            yield return $"{SectionName}:Timeout must be positive.";
        }
    }
}

/// <summary>Signs every outgoing request (see <see cref="AgentProtocol"/>).</summary>
internal sealed class AgentSigningHandler(IOptions<ManagementAgentOptions> options, TimeProvider timeProvider) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var nonce = AgentProtocol.NewNonce();
        var uri = request.RequestUri!;
        var canonical = AgentProtocol.CanonicalRequest(request.Method.Method, uri.AbsolutePath, uri.Query, timestamp, nonce, body);

        request.Headers.Add(AgentProtocol.KeyIdHeader, settings.KeyId);
        request.Headers.Add(AgentProtocol.TimestampHeader, timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add(AgentProtocol.NonceHeader, nonce);
        request.Headers.Add(AgentProtocol.SignatureHeader, AgentProtocol.Sign(AgentProtocol.DecodeSecret(settings.Secret)!, canonical));
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>
/// Talks to the management agent. No retries: a restart isn't something to repeat
/// automatically, and the agent's cooldown would refuse it anyway.
/// </summary>
internal sealed partial class ManagementAgentClient(
    HttpClient http,
    IOptions<ManagementAgentOptions> options,
    ILogger<ManagementAgentClient> logger) : IInfrastructureAgent
{
    public bool IsConfigured => options.Value.IsConfigured;

    public async Task<Result<IReadOnlyList<ManagedContainer>>> ListContainersAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return AgentErrors.NotConfigured;
        }

        var response = await SendAsync(HttpMethod.Get, AgentProtocol.ContainersPath, cancellationToken);
        if (!response.IsSuccess)
        {
            return response.Error;
        }

        using var message = response.Value;
        var body = await message.Content.ReadFromJsonAsync<AgentContainersResponse>(cancellationToken);
        return Result<IReadOnlyList<ManagedContainer>>.Success((body?.Containers ?? [])
            .Select(container => new ManagedContainer(
                container.Name, container.State, container.Health, container.StartedAtUtc,
                container.Operations.Contains(AgentOperation.Restart)))
            .ToList());
    }

    public async Task<Result<ContainerRestart>> RestartContainerAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return AgentErrors.NotConfigured;
        }

        var response = await SendAsync(HttpMethod.Post, AgentProtocol.RestartPath(Uri.EscapeDataString(name)), cancellationToken);
        if (!response.IsSuccess)
        {
            return response.Error;
        }

        using var message = response.Value;
        var body = await message.Content.ReadFromJsonAsync<AgentRestartResponse>(cancellationToken)
            ?? throw new InvalidOperationException("The agent returned an empty restart response.");
        return new ContainerRestart(body.Name, body.RestartedAtUtc, TimeSpan.FromMilliseconds(body.DurationMs));
    }

    private async Task<Result<HttpResponseMessage>> SendAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(new HttpRequestMessage(method, path), cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            LogUnreachable(exception);
            return AgentErrors.Unreachable;
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogUnreachable(exception);
            return AgentErrors.Unreachable;
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var code = await ReadCodeAsync(response, cancellationToken);
            var error = code switch
            {
                AgentErrorCodes.Unauthorized => AgentErrors.Rejected,
                AgentErrorCodes.NotAllowed or AgentErrorCodes.InvalidName => AgentErrors.NotAllowed,
                AgentErrorCodes.NotFound => AgentErrors.NotFound,
                AgentErrorCodes.Busy => AgentErrors.Busy,
                AgentErrorCodes.CoolingDown => AgentErrors.CoolingDown,
                AgentErrorCodes.DockerUnavailable => AgentErrors.DockerUnavailable,
                _ => AgentErrors.Failed
            };
            LogRefused((int)response.StatusCode, code ?? "none", method.Method, path);
            return error;
        }
    }

    private static async Task<string?> ReadCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<AgentErrorResponse>(cancellationToken))?.Code;
        }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
            return response.StatusCode == HttpStatusCode.Unauthorized ? AgentErrorCodes.Unauthorized : null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The management agent could not be reached")]
    private partial void LogUnreachable(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The management agent answered {Status} ({Code}) to {Method} {Path}")]
    private partial void LogRefused(int status, string code, string method, string path);
}
