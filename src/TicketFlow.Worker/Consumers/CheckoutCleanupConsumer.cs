using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Payments;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>
/// ReservationExpired / ReservationCancelled -> close the reservation's Stripe checkout, so the user can't pay for
/// seats that were released. A payment that still slips through is refunded by the webhook handler.
/// No-op for reservations without a checkout (and with the simulated payment provider).
/// </summary>
internal sealed class CheckoutCleanupConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<CheckoutCleanupConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.CheckoutCleanupQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        Guid? reservationId = message switch
        {
            ReservationExpiredV1 e => e.ReservationId,
            ReservationCancelledV1 e => e.ReservationId,
            _ => null,
        };

        if (reservationId is not { } id)
        {
            return;
        }

        var handler = services.GetRequiredService<ICommandHandler<CloseCheckoutCommand, bool>>();
        var result = await handler.Handle(new CloseCheckoutCommand(id), cancellationToken);
        if (result.IsFailure)
        {
            throw new PoisonMessageException($"Closing the checkout failed: {result.Error!.Code}");
        }
    }
}
