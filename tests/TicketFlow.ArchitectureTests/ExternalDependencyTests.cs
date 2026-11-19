using System.Reflection;
using static TicketFlow.ArchitectureTests.ArchitectureFixture;

namespace TicketFlow.ArchitectureTests;

/// <summary>
/// Assembly-level rules about third-party dependencies. They inspect the compiled assembly references,
/// so they cannot be bypassed by e.g. a fully-qualified type name or a type that is only used in a signature.
/// </summary>
public sealed class ExternalDependencyTests
{
    [Fact]
    public void Domain_ShouldReferenceOnlyTheBaseClassLibrary() =>
        AssertReferencesOnly(DomainAssembly, BaseClassLibrary);

    [Fact]
    public void Contracts_ShouldReferenceOnlyTheBaseClassLibrary() =>
        AssertReferencesOnly(ContractsAssembly, BaseClassLibrary);

    /// <summary>
    /// Application is allowed the domain, FluentValidation, Microsoft.Extensions abstractions and - as a deliberate,
    /// documented exception (ADR 0004) - EF Core's provider-neutral core package for IAppDbContext/DbSet.
    /// Everything else (Npgsql, EF Core relational/providers, RabbitMQ, ASP.NET Core, Redis, OpenTelemetry...) is forbidden.
    /// </summary>
    [Fact]
    public void Application_ShouldReferenceOnlyDomainAndApprovedAbstractions() =>
        AssertReferencesOnly(
            ApplicationAssembly,
            name => BaseClassLibrary(name)
                    || name == "TicketFlow.Domain"
                    || name == "Microsoft.EntityFrameworkCore" // deliberate exception, see ADR 0004
                    || name.StartsWith("FluentValidation", StringComparison.Ordinal)
                    || (name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) && !name.StartsWith("Microsoft.Extensions.Hosting", StringComparison.Ordinal)));

    private static bool BaseClassLibrary(string name) =>
        name is "netstandard" or "mscorlib" or "System" || name.StartsWith("System.", StringComparison.Ordinal);

    private static void AssertReferencesOnly(Assembly assembly, Func<string, bool> isAllowed) =>
        AssertNoViolations(
            assembly.GetReferencedAssemblies().Select(r => r.Name!).Where(name => !isAllowed(name)).Order(),
            $"{assembly.GetName().Name} references assemblies outside its allowed set.");
}
