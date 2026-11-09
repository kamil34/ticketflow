# ADR 0003: Hand-written handlers instead of MediatR

Status: accepted

MediatR is the usual pick for CQRS in .NET, but since v13 it needs a commercial license for many
companies. All I need is one handler per command or query, DI registration and validation, so I wrote
that myself.

There are two small interfaces, `ICommandHandler<TCommand, TResult>` and `IQueryHandler<TQuery, TResult>`,
registered by assembly scanning. Endpoints inject the handler they need directly. Validation is a
Minimal API endpoint filter (`ValidationFilter<T>` with FluentValidation).

Good: no reflection on the hot path, dependencies are visible, "go to definition" just works.
Bad: cross-cutting behaviors like logging or transactions would need decorators. I haven't needed them yet.
