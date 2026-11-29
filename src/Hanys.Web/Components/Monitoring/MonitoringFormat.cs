using System.Globalization;

namespace Hanys.Web.Components.Monitoring;

/// <summary>
/// Display formatting for the dashboard. It always uses the invariant culture: the site is in
/// English, and a server with a Dutch locale would otherwise print "42,5%".
/// </summary>
internal static class MonitoringFormat
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    /// <summary>"42.5%". "—" when unknown.</summary>
    public static string Percent(double? value) =>
        value is { } v ? v.ToString(v >= 10 ? "0" : "0.0", Culture) + "%" : "—";

    /// <summary>"15.6 GiB", "512 MiB", "800 B". Binary units, as Docker and Linux report them.</summary>
    public static string Bytes(long? bytes)
    {
        if (bytes is not { } value)
        {
            return "—";
        }

        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double size = value;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{value.ToString(Culture)} B"
            : size.ToString(size >= 100 ? "0" : "0.0", Culture) + " " + units[unit];
    }

    /// <summary>The two most significant units: "3d 4h", "4h 12m", "12m 5s", "45s".</summary>
    public static string Duration(long? seconds)
    {
        if (seconds is not { } total)
        {
            return "—";
        }

        var span = TimeSpan.FromSeconds(Math.Max(total, 0));
        return span switch
        {
            { TotalDays: >= 1 } => $"{(int)span.TotalDays}d {span.Hours}h",
            { TotalHours: >= 1 } => $"{span.Hours}h {span.Minutes}m",
            { TotalMinutes: >= 1 } => $"{span.Minutes}m {span.Seconds}s",
            _ => $"{span.Seconds}s"
        };
    }

    /// <summary>"just now", "12 s ago", "3 min ago", "2 h ago".</summary>
    public static string Age(TimeSpan age) => age switch
    {
        { TotalSeconds: < 5 } => "just now",
        { TotalMinutes: < 1 } => $"{(int)age.TotalSeconds} s ago",
        { TotalHours: < 1 } => $"{(int)age.TotalMinutes} min ago",
        _ => $"{(int)age.TotalHours} h ago"
    };

    /// <summary>CPU in the docker stats style: 1.0 core shows as "100%".</summary>
    public static string Cores(double? cores) => cores is { } c ? Percent(c * 100) : "—";

    /// <summary>A CSS-safe width for a 0-100 meter.</summary>
    public static string Width(double? percent) =>
        Math.Clamp(percent ?? 0, 0, 100).ToString("0.##", Culture) + "%";
}
