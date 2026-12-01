using System.Globalization;
using Hanys.Contracts.Responses;

namespace Hanys.Web.Components.Repositories;

/// <summary>Display formatting for GitHub repositories. Invariant culture, like the dashboard.</summary>
internal static class RepositoryFormat
{
    /// <summary>Languages shown as tags; the rest are summarised as "+N".</summary>
    public const int MaxLanguageTags = 4;

    /// <summary>Weeks of activity drawn in the sparkline.</summary>
    public const int ActivityWeeks = 26;

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    // GitHub's own language colours (github-linguist), so the tags match what people know from
    // GitHub. Languages not listed get a stable colour from the site's palette.
    private static readonly Dictionary<string, string> LanguageColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C#"] = "#178600",
        ["HTML"] = "#e34c26",
        ["CSS"] = "#663399",
        ["SCSS"] = "#c6538c",
        ["JavaScript"] = "#f1e05a",
        ["TypeScript"] = "#3178c6",
        ["Python"] = "#3572a5",
        ["Java"] = "#b07219",
        ["Kotlin"] = "#a97bff",
        ["PHP"] = "#4f5d95",
        ["Blade"] = "#f7523f",
        ["Go"] = "#00add8",
        ["Rust"] = "#dea584",
        ["C"] = "#555555",
        ["C++"] = "#f34b7d",
        ["Shell"] = "#89e051",
        ["PowerShell"] = "#012456",
        ["Dockerfile"] = "#384d54",
        ["Vue"] = "#41b883",
        ["Svelte"] = "#ff3e00",
        ["Dart"] = "#00b4ab",
        ["Swift"] = "#f05138",
        ["Ruby"] = "#701516",
        ["Lua"] = "#000080",
        ["GDScript"] = "#355570",
        ["Jupyter Notebook"] = "#da5b0b",
    };

    private static readonly string[] FallbackColors =
        ["var(--blue)", "var(--purple)", "var(--orange)", "var(--accent-strong)", "var(--muted)"];

    public static string LanguageColor(string language)
    {
        if (LanguageColors.TryGetValue(language, out var color))
        {
            return color;
        }

        // string.GetHashCode is randomised per process; this keeps a language's colour stable.
        var hash = language.Aggregate(17, (current, c) => unchecked((current * 31) + char.ToLowerInvariant(c)));
        return FallbackColors[(int)((uint)hash % FallbackColors.Length)];
    }

    /// <summary>"12", "1.2k", "15k".</summary>
    public static string Count(int value) => value switch
    {
        < 1000 => value.ToString(Culture),
        < 10_000 => (value / 1000.0).ToString("0.#", Culture) + "k",
        _ => (value / 1000).ToString(Culture) + "k"
    };

    /// <summary>"42%", "4.5%", "&lt;0.1%".</summary>
    public static string Percent(double value) => value switch
    {
        < 0.1 => "<0.1%",
        < 10 => value.ToString("0.#", Culture) + "%",
        _ => value.ToString("0", Culture) + "%"
    };

    /// <summary>"today", "yesterday", "5 days ago", "3 weeks ago", "4 months ago", "2 years ago".</summary>
    public static string Ago(DateTimeOffset when, DateTimeOffset now)
    {
        var days = (int)Math.Floor((now - when).TotalDays);
        return days switch
        {
            < 1 => "today",
            1 => "yesterday",
            < 14 => $"{days} days ago",
            < 60 => $"{days / 7} weeks ago",
            < 365 => $"{Math.Max(2, days / 30)} months ago",
            < 730 => "a year ago",
            _ => $"{days / 365} years ago"
        };
    }

    /// <summary>"30 Nov 2026", for tooltips next to a relative time.</summary>
    public static string Date(DateTimeOffset when) => when.ToString("d MMM yyyy", Culture);

    /// <summary>The last <see cref="ActivityWeeks"/> weeks, oldest first, padded with zeros when
    /// GitHub returned fewer (a new repository, or statistics not computed yet).</summary>
    public static IReadOnlyList<int> RecentWeeks(IReadOnlyList<WeeklyCommitsResponse> activity)
    {
        var commits = activity.OrderBy(week => week.WeekStart).Select(week => week.Commits).TakeLast(ActivityWeeks).ToList();
        return Enumerable.Repeat(0, ActivityWeeks - commits.Count).Concat(commits).ToList();
    }

    /// <summary>"No commits in the last 6 months", "1 commit in the last 6 months", "23 commits...".</summary>
    public static string ActivitySummary(IReadOnlyList<int> weeks)
    {
        var total = weeks.Sum();
        var period = weeks.Count == ActivityWeeks ? "the last 6 months" : $"the last {weeks.Count} weeks";
        return total switch
        {
            0 => $"No commits in {period}",
            1 => $"1 commit in {period}",
            _ => $"{total.ToString(Culture)} commits in {period}"
        };
    }

    /// <summary>"github.com/octo/hanys" from "https://github.com/octo/hanys", for link text.</summary>
    public static string DisplayUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? (uri.Host + uri.AbsolutePath).TrimEnd('/')
            : url;
}
