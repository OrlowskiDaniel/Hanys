using System.Reflection;
using System.Xml.Linq;

namespace Hanys.ArchitectureTests;

/// <summary>
/// Clean Architecture at the project level: each project may only reference the projects listed
/// here. Read from the .csproj files, so a new reference fails the build's tests before review.
/// </summary>
public sealed class ProjectDependencyTests
{
    // The whole allowed graph. Anything not listed is forbidden.
    private static readonly Dictionary<string, string[]> AllowedProjectReferences = new()
    {
        ["Hanys.Domain"] = [],
        ["Hanys.Contracts"] = [],
        ["Hanys.Application"] = ["Hanys.Domain", "Hanys.Contracts"],
        ["Hanys.Infrastructure"] = ["Hanys.Domain", "Hanys.Application"],
        ["Hanys.Web"] = ["Hanys.Application", "Hanys.Infrastructure", "Hanys.Contracts"],
        // The management agent holds Docker access; it shares only the wire protocol with the web app.
        ["Hanys.Agent"] = ["Hanys.Contracts"],
    };

    public static TheoryData<string> SourceProjects => new(AllowedProjectReferences.Keys);

    [Fact]
    public void Every_source_project_has_a_rule()
    {
        var projects = Directory.GetFiles(Path.Combine(Layers.RepositoryRoot.FullName, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension)
            .Order()
            .ToArray();

        Assert.Equal(AllowedProjectReferences.Keys.Order(), projects);
    }

    [Theory]
    [MemberData(nameof(SourceProjects))]
    public void Project_references_follow_the_dependency_rule(string project)
    {
        var references = ProjectReferences(project);

        var forbidden = references.Except(AllowedProjectReferences[project]).ToArray();

        Assert.True(forbidden.Length == 0, $"{project} must not reference {string.Join(", ", forbidden)}.");
    }

    [Fact]
    public void No_source_project_references_a_test_project()
    {
        foreach (var project in AllowedProjectReferences.Keys)
        {
            Assert.DoesNotContain(ProjectReferences(project), reference => reference.EndsWith("Tests", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("Hanys.Domain")]
    [InlineData("Hanys.Contracts")]
    public void Inner_projects_use_no_packages(string project)
    {
        var packages = Load(project).Descendants("PackageReference").Select(p => (string?)p.Attribute("Include")).ToArray();

        Assert.Empty(packages);
    }

    // Compiled references catch what a project gets transitively and then actually uses.
    [Theory]
    [InlineData("Domain")]
    [InlineData("Contracts")]
    public void Inner_assemblies_reference_only_the_base_class_library(string layer)
    {
        var assembly = layer == "Domain" ? Layers.Domain : Layers.Contracts;

        var outside = References(assembly).Where(name => !IsBaseClassLibrary(name)).ToArray();

        Assert.True(outside.Length == 0, $"{assembly.GetName().Name} references {string.Join(", ", outside)}.");
    }

    [Fact]
    public void Application_uses_no_infrastructure_or_web_frameworks()
    {
        string[] forbidden =
        [
            "Hanys.Infrastructure", "Hanys.Web", "Hanys.Agent",
            "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "Microsoft.Extensions.Http",
        ];

        var used = References(Layers.Application).Where(name => forbidden.Any(f => name.StartsWith(f, StringComparison.Ordinal))).ToArray();

        Assert.True(used.Length == 0, $"Hanys.Application references {string.Join(", ", used)}.");
    }

    [Fact]
    public void Infrastructure_does_not_reach_up_into_the_web_app_or_agent()
    {
        var used = References(Layers.Infrastructure)
            .Where(name => name is "Hanys.Web" or "Hanys.Agent" || name.StartsWith("Microsoft.AspNetCore.Components", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(used);
    }

    [Fact]
    public void Agent_has_no_access_to_the_database_or_the_web_apps_layers()
    {
        string[] forbidden = ["Hanys.Domain", "Hanys.Application", "Hanys.Infrastructure", "Hanys.Web", "Npgsql", "Microsoft.EntityFrameworkCore"];

        var used = References(Layers.Agent).Where(name => forbidden.Any(f => name.StartsWith(f, StringComparison.Ordinal))).ToArray();

        Assert.True(used.Length == 0, $"Hanys.Agent references {string.Join(", ", used)}.");
    }

    [Fact]
    public void Web_app_never_references_the_agent()
    {
        // The public app talks to the agent over signed HTTP only; it must never get Docker access itself.
        Assert.DoesNotContain("Hanys.Agent", References(Layers.Web));
        Assert.DoesNotContain("Hanys.Agent", ProjectReferences("Hanys.Web"));
    }

    private static string[] References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(name => name.Name!).ToArray();

    private static bool IsBaseClassLibrary(string name) =>
        name is "System.Runtime" or "netstandard" or "mscorlib" or "System.Private.CoreLib"
        || name.StartsWith("System.", StringComparison.Ordinal);

    private static string[] ProjectReferences(string project) =>
        Load(project).Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension(((string)reference.Attribute("Include")!).Replace('\\', '/')))
            .ToArray();

    private static XDocument Load(string project) =>
        XDocument.Load(Path.Combine(Layers.RepositoryRoot.FullName, "src", project, project + ".csproj"));
}
