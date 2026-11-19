using System.Text.RegularExpressions;
using TicketFlow.Contracts;
using static TicketFlow.ArchitectureTests.ArchitectureFixture;

namespace TicketFlow.ArchitectureTests;

/// <summary>Integration events are public, versioned contracts published to RabbitMQ.</summary>
public sealed partial class ContractsConventionTests
{
    private static readonly List<Type> IntegrationEvents =
        [.. ContractsAssembly.SourceTypes().Where(t => !t.IsAbstract && typeof(IntegrationEvent).IsAssignableFrom(t))];

    [Fact]
    public void IntegrationEvents_ShouldExist() =>
        Assert.NotEmpty(IntegrationEvents); // guards the other rules against passing vacuously

    [Fact]
    public void IntegrationEvents_ShouldBePublicSealedRecordsWithVersionSuffix() =>
        AssertNoViolations(
            IntegrationEvents.Where(t => !t.IsPublic || !t.IsSealed || !t.IsRecord() || !VersionSuffix().IsMatch(t.Name))
                .Select(t => $"{t.FullName} (public: {t.IsPublic}, sealed: {t.IsSealed}, record: {t.IsRecord()})"),
            "Integration events are public sealed records named with a version suffix (e.g. ReservationCreatedV1); a breaking change means a new V2 type.");

    [Fact]
    public void IntegrationEvents_ShouldHaveAMatchingVersionedRoutingKey() =>
        AssertNoViolations(
            IntegrationEvents.Select(CheckRoutingKey).OfType<string>(),
            "Every integration event needs a routing key in MessageTopology ending with its version (e.g. '.v1') that maps back to the same type.");

    [Fact]
    public void RoutingKeys_ShouldBeUnique() =>
        AssertNoViolations(
            IntegrationEvents.Where(t => TryGetRoutingKey(t) is not null)
                .GroupBy(t => TryGetRoutingKey(t)!)
                .Where(g => g.Count() > 1)
                .Select(g => $"'{g.Key}' is used by {string.Join(", ", g.Select(t => t.Name))}"),
            "Each routing key identifies exactly one message type.");

    private static string? CheckRoutingKey(Type eventType)
    {
        var key = TryGetRoutingKey(eventType);
        if (key is null)
        {
            return $"{eventType.Name} has no routing key";
        }

        var version = VersionSuffix().Match(eventType.Name).Value.ToLowerInvariant();
        if (version.Length == 0 || !key.EndsWith("." + version, StringComparison.Ordinal))
        {
            return $"{eventType.Name} -> '{key}' does not end with '.{version}'";
        }

        return MessageTopology.TypeFor(key) == eventType ? null : $"'{key}' does not map back to {eventType.Name}";
    }

    private static string? TryGetRoutingKey(Type eventType)
    {
        try
        {
            return MessageTopology.RoutingKeyFor(eventType);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    [GeneratedRegex("V[0-9]+$")]
    private static partial Regex VersionSuffix();
}
