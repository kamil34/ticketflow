using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Worker.Jobs;

/// <param name="LostRaces">Reservations that changed at the same moment (xmin) - still active, to be retried.</param>
internal sealed record EventCancellationProgress(int WaitlistClosed, int Released, int Total, int LostRaces);

/// <summary>
/// Carries out a cancelled event's consequences: closes its waitlist, then releases (pending) or refunds (paid)
/// each active reservation in its own scope and transaction, so a buyer paying at that very second conflicts
/// with one reservation, not with the whole event. Used by <c>EventCancellationConsumer</c> and, for leftovers,
/// by <see cref="CancellationReconciliationService"/>. Safe to run any number of times.
/// </summary>
internal sealed class EventCancellationProcessor(IServiceScopeFactory scopeFactory, ILogger<EventCancellationProcessor> logger)
{
    public async Task<EventCancellationProgress> ProcessAsync(Guid eventId, CancellationToken cancellationToken)
    {
        // First the waitlist: no offers may be made from the seats released below.
        int waitlistClosed;
        IReadOnlyList<Guid> ids;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var closed = await scope.ServiceProvider.GetRequiredService<ICommandHandler<CloseWaitlistOfCancelledEventCommand, int>>()
                .Handle(new CloseWaitlistOfCancelledEventCommand(eventId), cancellationToken);
            waitlistClosed = closed.IsSuccess ? closed.Value : 0;

            ids = (await scope.ServiceProvider.GetRequiredService<IQueryHandler<GetActiveReservationsOfEventQuery, IReadOnlyList<Guid>>>()
                .Handle(new GetActiveReservationsOfEventQuery(eventId), cancellationToken)).Value;
        }

        var released = 0;
        var lostRaces = 0;
        foreach (var id in ids)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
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
                logger.LogError("Reservation {ReservationId} of cancelled event {EventId} not released: {Error}", id, eventId, result.Error!.Code);
            }
        }

        if (lostRaces == 0)
        {
            // Nothing left to retry: record that (re-checked in the database), so reconciliation stops looking here.
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ICommandHandler<CompleteEventCancellationCommand, bool>>()
                .Handle(new CompleteEventCancellationCommand(eventId), cancellationToken);
        }

        return new EventCancellationProgress(waitlistClosed, released, ids.Count, lostRaces);
    }
}
