using FluentValidation;
using TicketFlow.Application.Abstractions;
using static TicketFlow.ArchitectureTests.ArchitectureFixture;

namespace TicketFlow.ArchitectureTests;

/// <summary>
/// Conventions of the hand-written CQRS (ADR 0003). Handlers are discovered by the interfaces they implement and
/// requests by their name suffix, so new features are covered automatically.
/// </summary>
public sealed class ApplicationConventionTests
{
    private static readonly Type[] HandlerInterfaces = [typeof(ICommandHandler<,>), typeof(IQueryHandler<,>)];

    /// <summary>Every implementation of a handler interface, including open-generic decorators (e.g. CachingQueryHandler&lt;,&gt;).</summary>
    private static readonly List<(Type Handler, Type[] Interfaces)> HandlerImplementations =
    [
        .. ApplicationAssembly.SourceTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Select(t => (Handler: t, Interfaces: t.GetInterfaces().Where(IsHandlerInterface).ToArray()))
            .Where(x => x.Interfaces.Length > 0),
    ];

    /// <summary>Concrete use-case handlers. Open generics are decorators, not handlers (mirrors AddApplication's registration).</summary>
    private static readonly List<(Type Handler, Type[] Interfaces)> Handlers =
        [.. HandlerImplementations.Where(h => !h.Handler.IsGenericTypeDefinition)];

    /// <summary>Concrete *Command / *Query types; marker interfaces such as ICachedQuery are not requests.</summary>
    private static readonly List<Type> Requests =
    [
        .. ApplicationAssembly.SourceTypes().Where(t => t is { IsClass: true, IsAbstract: false }
            && (t.Name.EndsWith("Command", StringComparison.Ordinal) || t.Name.EndsWith("Query", StringComparison.Ordinal))),
    ];

    [Fact]
    public void Handlers_ShouldBeInternalAndSealed()
    {
        Assert.NotEmpty(Handlers); // guards against the rule passing vacuously after a refactoring
        AssertNoViolations(
            HandlerImplementations.Where(h => h.Handler.IsVisibleOutsideAssembly() || !h.Handler.IsSealed).Select(h => h.Handler.FullName!),
            "Command/query handlers and their decorators are an implementation detail: they must be `internal sealed` (endpoints resolve them via the interface).");
    }

    [Fact]
    public void Handlers_ShouldImplementExactlyOneHandlerInterface() =>
        AssertNoViolations(
            Handlers.Where(h => h.Interfaces.Length != 1).Select(h => $"{h.Handler.FullName} implements {h.Interfaces.Length} handler interfaces"),
            "A handler handles exactly one command or query.");

    [Fact]
    public void Handlers_ShouldBeNamedAfterTheRequestTheyHandle() =>
        AssertNoViolations(
            Handlers.Where(h => h.Interfaces.Length == 1).Select(h => (h.Handler, Request: h.Interfaces[0].GetGenericArguments()[0], Kind: KindOf(h.Interfaces[0])))
                .Where(x => !x.Request.Name.EndsWith(x.Kind, StringComparison.Ordinal) || x.Handler.Name != x.Request.Name + "Handler")
                .Select(x => $"{x.Handler.FullName} handles {x.Request.Name}; expected {x.Kind.ToLowerInvariant()} named '*{x.Kind}' and handler named '{x.Request.Name}Handler'"),
            "Handlers are named {Request}Handler, commands end with 'Command' and queries with 'Query'.");

    [Fact]
    public void Requests_ShouldBePublicSealedRecordsWithExactlyOneHandler()
    {
        Assert.NotEmpty(Requests); // guards against the rule passing vacuously after a refactoring
        AssertNoViolations(
            Requests.Select(r => (Request: r, HandlerCount: Handlers.Count(h => h.Interfaces.Any(i => i.GetGenericArguments()[0] == r))))
                .Where(x => !x.Request.IsVisibleOutsideAssembly() || !x.Request.IsSealed || !x.Request.IsRecord() || x.HandlerCount != 1)
                .Select(x => $"{x.Request.FullName} (public: {x.Request.IsVisibleOutsideAssembly()}, sealed: {x.Request.IsSealed}, record: {x.Request.IsRecord()}, handlers: {x.HandlerCount})"),
            "Every *Command / *Query is a public sealed record (immutable message) with exactly one handler.");
    }

    [Fact]
    public void Validators_ShouldBeSealedAndNamedAfterTheValidatedRequest() =>
        AssertNoViolations(
            ApplicationAssembly.SourceTypes()
                .Where(t => !t.IsAbstract && typeof(IValidator).IsAssignableFrom(t))
                .Select(t => (Validator: t, Target: ValidatedType(t)))
                .Where(x => !x.Validator.IsSealed || x.Target is null || x.Validator.Name != x.Target.Name + "Validator")
                .Select(x => $"{x.Validator.FullName} (sealed: {x.Validator.IsSealed}, validates: {x.Target?.Name ?? "?"})"),
            "Validators are sealed and named {ValidatedType}Validator.");

    private static bool IsHandlerInterface(Type type) =>
        type.IsGenericType && HandlerInterfaces.Contains(type.GetGenericTypeDefinition());

    private static string KindOf(Type handlerInterface) =>
        handlerInterface.GetGenericTypeDefinition() == typeof(ICommandHandler<,>) ? "Command" : "Query";

    private static Type? ValidatedType(Type validator)
    {
        for (var type = validator.BaseType; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AbstractValidator<>))
            {
                return type.GetGenericArguments()[0];
            }
        }

        return null;
    }
}
