using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>ReservationConfirmed -> issue tickets (which in turn publishes TicketsIssued via the outbox).</summary>
internal sealed class TicketIssuanceConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<TicketIssuanceConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.TicketIssuanceQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not ReservationConfirmedV1 confirmed)
        {
            return;
        }

        var handler = services.GetRequiredService<ICommandHandler<IssueTicketsCommand, int>>();
        var result = await handler.Handle(new IssueTicketsCommand(confirmed.ReservationId), cancellationToken);

        if (result.IsFailure)
        {
            // A business failure will not fix itself on retry -> dead-letter immediately for inspection.
            throw new PoisonMessageException($"Ticket issuing failed: {result.Error.Code}");
        }

        logger.LogInformation("Issued {Count} tickets for reservation {ReservationId}", result.Value, confirmed.ReservationId);
    }
}
