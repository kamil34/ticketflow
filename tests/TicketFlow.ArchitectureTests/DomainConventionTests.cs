using System.Reflection;
using ArchUnitNET.xUnitV3;
using TicketFlow.Domain.Abstractions;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static TicketFlow.ArchitectureTests.ArchitectureFixture;

namespace TicketFlow.ArchitectureTests;

/// <summary>Rich-domain-model conventions: state changes go through behaviour methods and factories, never through setters.</summary>
public sealed class DomainConventionTests
{
    private const BindingFlags DeclaredInstanceMembers =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly List<Type> Entities =
        [.. DomainAssembly.SourceTypes().Where(t => t.IsClass && typeof(Entity).IsAssignableFrom(t))];

    [Fact]
    public void Entities_ShouldNotHavePublicSetters()
    {
        Assert.NotEmpty(Entities); // guards against the rule passing vacuously after a refactoring
        AssertNoViolations(
            Entities.SelectMany(e => e.GetProperties(DeclaredInstanceMembers))
                .Where(p => p.SetMethod is { IsPublic: true })
                .Select(p => $"{p.DeclaringType!.FullName}.{p.Name}"),
            "Entity state may only change through domain methods (private/protected setters or init only).");
    }

    [Fact]
    public void Entities_ShouldNotHavePublicConstructors() =>
        AssertNoViolations(
            Entities.Where(e => e.GetConstructors(BindingFlags.Instance | BindingFlags.Public).Length > 0).Select(e => e.FullName!),
            "Entities are created through static factory methods that enforce invariants and return Result.");

    [Fact]
    public void DomainEvents_ShouldBeSealedRecordsEndingWithDomainEvent() =>
        Classes().That().ResideInAssembly(DomainAssembly).And().ImplementInterface(typeof(IDomainEvent))
            .Should().BeSealed().AndShould().BeRecord().AndShould().HaveNameEndingWith("DomainEvent")
            .Because("domain events are immutable facts and must not be confused with integration events")
            .Check(Architecture);

    [Fact]
    public void ErrorCatalogs_ShouldBeStatic() =>
        AssertNoViolations(
            DomainAssembly.SourceTypes().Where(t => t.Name.EndsWith("Errors", StringComparison.Ordinal) && !t.IsStatic()).Select(t => t.FullName!),
            "*Errors classes are static catalogs of predefined Error values, not instantiable types.");
}
