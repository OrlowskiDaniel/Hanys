using NetArchTest.Rules;

namespace Hanys.ArchitectureTests;

/// <summary>
/// The dependency rule at the type level: inner layers never use outer ones. NetArchTest reads
/// the IL, so this also catches a dependency that sneaks in through a transitive reference.
/// </summary>
public sealed class LayerDependencyTests
{
    [Fact]
    public void Domain_depends_on_no_other_layer() =>
        AssertHolds(Types.InAssembly(Layers.Domain)
            .ShouldNot()
            .HaveDependencyOnAny(
                Layers.ApplicationNamespace, Layers.InfrastructureNamespace, Layers.WebNamespace,
                Layers.ContractsNamespace, Layers.AgentNamespace)
            .GetResult());

    [Fact]
    public void Domain_knows_nothing_about_persistence_or_the_web() =>
        AssertHolds(Types.InAssembly(Layers.Domain)
            .ShouldNot()
            .HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "Microsoft.Extensions")
            .GetResult());

    [Fact]
    public void Contracts_depend_on_no_other_layer() =>
        AssertHolds(Types.InAssembly(Layers.Contracts)
            .ShouldNot()
            .HaveDependencyOnAny(
                Layers.DomainNamespace, Layers.ApplicationNamespace, Layers.InfrastructureNamespace,
                Layers.WebNamespace, Layers.AgentNamespace)
            .GetResult());

    [Fact]
    public void Application_does_not_depend_on_infrastructure_or_presentation() =>
        AssertHolds(Types.InAssembly(Layers.Application)
            .ShouldNot()
            .HaveDependencyOnAny(Layers.InfrastructureNamespace, Layers.WebNamespace, Layers.AgentNamespace)
            .GetResult());

    [Fact]
    public void Application_uses_abstractions_not_frameworks() =>
        AssertHolds(Types.InAssembly(Layers.Application)
            .ShouldNot()
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "System.Net.Http.HttpClient",
                "Microsoft.Extensions.Hosting.BackgroundService")
            .GetResult());

    [Fact]
    public void Infrastructure_does_not_depend_on_presentation() =>
        AssertHolds(Types.InAssembly(Layers.Infrastructure)
            .ShouldNot()
            .HaveDependencyOnAny(Layers.WebNamespace, Layers.AgentNamespace)
            .GetResult());

    [Fact]
    public void Web_components_go_through_the_application_layer_not_the_database()
    {
        // Pages, components and API endpoints read data through Application services. Only
        // composition (Program, health checks) and the Identity integration may touch EF Core.
        AssertHolds(Types.InAssembly(Layers.Web)
            .That().ResideInNamespaceStartingWith("Hanys.Web.Components")
            .Or().ResideInNamespaceStartingWith("Hanys.Web.Api")
            .Or().ResideInNamespaceStartingWith("Hanys.Web.Realtime")
            .ShouldNot()
            .HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore", "Npgsql", "Hanys.Infrastructure.Persistence")
            .GetResult());
    }

    [Fact]
    public void Agent_depends_only_on_the_shared_contracts() =>
        AssertHolds(Types.InAssembly(Layers.Agent)
            .ShouldNot()
            .HaveDependencyOnAny(
                Layers.DomainNamespace, Layers.ApplicationNamespace, Layers.InfrastructureNamespace, Layers.WebNamespace)
            .GetResult());

    internal static void AssertHolds(TestResult result) =>
        Assert.True(result.IsSuccessful,
            "Offending types: " + string.Join(", ", result.FailingTypeNames ?? []));
}
