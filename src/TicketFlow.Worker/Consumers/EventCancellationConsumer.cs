using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Contracts;
using TicketFlow.Domain.Reservations;
using TicketFlow.Infrastructure.Messaging;

namespace TicketFlow.Worker.Consumers;

/// <summary>
/// EventCancelled -> close the waitlist, cancel pending reservations and refund paid ones.
/// Each reservation is handled in its own scope and transaction: a user paying or cancelling at the same moment
/// conflicts with one reservation, not with the whole event. No inbox: the work is defined by what is still active
/// in the database, so a redelivered message just finds less to do. If anything lost a race, the message is
/// retried (base class backoff) until everything is released.
/// </summary>
internal sealed class EventCancellationConsumer(
    RabbitMqConnection connection,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger<EventCancellationConsumer> logger) : RabbitMqConsumer(connection, scopeFactory, clock, logger)
{
    protected override string QueueName => RabbitMqTopology.EventCancellationQueue;

    protected override bool UseInbox => false;

    protected override async Task HandleAsync(IntegrationEvent message, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (message is not EventCancelledV1 cancelled)
        {
            return;
        }

        // First the waitlist: no offers may be made from seats released below.
        var waitlist = await services.GetRequiredService<ICommandHandler<CloseWaitlistOfCancelledEventCommand, int>>()
            .Handle(new CloseWaitlistOfCancelledEventCommand(cancelled.EventId), cancellationToken);
        if (waitlist.IsFailure)
        {
            throw new PoisonMessageException($"Closing the waitlist failed: {waitlist.Error!.Code}");
        }

        var ids = (await services.GetRequiredService<IQueryHandler<GetActiveReservationsOfEventQuery, IReadOnlyList<Guid>>>()
            .Handle(new GetActiveReservationsOfEventQuery(cancelled.EventId), cancellationToken)).Value;

        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var released = 0;
        var lostRaces = 0;
        foreach (var id in ids)
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<ICommandHandler<ReleaseReservationOfCancelledEventCommand, bool>>()
                .Handle(new ReleaseReservationOfCancelledEventCommand(id), cancellationToken);

            if (result.IsSuccess)
            {
                released += result.Value ? 1 : 0;
            }
            else if (result.Error == ReservationErrors.ConcurrentUpdate)
            {
                lostRaces++;
            }
            else
            {
                logger.LogError("Reservation {ReservationId} of cancelled event {EventId} not released: {Error}", id, cancelled.EventId, result.Error!.Code);
            }
        }

        logger.LogInformation("Event {EventId} cancelled: {Waitlist} waitlist entries closed, {Released} of {Total} reservations released",
            cancelled.EventId, waitlist.Value, released, ids.Count);

        if (lostRaces > 0)
        {
            throw new InvalidOperationException($"{lostRaces} reservations changed concurrently - retrying them");
        }
    }
}
