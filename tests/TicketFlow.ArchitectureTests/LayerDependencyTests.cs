using ArchUnitNET.xUnitV3;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using static TicketFlow.ArchitectureTests.ArchitectureFixture;

namespace TicketFlow.ArchitectureTests;

/// <summary>
/// Type-level dependency rules between the TicketFlow layers (the dependency rule of Clean Architecture):
/// Domain &lt;- Application &lt;- Infrastructure &lt;- {Api, Worker}; Contracts is a leaf used by Infrastructure and the hosts.
/// </summary>
public sealed class LayerDependencyTests
{
    [Fact]
    public void Domain_ShouldNotDependOnAnyOtherLayer() =>
        Types().That().ResideInAssembly(DomainAssembly)
            .Should().NotDependOnAny(Types().That().ResideInAssembly(ApplicationAssembly, ContractsAssembly, InfrastructureAssembly, ApiAssembly, WorkerAssembly))
            .Because("the domain model is the innermost layer and must stay independent of everything else")
            .Check(Architecture);

    [Fact]
    public void Contracts_ShouldNotDependOnAnyOtherLayer() =>
        Types().That().ResideInAssembly(ContractsAssembly)
            .Should().NotDependOnAny(Types().That().ResideInAssembly(DomainAssembly, ApplicationAssembly, InfrastructureAssembly, ApiAssembly, WorkerAssembly))
            .Because("integration events are public, versioned contracts and must not leak internal domain types")
            .Check(Architecture);

    [Fact]
    public void Application_ShouldNotDependOnOuterLayers() =>
        Types().That().ResideInAssembly(ApplicationAssembly)
            .Should().NotDependOnAny(Types().That().ResideInAssembly(ContractsAssembly, InfrastructureAssembly, ApiAssembly, WorkerAssembly))
            .Because("use cases depend only on the domain and on abstractions that outer layers implement")
            .Check(Architecture);

    [Fact]
    public void Infrastructure_ShouldNotDependOnHosts() =>
        Types().That().ResideInAssembly(InfrastructureAssembly)
            .Should().NotDependOnAny(Types().That().ResideInAssembly(ApiAssembly, WorkerAssembly))
            .Because("infrastructure is shared by the API and the Worker and must not know which host runs it")
            .Check(Architecture);

    [Fact]
    public void Api_ShouldNotDependOnWorker() =>
        Types().That().ResideInAssembly(ApiAssembly)
            .Should().NotDependOnAny(Types().That().ResideInAssembly(WorkerAssembly))
            .Because("hosts are deployed independently and talk to each other only through RabbitMQ and the database")
            .Check(Architecture);

    [Fact]
    public void Worker_ShouldNotDependOnApi() =>
        Types().That().ResideInAssembly(WorkerAssembly)
            .Should().NotDependOnAny(Types().That().ResideInAssembly(ApiAssembly))
            .Because("hosts are deployed independently and talk to each other only through RabbitMQ and the database")
            .Check(Architecture);
}
