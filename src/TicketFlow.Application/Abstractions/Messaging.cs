using TicketFlow.Domain.Abstractions;

namespace TicketFlow.Application.Abstractions;

/// <summary>Command: changes state. Query: reads state. Both are plain records handled by one handler each.</summary>
public interface ICommandHandler<in TCommand, TResponse>
{
    Task<Result<TResponse>> Handle(TCommand command, CancellationToken cancellationToken);
}

public interface IQueryHandler<in TQuery, TResponse>
{
    Task<Result<TResponse>> Handle(TQuery query, CancellationToken cancellationToken);
}
