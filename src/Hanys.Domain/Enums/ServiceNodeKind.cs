namespace Hanys.Domain.Enums;

/// <summary>What a topology node is.</summary>
public enum ServiceNodeKind
{
    /// <summary>A machine: a VM or physical server that runs other nodes.</summary>
    Host = 0,

    /// <summary>A Docker container.</summary>
    Container = 1,

    /// <summary>An application endpoint that is health-checked (HTTP or TCP).</summary>
    Service = 2
}
