using System.Reflection;
using System.Runtime.CompilerServices;

namespace TicketFlow.ArchitectureTests;

/// <summary>
/// Loads every production assembly once. Assemblies are resolved by name (not via marker types) so the
/// rules keep working as features add, rename or remove types.
/// </summary>
internal static class ArchitectureFixture
{
    public static readonly Assembly DomainAssembly = Assembly.Load("TicketFlow.Domain");
    public static readonly Assembly ApplicationAssembly = Assembly.Load("TicketFlow.Application");
    public static readonly Assembly ContractsAssembly = Assembly.Load("TicketFlow.Contracts");
    public static readonly Assembly InfrastructureAssembly = Assembly.Load("TicketFlow.Infrastructure");
    public static readonly Assembly ApiAssembly = Assembly.Load("TicketFlow.Api");
    public static readonly Assembly WorkerAssembly = Assembly.Load("TicketFlow.Worker");

    public static readonly ArchUnitNET.Domain.Architecture Architecture = new ArchUnitNET.Loader.ArchLoader()
        .LoadAssemblies(DomainAssembly, ApplicationAssembly, ContractsAssembly, InfrastructureAssembly, ApiAssembly, WorkerAssembly)
        .Build();

    /// <summary>Types written by hand: skips compiler-generated closures, state machines, record helpers etc.</summary>
    public static IEnumerable<Type> SourceTypes(this Assembly assembly) =>
        assembly.GetTypes().Where(t =>
            !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) &&
            !t.Name.Contains('<', StringComparison.Ordinal));

    public static bool IsRecord(this Type type) => type.GetMethod("<Clone>$") is not null;

    public static bool IsStatic(this Type type) => type is { IsAbstract: true, IsSealed: true };

    public static bool IsVisibleOutsideAssembly(this Type type) => type.IsPublic || type.IsNestedPublic;

    /// <summary>Fails with every violation listed, so one run shows the full picture instead of the first offender.</summary>
    public static void AssertNoViolations(IEnumerable<string> violations, string rule)
    {
        var list = violations.ToList();
        var separator = Environment.NewLine + "  - ";
        Assert.True(list.Count == 0, $"{rule}{Environment.NewLine}Violations:{separator}{string.Join(separator, list)}");
    }
}
