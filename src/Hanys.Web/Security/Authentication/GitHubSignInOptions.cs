namespace Hanys.Web.Security.Authentication;

/// <summary>
/// The GitHub OAuth app used to sign in. Keep the secret out of appsettings: use
/// <c>dotnet user-secrets</c> locally and environment variables
/// (<c>Authentication__GitHub__ClientSecret</c>) in deployment. Without both values GitHub
/// sign-in is off and nobody can reach the admin area.
/// </summary>
public sealed class GitHubSignInOptions
{
    public const string SectionName = "Authentication:GitHub";

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
