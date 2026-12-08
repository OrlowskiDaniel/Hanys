using System.Reflection;

namespace Hanys.ArchitectureTests;

/// <summary>The solution's projects, each found through a type it owns.</summary>
internal static class Layers
{
    public static readonly Assembly Domain = typeof(Hanys.Domain.Entities.Project).Assembly;
    public static readonly Assembly Contracts = typeof(Hanys.Contracts.Api.ApiErrorCodes).Assembly;
    public static readonly Assembly Application = typeof(Hanys.Application.DependencyInjection).Assembly;
    public static readonly Assembly Infrastructure = typeof(Hanys.Infrastructure.DependencyInjection).Assembly;
    public static readonly Assembly Web = typeof(Hanys.Web.GlobalExceptionHandler).Assembly;
    public static readonly Assembly Agent = typeof(Hanys.Agent.AgentOptions).Assembly;

    public const string DomainNamespace = "Hanys.Domain";
    public const string ContractsNamespace = "Hanys.Contracts";
    public const string ApplicationNamespace = "Hanys.Application";
    public const string InfrastructureNamespace = "Hanys.Infrastructure";
    public const string WebNamespace = "Hanys.Web";
    public const string AgentNamespace = "Hanys.Agent";

    /// <summary>The repository root (the folder holding <c>hanys.slnx</c>).</summary>
    public static DirectoryInfo RepositoryRoot { get; } = FindRepositoryRoot();

    private static DirectoryInfo FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "hanys.slnx")))
            {
                return directory;
            }
        }

        throw new InvalidOperationException("hanys.slnx not found above " + AppContext.BaseDirectory);
    }
}
