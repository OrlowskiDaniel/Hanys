namespace Hanys.Web.Security.Authentication;

internal static class ReturnUrls
{
    public const string Default = "/admin";

    /// <summary>
    /// The URL to go to after signing in, if it's a path on this site; otherwise the admin home.
    /// Prevents an open redirect through <c>?returnUrl=https://evil.example</c>, <c>//evil.example</c>
    /// or <c>/\evil.example</c> (browsers treat a backslash like a slash).
    /// </summary>
    public static string Sanitize(string? returnUrl) => IsLocal(returnUrl) ? returnUrl! : Default;

    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url)
        && url.Length <= 2048
        && url[0] == '/'
        && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
        && !url.Any(char.IsControl);
}
