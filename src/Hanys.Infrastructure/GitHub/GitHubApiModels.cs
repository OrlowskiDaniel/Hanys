using System.Text.Json.Serialization;

namespace Hanys.Infrastructure.GitHub;

// Wire format of the GitHub REST API (https://docs.github.com/rest) and the one GraphQL query
// Hanys sends. Only the fields Hanys reads are modelled.

internal sealed record GitHubRepositoryDto(
    long Id,
    string Name,
    string FullName,
    string? Description,
    string HtmlUrl,
    string? Homepage,
    string? Language,
    IReadOnlyList<string>? Topics,
    bool Private,
    bool Fork,
    bool Archived,
    string? DefaultBranch,
    int StargazersCount,
    int ForksCount,
    int OpenIssuesCount,
    int Size,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PushedAt);

internal sealed record GitHubCommitDto(string Sha, string HtmlUrl, GitHubCommitDetailDto Commit, GitHubUserDto? Author);

internal sealed record GitHubCommitDetailDto(string Message, GitHubCommitSignatureDto? Author, GitHubCommitSignatureDto? Committer);

internal sealed record GitHubCommitSignatureDto(string? Name, DateTimeOffset? Date);

internal sealed record GitHubUserDto(string Login);

/// <param name="Week">Unix seconds of the Sunday the week starts on.</param>
internal sealed record GitHubCommitActivityDto(long Week, int Total);

/// <summary>GitHub's error body: <c>{"message": "...", "documentation_url": "..."}</c>.</summary>
internal sealed record GitHubErrorDto(string? Message);

internal sealed record GraphQlRequest(string Query, IReadOnlyDictionary<string, string> Variables);

internal sealed record GraphQlResponse<T>(T? Data, IReadOnlyList<GraphQlError>? Errors);

/// <param name="Type">For example <c>NOT_FOUND</c> or <c>RATE_LIMITED</c>.</param>
internal sealed record GraphQlError(string? Type, string? Message);

internal sealed record PinnedData(PinnedUser? User);

internal sealed record PinnedUser(PinnedItems PinnedItems);

internal sealed record PinnedItems(IReadOnlyList<PinnedRepository?> Nodes);

internal sealed record PinnedRepository(string NameWithOwner);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(List<GitHubRepositoryDto>))]
[JsonSerializable(typeof(List<GitHubCommitDto>))]
[JsonSerializable(typeof(List<GitHubCommitActivityDto>))]
[JsonSerializable(typeof(Dictionary<string, long>))]
[JsonSerializable(typeof(GitHubErrorDto))]
internal sealed partial class GitHubRestJsonContext : JsonSerializerContext;

// GraphQL uses camelCase field names, unlike REST.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(GraphQlRequest))]
[JsonSerializable(typeof(GraphQlResponse<PinnedData>))]
internal sealed partial class GitHubGraphQlJsonContext : JsonSerializerContext;
