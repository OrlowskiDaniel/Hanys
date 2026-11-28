using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Hanys.IntegrationTests.Monitoring;

/// <summary>
/// Stands in for the network under the real HttpClient and resilience pipeline. Like a real
/// socket it receives the request's cancellation token: Polly's timeouts work by cancelling it.
/// </summary>
internal sealed class StubPrometheusHandler(Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler
{
    private int _attempts;

    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

    /// <summary>Every request that reached the "network", including retries.</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    public static StubPrometheusHandler Returning(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new((_, _, _) => Task.FromResult(Json(json, status)));

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Monitoring", "Fixtures", name));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        var attempt = Interlocked.Increment(ref _attempts);
        return respond(request, attempt, cancellationToken);
    }

    // The HttpClientFactory disposes expired handler chains; keep the stub usable for the whole test.
    protected override void Dispose(bool disposing)
    {
    }
}
