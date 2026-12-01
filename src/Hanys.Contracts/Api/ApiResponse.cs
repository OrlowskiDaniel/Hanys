using System.Text.Json.Serialization;

namespace Hanys.Contracts.Api;

/// <summary>
/// The envelope every successful public API response uses: the resource in <see cref="Data"/>,
/// information about the response in <see cref="Meta"/>. Failures use RFC 9457 problem details
/// (<c>application/problem+json</c>) instead; see <see cref="ApiErrorCodes"/>.
/// </summary>
public sealed record ApiResponse<T>(T Data, ApiMeta Meta);

/// <param name="ApiVersion">The version that served the response, e.g. <c>v1</c>.</param>
/// <param name="GeneratedAtUtc">When the server built the response.</param>
/// <param name="Count">Number of items, for list responses only.</param>
public sealed record ApiMeta(
    string ApiVersion,
    DateTimeOffset GeneratedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Count = null);
