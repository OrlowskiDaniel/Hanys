namespace Hanys.Domain.Enums;

public enum RepositorySyncOutcome
{
    /// <summary>Everything was synchronized.</summary>
    Succeeded,

    /// <summary>The repository list was synchronized, but some details (pins, languages,
    /// commits, activity) could not be refreshed and kept their previous values.</summary>
    Partial,

    /// <summary>The repository list could not be read; nothing was changed.</summary>
    Failed
}
