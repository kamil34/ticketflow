using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Reservations;

public sealed record GetMyReservationsQuery;

public sealed record GetReservationTicketsQuery(Guid ReservationId);

internal sealed class GetMyReservationsQueryHandler(IAppDbContext db, ICurrentUser currentUser)
    : IQueryHandler<GetMyReservationsQuery, IReadOnlyList<ReservationDto>>
{
    public async Task<Result<IReadOnlyList<ReservationDto>>> Handle(GetMyReservationsQuery query, CancellationToken cancellationToken)
    {
        var rows = await db.Reservations.AsNoTracking()
            .Where(r => r.UserId == currentUser.UserId)
            .Join(db.Events, r => r.EventId, e => e.Id, (r, e) => new
            {
                Reservation = r,
                e.Title,
                e.StartsAt,
                FromWaitlist = db.WaitlistEntries.Any(w => w.OfferedReservationId == r.Id),
            })
            .OrderByDescending(x => x.Reservation.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        return rows.Select(x => x.Reservation.ToDto(x.Title, x.StartsAt, x.FromWaitlist)).ToList();
    }
}

internal sealed class GetReservationTicketsQueryHandler(IAppDbContext db, ICurrentUser currentUser, ITicketTokenService tokens)
    : IQueryHandler<GetReservationTicketsQuery, IReadOnlyList<TicketDto>>
{
    public async Task<Result<IReadOnlyList<TicketDto>>> Handle(GetReservationTicketsQuery query, CancellationToken cancellationToken)
    {
        var owned = await db.Reservations.AnyAsync(
            r => r.Id == query.ReservationId && r.UserId == currentUser.UserId, cancellationToken);
        if (!owned)
        {
            return ReservationErrors.NotFound;
        }

        // The buyer's tickets of this reservation, passed-on ones included (as history, without a QR code).
        // A ticket received by someone else belongs to them and shows on their "my tickets" page instead.
        var tickets = await db.Tickets.AsNoTracking()
            .Where(t => t.ReservationId == query.ReservationId && t.UserId == currentUser.UserId)
            .OrderBy(t => t.SeatLabel)
            .ToListAsync(cancellationToken);

        // The QR token is derived (HMAC), not stored: nothing to migrate, and a leaked key is fixed by rotating it.
        return tickets
            .Select(t => new TicketDto(
                t.Id, t.Code, t.SeatLabel, t.Price, t.IssuedAt, t.CheckedInAt,
                t.IsTransferred ? "" : tokens.CreateToken(t.Id, t.EventId),
                t.TransferredAt))
            .ToList();
    }
}
