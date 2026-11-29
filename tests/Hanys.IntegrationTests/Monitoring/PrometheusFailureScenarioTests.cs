using System.Diagnostics;
using System.Net;
using Hanys.Application.Common;
using Hanys.Infrastructure.Monitoring;

namespace Hanys.IntegrationTests.Monitoring;

/// <summary>
/// How the monitoring client behaves when Prometheus misbehaves, through the real HttpClient
/// and resilience pipeline (only the network is stubbed). Happy-path parsing and the basic
/// timeout, retry and circuit tests are in PrometheusMonitoringServiceTests.
/// </summary>
public sealed class PrometheusFailureScenarioTests
{
    private const string EmptyVector = """{"status":"success","data":{"resultType":"vector","result":[]}}""";

    private static StubPrometheusHandler Sequence(params Func<HttpResponseMessage>[] responses) =>
        new((_, attempt, _) => Task.FromResult(responses[Math.Min(attempt, responses.Length) - 1]()));

    private static HttpResponseMessage Status(HttpStatusCode status, string body = """{"status":"error","errorType":"unavailable","error":"busy"}""") =>
        StubPrometheusHandler.Json(body, status);

    // ---- Retry policy ----------------------------------------------------------------------

    [Fact]
    public async Task Rate_limiting_is_retried()
    {
        var stub = Sequence(() => Status(HttpStatusCode.TooManyRequests), () => StubPrometheusHandler.Json(EmptyVector));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        Assert.True((await monitoring.GetHostMetricsAsync()).IsSuccess);
        Assert.Equal(2, stub.Attempts);
    }

    [Fact]
    public async Task Retries_stop_after_the_configured_attempts()
    {
        var stub = Sequence(() => Status(HttpStatusCode.ServiceUnavailable));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub,
            new Dictionary<string, string?> { ["Monitoring:Prometheus:MaxRetryAttempts"] = "4" });
        await using var _ = services;

        var result = await monitoring.GetHostMetricsAsync();

        Assert.Equal(ErrorType.Unavailable, result.Error!.Type);
        Assert.Equal(5, stub.Attempts); // 1 attempt + 4 retries, then give up.
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]          // bad_data: our query is wrong
    [InlineData(HttpStatusCode.UnprocessableEntity)] // execution error: the query can't succeed
    [InlineData(HttpStatusCode.NotFound)]            // wrong base path
    public async Task Client_errors_are_not_retried(HttpStatusCode status)
    {
        var stub = Sequence(() => Status(status));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        Assert.Equal(ErrorType.Unavailable, (await monitoring.GetHostMetricsAsync()).Error!.Type);
        Assert.Equal(1, stub.Attempts);
    }

    // ---- Unusable "successful" responses ---------------------------------------------------

    [Theory]
    [InlineData("<html><body>502 Bad Gateway</body></html>")]                              // a proxy's error page
    [InlineData("""{"status":"error","errorType":"timeout","error":"query timed out"}""")] // error body with 200
    [InlineData("""{"status":"success","data":{"resultType":"matrix","result":[]}}""")]    // wrong result type
    [InlineData("""{"status":"success","data":{"resultType":"vector","result":[{"metric":{},"value":["x"]}]}}""")] // malformed sample
    [InlineData("")]
    public async Task An_unusable_200_response_is_unavailable_not_a_crash(string body)
    {
        var (services, monitoring) = MonitoringServiceFactory.Create(StubPrometheusHandler.Returning(body));
        await using var _ = services;

        var result = await monitoring.GetContainerMetricsAsync();

        Assert.Equal("monitoring.unavailable", result.Error!.Code);
    }

    // ---- Timeouts --------------------------------------------------------------------------

    [Fact]
    public async Task A_slow_response_within_the_attempt_timeout_succeeds_without_retrying()
    {
        var stub = new StubPrometheusHandler(async (_, _, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
            return StubPrometheusHandler.Json(EmptyVector);
        });
        var (services, monitoring) = MonitoringServiceFactory.Create(stub,
            new Dictionary<string, string?> { ["Monitoring:Prometheus:AttemptTimeout"] = "00:00:01" });
        await using var _ = services;

        Assert.True((await monitoring.GetHostMetricsAsync()).IsSuccess);
        Assert.Equal(1, stub.Attempts);
    }

    [Fact]
    public async Task A_single_slow_attempt_is_timed_out_and_retried()
    {
        // The first attempt hangs, the retry answers at once.
        var stub = new StubPrometheusHandler(async (_, attempt, cancellationToken) =>
        {
            if (attempt == 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return StubPrometheusHandler.Json(EmptyVector);
        });
        var (services, monitoring) = MonitoringServiceFactory.Create(stub, new Dictionary<string, string?>
        {
            ["Monitoring:Prometheus:AttemptTimeout"] = "00:00:00.300",
            ["Monitoring:Prometheus:TotalTimeout"] = "00:00:03",
        });
        await using var _ = services;
        var stopwatch = Stopwatch.StartNew();

        Assert.True((await monitoring.GetHostMetricsAsync()).IsSuccess);
        Assert.Equal(2, stub.Attempts);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"took {stopwatch.Elapsed}");
    }

    // ---- Circuit breaker -------------------------------------------------------------------

    [Fact]
    public async Task One_failed_call_does_not_open_the_circuit_but_two_do()
    {
        // Regression: with a fixed threshold of 4 attempts, a call's own retries tripped the
        // breaker mid-call, silently capping MaxRetryAttempts at 3.
        var stub = new StubPrometheusHandler((_, _, _) => throw new HttpRequestException("refused"));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub);
        await using var _ = services;

        await monitoring.GetHostMetricsAsync();
        Assert.Equal(3, stub.Attempts); // 1 + 2 retries, all reached Prometheus.

        await monitoring.GetHostMetricsAsync();
        Assert.Equal(6, stub.Attempts); // Circuit still closed: the second call got through too...

        await monitoring.GetHostMetricsAsync();
        Assert.Equal(6, stub.Attempts); // ...and is now open.
    }

    [Fact]
    public async Task The_circuit_closes_again_once_prometheus_recovers()
    {
        var prometheusUp = false;
        var stub = new StubPrometheusHandler((_, _, _) => prometheusUp
            ? Task.FromResult(StubPrometheusHandler.Json(EmptyVector))
            : throw new HttpRequestException("refused"));
        // The minimum break the library allows, so recovery can be observed in real time.
        var (services, monitoring) = MonitoringServiceFactory.Create(stub,
            resilience: options => options.CircuitBreaker.BreakDuration = TimeSpan.FromMilliseconds(500));
        await using var _ = services;

        // Trip the breaker, then confirm calls fail fast without reaching Prometheus.
        for (var i = 0; i < 3; i++)
        {
            await monitoring.GetHostMetricsAsync();
        }

        var attemptsWhileOpen = stub.Attempts;
        Assert.Equal(ErrorType.Unavailable, (await monitoring.GetHostMetricsAsync()).Error!.Type);
        Assert.Equal(attemptsWhileOpen, stub.Attempts);

        // Prometheus comes back. After the break, a trial call goes through and closes the circuit.
        prometheusUp = true;
        await Task.Delay(TimeSpan.FromMilliseconds(700));

        Assert.True((await monitoring.GetHostMetricsAsync()).IsSuccess);
        Assert.True((await monitoring.GetContainerMetricsAsync()).IsSuccess);
        Assert.True(stub.Attempts > attemptsWhileOpen);
    }

    [Fact]
    public async Task A_failing_trial_call_reopens_the_circuit()
    {
        var stub = new StubPrometheusHandler((_, _, _) => throw new HttpRequestException("still refused"));
        var (services, monitoring) = MonitoringServiceFactory.Create(stub,
            resilience: options => options.CircuitBreaker.BreakDuration = TimeSpan.FromMilliseconds(500));
        await using var _ = services;
        for (var i = 0; i < 3; i++)
        {
            await monitoring.GetHostMetricsAsync();
        }

        await Task.Delay(TimeSpan.FromMilliseconds(700));
        var beforeTrial = stub.Attempts;
        await monitoring.GetHostMetricsAsync(); // the trial call: reaches Prometheus once, fails
        var afterTrial = stub.Attempts;
        await monitoring.GetHostMetricsAsync(); // open again: fails fast

        Assert.Equal(beforeTrial + 1, afterTrial);
        Assert.Equal(afterTrial, stub.Attempts);
    }

    // ---- Configuration ---------------------------------------------------------------------

    [Theory]
    [InlineData("MaxRetryAttempts", 0)]  // The resilience library requires at least 1.
    [InlineData("MaxRetryAttempts", 6)]
    public void Invalid_retry_settings_are_rejected_at_start_up(string setting, int value)
    {
        var options = new PrometheusOptions { MaxRetryAttempts = value };

        Assert.Contains(options.Validate(), error => error.Contains(setting));
    }

    [Fact]
    public void A_total_timeout_shorter_than_one_attempt_is_rejected() =>
        Assert.Contains(
            new PrometheusOptions { AttemptTimeout = TimeSpan.FromSeconds(5), TotalTimeout = TimeSpan.FromSeconds(2) }.Validate(),
            error => error.Contains("TotalTimeout"));
}
