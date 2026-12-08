using System.Reflection;
using System.Runtime.CompilerServices;
using Hanys.Domain.Common;
using Microsoft.Extensions.Hosting;
using NetArchTest.Rules;
using static Hanys.ArchitectureTests.LayerDependencyTests;

namespace Hanys.ArchitectureTests;

/// <summary>Design conventions the codebase relies on, enforced so they survive refactoring.</summary>
public sealed class ConventionTests
{
    private const string EntitiesNamespace = "Hanys.Domain.Entities";

    [Fact]
    public void Domain_entities_are_sealed() =>
        AssertHolds(Types.InAssembly(Layers.Domain)
            .That().ResideInNamespace(EntitiesNamespace).And().AreClasses()
            .Should().BeSealed()
            .GetResult());

    [Fact]
    public void Domain_entities_change_only_through_their_methods()
    {
        // No public setters: every change goes through a method that validates it.
        var settable = EntityTypes()
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.SetMethod?.IsPublic == true)
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToArray();

        Assert.True(settable.Length == 0, "Public setters: " + string.Join(", ", settable));
    }

    [Fact]
    public void Domain_entities_are_created_through_factories_not_constructors()
    {
        // EF Core needs a parameterless constructor; it must not be public, or an entity could
        // skip its factory's validation.
        var withPublicConstructor = EntityTypes()
            .Where(type => type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Length > 0)
            .Select(type => type.Name)
            .ToArray();

        Assert.True(withPublicConstructor.Length == 0, "Public constructors: " + string.Join(", ", withPublicConstructor));
    }

    [Fact]
    public void Domain_value_objects_are_immutable()
    {
        var mutable = Layers.Domain.GetTypes()
            .Where(type => type.Namespace == "Hanys.Domain.ValueObjects" && !IsCompilerGenerated(type))
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.SetMethod is { IsPublic: true } setter && !IsInitOnly(setter))
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToArray();

        Assert.True(mutable.Length == 0, "Mutable value objects: " + string.Join(", ", mutable));
    }

    [Fact]
    public void Contracts_are_immutable_and_sealed()
    {
        AssertHolds(Types.InAssembly(Layers.Contracts).That().AreClasses().Should().BeSealed().GetResult());

        var mutable = Layers.Contracts.GetExportedTypes()
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.SetMethod is { IsPublic: true } setter && !IsInitOnly(setter))
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToArray();

        Assert.True(mutable.Length == 0, "Settable contract properties: " + string.Join(", ", mutable));
    }

    [Fact]
    public void Domain_throws_only_its_own_validation_exception()
    {
        var exceptions = Layers.Domain.GetTypes().Where(type => typeof(Exception).IsAssignableFrom(type)).ToArray();

        Assert.Equal([typeof(DomainValidationException)], exceptions);
    }

    [Fact]
    public void Exceptions_are_named_as_exceptions() =>
        AssertHolds(Types.InAssemblies([Layers.Domain, Layers.Application, Layers.Infrastructure, Layers.Web, Layers.Agent])
            .That().Inherit(typeof(Exception))
            .Should().HaveNameEndingWith("Exception")
            .GetResult());

    [Fact]
    public void Interfaces_start_with_I() =>
        AssertHolds(Types.InAssemblies([Layers.Domain, Layers.Application, Layers.Infrastructure, Layers.Web, Layers.Agent])
            .That().AreInterfaces()
            .Should().HaveNameStartingWith("I")
            .GetResult());

    [Fact]
    public void Persistence_ports_are_declared_in_the_application_layer()
    {
        // Repositories are defined where they're used (Application) and implemented in Infrastructure.
        AssertHolds(Types.InAssembly(Layers.Application)
            .That().AreInterfaces().And().HaveNameEndingWith("Repository")
            .Should().ResideInNamespace("Hanys.Application.Interfaces.Persistence")
            .GetResult());
    }

    [Fact]
    public void Repository_implementations_are_internal_and_sealed() =>
        AssertHolds(Types.InAssembly(Layers.Infrastructure)
            .That().ResideInNamespace("Hanys.Infrastructure.Persistence.Repositories").And().AreClasses()
            .And().DoNotHaveNameMatching("<.*") // compiler-generated closures
            .Should().NotBePublic().And().BeSealed()
            .GetResult());

    [Fact]
    public void Every_persistence_port_has_exactly_one_implementation()
    {
        var ports = Layers.Application.GetTypes()
            .Where(type => type.IsInterface && type.Namespace == "Hanys.Application.Interfaces.Persistence");

        foreach (var port in ports)
        {
            var implementations = Layers.Infrastructure.GetTypes().Where(type => type.IsClass && !type.IsAbstract && port.IsAssignableFrom(type)).ToArray();
            Assert.True(implementations.Length == 1, $"{port.Name} has {implementations.Length} implementations.");
        }
    }

    [Fact]
    public void Background_jobs_live_in_infrastructure_or_the_web_hosts_realtime_layer()
    {
        // Application logic stays callable from tests; the hosting loop is an outer-layer detail.
        var hosted = new[] { Layers.Domain, Layers.Application, Layers.Infrastructure, Layers.Web }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsClass && !type.IsAbstract && typeof(IHostedService).IsAssignableFrom(type))
            .ToArray();

        Assert.NotEmpty(hosted);
        Assert.All(hosted, type => Assert.True(
            type.Namespace is "Hanys.Infrastructure.BackgroundJobs" or "Hanys.Web.Realtime",
            $"{type.FullName} is a hosted service outside BackgroundJobs/Realtime."));
    }

    [Fact]
    public void Infrastructure_implementation_details_are_not_public()
    {
        // Callers get Infrastructure only through AddInfrastructure() and Application interfaces.
        // Options classes stay public so the host can bind and validate configuration.
        string[] implementationNamespaces = ["GitHub", "Monitoring", "Management", "BackgroundJobs", "Persistence.Repositories"];

        var exposed = Layers.Infrastructure.GetExportedTypes()
            .Where(type => implementationNamespaces.Any(ns => type.Namespace!.StartsWith($"{Layers.InfrastructureNamespace}.{ns}", StringComparison.Ordinal)))
            .Where(type => !type.Name.EndsWith("Options", StringComparison.Ordinal))
            .Select(type => type.FullName)
            .ToArray();

        Assert.True(exposed.Length == 0, "Public implementation types: " + string.Join(", ", exposed));
    }

    private static Type[] EntityTypes()
    {
        var entities = Layers.Domain.GetTypes()
            .Where(type => type.Namespace == EntitiesNamespace && type.IsClass && !IsCompilerGenerated(type) && !IsRecord(type))
            .ToArray();
        Assert.Contains(typeof(Hanys.Domain.Entities.Project), entities); // the rule must see the entities it checks
        return entities;
    }

    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$") is not null;

    private static bool IsCompilerGenerated(Type type) => type.IsDefined(typeof(CompilerGeneratedAttribute)) || type.Name.StartsWith('<');

    private static bool IsInitOnly(MethodInfo setter) =>
        setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
}
