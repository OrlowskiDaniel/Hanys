using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Hanys.Agent.Docker;

/// <summary>A container as Docker reports it. <see cref="Name"/> has no leading slash.</summary>
public sealed record DockerContainer(string Name, string State, string? Health, DateTimeOffset? StartedAtUtc);

/// <summary>The only Docker Engine calls the agent ever makes.</summary>
public interface IDockerEngine
{
    /// <returns>Null when no container has that name.</returns>
    Task<DockerContainer?> InspectAsync(string name, CancellationToken cancellationToken);

    /// <returns>False when no container has that name.</returns>
    Task<bool> RestartAsync(string name, int stopTimeoutSeconds, CancellationToken cancellationToken);
}

/// <summary>Docker couldn't be reached (socket missing, proxy down, timeout).</summary>
public sealed class DockerUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Docker answered with an error.</summary>
public sealed class DockerFailedException(HttpStatusCode status) : Exception($"Docker answered {(int)status}.")
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// Docker Engine API over the Unix socket (or a socket proxy over HTTP), with plain HttpClient:
/// two endpoints don't justify a Docker SDK dependency.
/// </summary>
internal sealed class DockerEngineClient(HttpClient http) : IDockerEngine
{
    // Docker 20.10+; newer engines still serve it.
    private const string ApiVersion = "v1.41";

    public async Task<DockerContainer?> InspectAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/{ApiVersion}/containers/{Uri.EscapeDataString(name)}/json", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        EnsureSuccess(response);
        var inspect = await response.Content.ReadFromJsonAsync<InspectResponse>(cancellationToken)
            ?? throw new DockerFailedException(response.StatusCode);
        var state = inspect.State;
        return new DockerContainer(
            inspect.Name.TrimStart('/'),
            state?.Status ?? "unknown",
            state?.Health?.Status,
            state?.Running == true && state.StartedAt is { Year: > 1 } started ? started.ToUniversalTime() : null);
    }

    public async Task<bool> RestartAsync(string name, int stopTimeoutSeconds, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post,
            $"/{ApiVersion}/containers/{Uri.EscapeDataString(name)}/restart?t={stopTimeoutSeconds}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        EnsureSuccess(response);
        return true;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await http.SendAsync(new HttpRequestMessage(method, path), cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new DockerUnavailableException("Docker could not be reached.", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DockerUnavailableException("Docker did not answer in time.", exception);
        }
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new DockerFailedException(response.StatusCode);
        }
    }

    /// <summary>For <c>unix://</c> endpoints: every connection goes to the socket; the host name is a placeholder.</summary>
    internal static HttpMessageHandler CreateHandler(DockerOptions options)
    {
        if (options.Endpoint.Scheme != "unix")
        {
            return new SocketsHttpHandler();
        }

        var socketPath = options.Endpoint.AbsolutePath;
        return new SocketsHttpHandler
        {
            ConnectCallback = async (_, cancellationToken) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
    }

    internal static Uri BaseAddress(DockerOptions options) =>
        options.Endpoint.Scheme == "unix" ? new Uri("http://docker") : options.Endpoint;

    private sealed record InspectResponse(
        [property: JsonPropertyName("Name")] string Name,
        [property: JsonPropertyName("State")] InspectState? State);

    private sealed record InspectState(
        [property: JsonPropertyName("Status")] string? Status,
        [property: JsonPropertyName("Running")] bool Running,
        [property: JsonPropertyName("StartedAt")] DateTimeOffset? StartedAt,
        [property: JsonPropertyName("Health")] InspectHealth? Health);

    private sealed record InspectHealth([property: JsonPropertyName("Status")] string? Status);
}

internal static class DockerEngineRegistration
{
    public static IServiceCollection AddDockerEngine(this IServiceCollection services)
    {
        services.AddHttpClient<IDockerEngine, DockerEngineClient>((serviceProvider, client) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<AgentOptions>>().Value.Docker;
                client.BaseAddress = DockerEngineClient.BaseAddress(options);
                client.Timeout = options.Timeout;
            })
            .ConfigurePrimaryHttpMessageHandler(serviceProvider =>
                DockerEngineClient.CreateHandler(serviceProvider.GetRequiredService<IOptions<AgentOptions>>().Value.Docker));
        return services;
    }
}
