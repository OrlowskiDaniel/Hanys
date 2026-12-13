namespace Hanys.Web.Components.Models3D;

/// <summary>Which 3D model a <see cref="Model3D"/> shows.</summary>
public enum Model3DKind { Earth, Computer, Keyboard, Rack, Repo, Api, CSharp, Homelab, Dactyl }

/// <summary>Options for <see cref="Model3DKind.Computer"/>: the retro PC terminal.</summary>
public sealed record TerminalOptions
{
    /// <summary>Text before the cursor, for example "daniel@portfolio:~$ ".</summary>
    public string? Prompt { get; init; }

    /// <summary>
    /// Command name → text it prints. Adds new commands or replaces built-in ones
    /// (about, projects, skills, contact, ...). "help" lists them all automatically.
    /// Use \n for line breaks; lines wrap at 46 characters.
    /// </summary>
    public Dictionary<string, string> Commands { get; init; } = [];
}

/// <summary>Options for <see cref="Model3DKind.Rack"/>: the units in the rack.</summary>
/// <param name="Units">Listed from the bottom of the rack up. The rack holds about 17U in total.</param>
public sealed record RackOptions(IReadOnlyList<RackUnit> Units);

/// <param name="Type">How the front panel looks.</param>
/// <param name="U">Height in rack units (1U is one slot). Storage looks best at 3U, UPS at 2U.</param>
/// <param name="Name">Short name shown on the panel, for example "api-01".</param>
/// <param name="Desc">Shown in the tooltip when hovering the unit.</param>
public sealed record RackUnit(RackUnitType Type, int U = 1, string? Name = null, string? Desc = null);

public enum RackUnitType { Server, Storage, Switch, Ups, Patch, Blank }

/// <summary>Options for <see cref="Model3DKind.Earth"/>: the cities on the globe.</summary>
public sealed record GlobeOptions(IReadOnlyList<GlobeCity> Cities);

public sealed record GlobeCity(string Name, double Lat, double Lon);

/// <summary>Options for <see cref="Model3DKind.Repo"/>: one GitHub repository.</summary>
public sealed record RepoOptions
{
    public required string Name { get; init; }
    public string? Description { get; init; }

    /// <summary>Clicking the card opens this link in a new tab.</summary>
    public string? Url { get; init; }

    /// <summary>Percentages as GitHub shows them. Anything missing up to 100% is shown as "Other".</summary>
    public IReadOnlyList<RepoLanguage> Languages { get; init; } = [];

    public string? LatestCommit { get; init; }

    /// <summary>For example "2 months ago".</summary>
    public string? LatestCommitWhen { get; init; }

    /// <summary>For example "today".</summary>
    public string? LastPush { get; init; }

    /// <summary>A short line such as "No commits in the last 6 months".</summary>
    public string? Activity { get; init; }

    public int? Stars { get; init; }
    public int? Forks { get; init; }
}

/// <param name="Color">CSS color. Leave null to use GitHub's color for well-known languages.</param>
public sealed record RepoLanguage(string Name, double Percent, string? Color = null);

/// <summary>Options for <see cref="Model3DKind.Api"/>. Clicking an endpoint sends a real GET request from the browser.</summary>
public sealed record ApiOptions
{
    /// <summary>Shown on the core, and removed from the endpoint labels to keep them short.</summary>
    public string BasePath { get; init; } = "/api/v1";

    /// <summary>Where requests go, for example "https://api.example.com". Null means the current site.</summary>
    public string? Origin { get; init; }

    /// <summary>False simulates the responses instead of calling the API.</summary>
    public bool Live { get; init; } = true;

    /// <summary>Requests per minute, shown as the gauge under the core.</summary>
    public int RateLimit { get; init; } = 60;

    public IReadOnlyList<ApiEndpoint>? Endpoints { get; init; }
}

/// <param name="Path">As documented, for example "/api/v1/services/{slug}".</param>
/// <param name="TryPath">What to actually request when Path has a {parameter}, for example "/api/v1/services/grafana".</param>
public sealed record ApiEndpoint(string Path, string Method = "GET", string? Description = null, string? TryPath = null);

/// <summary>Options for <see cref="Model3DKind.CSharp"/>: the C# logo with what you build orbiting around it.</summary>
public sealed record CSharpOptions
{
    /// <summary>Tooltip on the logo.</summary>
    public string? Tagline { get; init; }
    public IReadOnlyList<CSharpUse>? Uses { get; init; }

    /// <summary>Words that float around the logo. Null uses C# keywords.</summary>
    public IReadOnlyList<string>? Keywords { get; init; }
}

public sealed record CSharpUse(string Label, string Description, CSharpIcon Icon);

public enum CSharpIcon { Game, Desktop, Web, Database, Api, Cloud }

/// <summary>
/// Options for <see cref="Model3DKind.Homelab"/>: the black tower PC with labels pointing at its parts.
/// On an interactive page, changing these values updates the labels without rebuilding the model.
/// </summary>
public sealed record HomelabOptions
{
    /// <summary>Shown on the front and on the PSU cover, for example "docker-host".</summary>
    public string? Name { get; init; }

    /// <summary>0–100. The fans spin faster and the disk light blinks more as it goes up.</summary>
    public double? CpuPercent { get; init; }

    /// <summary>True cycles the LEDs through colors; false keeps them on <see cref="Accent"/>.</summary>
    public bool Rgb { get; init; } = true;

    /// <summary>CSS color for the LEDs when <see cref="Rgb"/> is false.</summary>
    public string? Accent { get; init; }

    public IReadOnlyList<HomelabSpec> Specs { get; init; } = [];
}

/// <param name="Part">Which part of the PC the label points at.</param>
/// <param name="Side">Force the label to one side. Null picks the side nearest the part.</param>
public sealed record HomelabSpec(HomelabPart Part, string Title, string Value, string? Detail = null, CalloutSide? Side = null);

public enum HomelabPart { Cpu, Memory, Disk, Gpu, Psu, Network, Fans, Power, Case }

public enum CalloutSide { Left, Right }
