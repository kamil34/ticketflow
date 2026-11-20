using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Waitlist;
using TicketFlow.Contracts;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>
/// Drives the waitlist from reservation lifecycle events:
/// <list type="bullet">
/// <item>Expired / Cancelled: if the reservation was a waitlist offer, close its entry (Expired / Left); then offer
/// the event's free seats to the next people in line.</item>
/// <item>Confirmed: if the reservation was a waitlist offer, mark its entry Fulfilled.</item>
/// </list>
/// Both steps run in the inbox transaction of the base class, and both handlers read state from the database
/// (not from the message), so redelivery and reordering are harmless.
/// </summary>
internal sealed class WaitlistOfferConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<WaitlistOfferConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.WaitlistOffersQueue;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        var (reservationId, releasedEventId) = message switch
        {
            ReservationExpiredV1 e => (e.ReservationId, (Guid?)e.EventId),
            ReservationCancelledV1 e => (e.ReservationId, e.EventId),
            ReservationConfirmedV1 e => (e.ReservationId, null),
            _ => (Guid.Empty, null),
        };

        if (reservationId == Guid.Empty)
        {
            return;
        }

        var resolve = services.GetRequiredService<ICommandHandler<ResolveWaitlistOfferCommand, bool>>();
        var resolved = await resolve.Handle(new ResolveWaitlistOfferCommand(reservationId), cancellationToken);
        if (resolved.IsFailure)
        {
            throw new PoisonMessageException($"Resolving waitlist offer failed: {resolved.Error.Code}");
        }

        if (releasedEventId is not { } eventId)
        {
            return;
        }

        var offers = services.GetRequiredService<ICommandHandler<MakeWaitlistOffersCommand, int>>();
        var made = await offers.Handle(new MakeWaitlistOffersCommand(eventId), cancellationToken);
        if (made.IsFailure)
        {
            throw new PoisonMessageException($"Making waitlist offers failed: {made.Error.Code}");
        }
    }
}
