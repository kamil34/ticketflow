using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Waitlist;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>WaitlistOfferMade -> "seats are waiting for you" e-mail. Own queue, so an SMTP outage never delays offers.</summary>
internal sealed class WaitlistOfferEmailConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<WaitlistOfferEmailConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.WaitlistEmailQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not WaitlistOfferMadeV1 offer)
        {
            return;
        }

        var handler = services.GetRequiredService<ICommandHandler<SendWaitlistOfferEmailCommand, bool>>();
        var result = await handler.Handle(new SendWaitlistOfferEmailCommand(offer.ReservationId), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Sending waitlist offer e-mail failed: {result.Error.Code}");
        }
    }
}
