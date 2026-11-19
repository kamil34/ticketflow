using static TicketFlow.ArchitectureTests.ArchitectureFixture;

namespace TicketFlow.ArchitectureTests;

/// <summary>Minimal API conventions: endpoint groups are static extension classes, not public surface.</summary>
public sealed class ApiConventionTests
{
    [Fact]
    public void EndpointClasses_ShouldBeStaticAndInternal()
    {
        var endpointClasses = ApiAssembly.SourceTypes()
            .Where(t => !t.IsNested && (t.Name.EndsWith("Endpoints", StringComparison.Ordinal)
                                        || t.Namespace?.StartsWith("TicketFlow.Api.Endpoints", StringComparison.Ordinal) == true))
            .ToList();

        Assert.NotEmpty(endpointClasses); // guards against the rule passing vacuously after a rename
        AssertNoViolations(
            endpointClasses.Where(t => !t.IsStatic() || t.IsVisibleOutsideAssembly())
                .Select(t => $"{t.FullName} (static: {t.IsStatic()}, public: {t.IsVisibleOutsideAssembly()})"),
            "Endpoint classes (TicketFlow.Api.Endpoints / *Endpoints) are `internal static` classes of Map* extension methods.");
    }
}
