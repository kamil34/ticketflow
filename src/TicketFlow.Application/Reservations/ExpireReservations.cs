using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Reservations;

/// <summary>Finds reservations whose hold has run out. The worker expires each one in its own scope/transaction.</summary>
public sealed record GetExpiredReservationIdsQuery(int BatchSize = 100);

/// <summary>
/// Expires a single reservation. One reservation = one DbContext = one transaction, so a concurrent
/// confirm/cancel (or a second worker replica) only ever affects that one item.
/// </summary>
public sealed record ExpireReservationCommand(Guid ReservationId);

internal sealed class GetExpiredReservationIdsQueryHandler(IAppDbContext db, TimeProvider clock)
    : IQueryHandler<GetExpiredReservationIdsQuery, IReadOnlyList<Guid>>
{
    public async Task<Result<IReadOnlyList<Guid>>> Handle(GetExpiredReservationIdsQuery query, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return await db.Reservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Pending && r.ExpiresAt <= now)
            .OrderBy(r => r.ExpiresAt)
            .Select(r => r.Id)
            .Take(query.BatchSize)
            .ToListAsync(cancellationToken);
    }
}

internal sealed class ExpireReservationCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<ExpireReservationCommand, bool>
{
    public async Task<Result<bool>> Handle(ExpireReservationCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == command.ReservationId, cancellationToken);
        if (reservation is null)
        {
            return ReservationErrors.NotFound;
        }

        if (reservation.Status != ReservationStatus.Pending)
        {
            return false; // already confirmed/cancelled/expired (e.g. by another worker replica) - nothing to do
        }

        var seatIds = reservation.SeatIds;
        var seats = await db.Seats.Where(s => seatIds.Contains(s.Id)).ToListAsync(cancellationToken);

        var result = reservation.Expire(seats, clock.GetUtcNow());
        if (result.IsFailure)
        {
            return result.Error;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return ReservationErrors.ConcurrentUpdate; // the user confirmed/cancelled at the same moment - they win
        }
    }
}
