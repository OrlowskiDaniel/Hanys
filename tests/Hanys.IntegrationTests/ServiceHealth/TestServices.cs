using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Hanys.IntegrationTests.ServiceHealth;

/// <summary>A real HTTP server on a random local port, with endpoints that behave like services.</summary>
public sealed class FakeServiceServer : IAsyncLifetime
{
    private WebApplication _app = null!;

    public Uri BaseAddress { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapGet("/ok", () => Results.Ok("healthy"));
        _app.MapGet("/down", () => Results.StatusCode(503));
        _app.MapGet("/teapot", () => Results.StatusCode(418));
        _app.MapGet("/login", () => Results.Redirect("/somewhere-that-does-not-exist"));
        _app.MapGet("/slow", async () => { await Task.Delay(700); return Results.Ok(); });
        _app.MapGet("/hang", async (CancellationToken ct) => { await Task.Delay(Timeout.Infinite, ct); return Results.Ok(); });
        _app.MapGet("/needs-header", (HttpRequest request) =>
            request.Headers["X-Probe"] == "secret" ? Results.Ok() : Results.StatusCode(401));
        await _app.StartAsync();
        BaseAddress = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
    }

    public Uri Url(string path) => new(BaseAddress, path);

    public async Task DisposeAsync() => await _app.DisposeAsync();

    /// <summary>A local port nothing listens on: bind, note the port, release it.</summary>
    public static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
