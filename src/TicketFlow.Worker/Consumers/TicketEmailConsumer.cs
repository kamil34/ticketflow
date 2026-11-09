using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Tickets;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>TicketsIssued -> send confirmation e-mail. Separate queue, so an SMTP outage never blocks ticket issuing.</summary>
internal sealed class TicketEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<TicketEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.TicketEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not TicketsIssuedV1 issued)
        {
            return;
        }

        var handler = services.GetRequiredService<ICommandHandler<SendTicketsEmailCommand, bool>>();
        var result = await handler.Handle(new SendTicketsEmailCommand(issued.ReservationId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Sending ticket e-mail failed: {result.Error.Code}");
        }
    }
}
