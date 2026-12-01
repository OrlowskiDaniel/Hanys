using System.Globalization;
using Hanys.Contracts.Agent;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Hanys.Agent.Security;

/// <summary>
/// Rejects every request that isn't signed by a configured key, before routing can run anything.
/// A valid request has a known key id, a timestamp within the allowed skew, a nonce not seen
/// before, and a correct HMAC over method, path, query, timestamp, nonce and body. Clients get the
/// same 401 for every failure; the reason is logged here.
/// </summary>
internal sealed partial class SignedRequestMiddleware(
    RequestDelegate next,
    IOptions<AgentOptions> options,
    IMemoryCache seenNonces,
    TimeProvider timeProvider,
    ILogger<SignedRequestMiddleware> logger)
{
    public const string KeyIdItem = "agent.keyId";

    /// <summary>Requests carry no body today; anything larger is refused unread.</summary>
    private const int MaxBodyBytes = 16 * 1024;

    private readonly Dictionary<string, byte[]> _keys = options.Value.Keys
        .ToDictionary(key => key.Key, key => AgentProtocol.DecodeSecret(key.Value)!, StringComparer.Ordinal);

    public async Task InvokeAsync(HttpContext context)
    {
        var failure = await VerifyAsync(context);
        if (failure is not null)
        {
            LogRejected(logger, failure, context.Request.Method, context.Request.Path, context.Connection.RemoteIpAddress?.ToString());
            await AgentResults.WriteAsync(context, StatusCodes.Status401Unauthorized, AgentErrorCodes.Unauthorized, "The request is not signed correctly.");
            return;
        }

        await next(context);
    }

    /// <returns>Why the request is rejected, or null when it's valid.</returns>
    private async Task<string?> VerifyAsync(HttpContext context)
    {
        var request = context.Request;
        var keyId = request.Headers[AgentProtocol.KeyIdHeader].ToString();
        var timestampText = request.Headers[AgentProtocol.TimestampHeader].ToString();
        var nonce = request.Headers[AgentProtocol.NonceHeader].ToString();
        var signature = request.Headers[AgentProtocol.SignatureHeader].ToString();

        if (keyId.Length == 0 || timestampText.Length == 0 || nonce.Length == 0 || signature.Length == 0)
        {
            return "missing signature headers";
        }

        if (!_keys.TryGetValue(keyId, out var secret))
        {
            return "unknown key id";
        }

        if (!long.TryParse(timestampText, NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp))
        {
            return "malformed timestamp";
        }

        var skew = options.Value.AllowedClockSkew;
        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        if (Math.Abs(now - timestamp) > skew.TotalSeconds)
        {
            return "timestamp outside the allowed clock skew";
        }

        if (nonce.Length is < 16 or > 64)
        {
            return "malformed nonce";
        }

        if (request.ContentLength > MaxBodyBytes)
        {
            return "body too large";
        }

        var body = await ReadBodyAsync(request, context.RequestAborted);
        if (body is null)
        {
            return "body too large";
        }

        // The target exactly as sent. Request.Path is already decoded, so "a%20b" would no longer
        // match what the client signed.
        var (path, query) = SplitTarget(context.Features.Get<IHttpRequestFeature>()?.RawTarget, request);
        var canonical = AgentProtocol.CanonicalRequest(request.Method, path, query, timestamp, nonce, body);
        if (!AgentProtocol.Verify(secret, canonical, signature))
        {
            return "bad signature";
        }

        // Only after the signature checks out, so nobody can fill the cache with junk nonces.
        // Kept for twice the skew: a request older than that is refused by its timestamp anyway.
        var nonceKey = $"nonce:{keyId}:{nonce}";
        if (seenNonces.TryGetValue(nonceKey, out _))
        {
            return "replayed nonce";
        }

        seenNonces.Set(nonceKey, true, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = skew * 2, Size = 1 });
        context.Items[KeyIdItem] = keyId;
        return null;
    }

    private static (string Path, string Query) SplitTarget(string? rawTarget, HttpRequest request)
    {
        if (string.IsNullOrEmpty(rawTarget) || rawTarget[0] != '/')
        {
            return (request.Path.ToUriComponent(), request.QueryString.ToUriComponent());
        }

        var queryStart = rawTarget.IndexOf('?', StringComparison.Ordinal);
        return queryStart < 0 ? (rawTarget, "") : (rawTarget[..queryStart], rawTarget[queryStart..]);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rejected {Method} {Path} from {ClientIp}: {Reason}")]
    private static partial void LogRejected(ILogger logger, string reason, string method, string path, string? clientIp);
}
