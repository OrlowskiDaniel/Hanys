using System.Globalization;

namespace Hanys.Web.Components.Admin;

internal static class AdminFormat
{
    /// <summary>"3 min ago · 14:03 UTC", or "—" for no value.</summary>
    public static string When(DateTimeOffset? value, DateTimeOffset now) => value is { } at
        ? $"{Relative(now - at)} · {at.UtcDateTime.ToString(at.UtcDateTime.Date == now.UtcDateTime.Date ? "HH:mm" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC"
        : "—";

    public static string Duration(TimeSpan span) => span.TotalDays >= 1
        ? $"{(int)span.TotalDays}d {span.Hours}h"
        : span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m" : $"{span.Minutes}m {span.Seconds}s";

    private static string Relative(TimeSpan ago) => ago switch
    {
        { TotalSeconds: < 0 } => "in " + Duration(-ago),
        { TotalSeconds: < 60 } => "just now",
        { TotalMinutes: < 60 } => $"{(int)ago.TotalMinutes} min ago",
        { TotalHours: < 48 } => $"{(int)ago.TotalHours} h ago",
        _ => $"{(int)ago.TotalDays} days ago"
    };
}
