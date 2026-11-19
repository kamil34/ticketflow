# ADR 0004: Enforcing the architecture with tests

Status: accepted

## Why
The layering (Domain <- Application <- Infrastructure <- Api/Worker, with Contracts as a shared leaf)
and the conventions from ADR 0001 and 0003 were only held up by code review. When several features are
in flight, it's easy for a stray `using`, a public handler or an integration event without a routing
key to slip through, and nobody notices until runtime, if ever.

## What I did
`tests/TicketFlow.ArchitectureTests` runs in CI next to the unit tests. It uses
[ArchUnitNET](https://github.com/TNG/ArchUnitNET) (maintained, has an xunit.v3 integration) for
type-level dependency rules, and plain reflection where I need open generics, records or a lookup in
`MessageTopology`. Rules go by convention (assembly, namespace, base type, name suffix) and never list
types by name, so new features are covered without touching the tests.

What it checks:

- Layers: Domain and Contracts depend on no other layer. Application doesn't depend on Contracts,
  Infrastructure, Api or Worker. Infrastructure doesn't depend on Api or Worker. Api and Worker don't
  depend on each other.
- Packages: Domain and Contracts reference only the BCL. Application references the BCL, Domain,
  FluentValidation, `Microsoft.Extensions.*` abstractions (not Hosting) and `Microsoft.EntityFrameworkCore`.
- CQRS: handlers and decorators are `internal sealed`. A concrete handler implements exactly one
  `ICommandHandler<,>` or `IQueryHandler<,>` and is named `{Request}Handler` (open-generic decorators like
  `CachingQueryHandler<,>` are exempt from the naming rule). Every `*Command` / `*Query` is a public sealed
  record with exactly one handler. Validators are sealed and named `{Request}Validator`.
- Domain: entities have no public setters or constructors (factory methods only). Domain events are sealed
  records named `*DomainEvent`. `*Errors` classes are static.
- Contracts: integration events are public sealed records with a version suffix (`V1`, `V2`...). Each has a
  unique routing key in `MessageTopology` that ends in the same version (`.v1`) and maps back to the type.
- Api: endpoint classes (`TicketFlow.Api.Endpoints`, `*Endpoints`) are `internal static`.

## The one exception: Application references EF Core
`IAppDbContext` exposes `DbSet<T>` and handlers use LINQ and `SaveChangesAsync` directly. The DbContext
is already a unit of work and a repository, and wrapping it in generic repositories would only hide LINQ.
The exception is narrow and written into the test: only the provider-neutral core package is allowed.
`Microsoft.EntityFrameworkCore.Relational`, Npgsql and other providers stay forbidden, and provider
errors are translated in Infrastructure (for example `UniqueConstraintViolationException`).

## Consequences
- A violation fails the build and lists the offending types and why the rule exists.
- Changing a rule means changing the tests (and this ADR) in a reviewed PR, not by accident.
- The reflection-based rules assert they actually found something to check, so a rename can't make
  them pass with nothing to look at.
