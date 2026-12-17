using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Admin;

/// <summary>One event in the admin sales overview.</summary>
/// <param name="Revenue">Value of the sold seats; 0 for a cancelled event (its paid reservations are refunded).</param>
public sealed record SalesOverviewItemDto(
    Guid EventId,
    string Title,
    string Venue,
    DateTimeOffset StartsAt,
    EventStatus Status,
    int TotalSeats,
    int SoldSeats,
    decimal Revenue,
    int CheckedIn);

public sealed record ReservationCountsDto(int Pending, int Confirmed, int Expired, int Cancelled, int Refunded);

/// <summary>Seats and revenue paid on one day.</summary>
/// <param name="Date">UTC day of the payment (confirmation).</param>
public sealed record DailySalesDto(DateOnly Date, int Seats, decimal Revenue);

/// <summary>Sales detail of one event for the admin.</summary>
/// <param name="Revenue">Confirmed reservations, i.e. paid and not refunded.</param>
/// <param name="SalesByDay">Currently confirmed seats per day they were paid, oldest first.</param>
public sealed record EventSalesDto(
    Guid EventId,
    string Title,
    string Venue,
    DateTimeOffset StartsAt,
    EventStatus Status,
    string? CancellationReason,
    int TotalSeats,
    int SoldSeats,
    int HeldSeats,
    int AvailableSeats,
    decimal Revenue,
    decimal Refunded,
    ReservationCountsDto Reservations,
    int CheckedIn,
    int WaitlistWaiting,
    IReadOnlyList<DailySalesDto> SalesByDay);

/// <summary>Admin dashboard: upcoming events, then the ones that started in the last 30 days (cancelled included).</summary>
public sealed record GetSalesOverviewQuery;

public sealed record GetEventSalesQuery(Guid EventId);

internal sealed class GetSalesOverviewQueryHandler(IAppDbContext db, TimeProvider clock)
    : IQueryHandler<GetSalesOverviewQuery, IReadOnlyList<SalesOverviewItemDto>>
{
    internal static readonly TimeSpan PastWindow = TimeSpan.FromDays(30);
    private const int MaxEvents = 200;

    public async Task<Result<IReadOnlyList<SalesOverviewItemDto>>> Handle(GetSalesOverviewQuery query, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var from = now - PastWindow;

        // One round trip, counted in SQL from the seats and tickets tables. Sold seats are exactly the seats of
        // confirmed (or, after a cancellation, refunded) reservations, so their prices add up to the revenue.
        var rows = await db.Events.AsNoTracking()
            .Where(e => e.StartsAt >= from)
            .OrderBy(e => e.StartsAt)
            .Take(MaxEvents)
            .Select(e => new
            {
                e.Id,
                e.Title,
                e.Venue,
                e.StartsAt,
                e.Status,
                Total = db.Seats.Count(s => s.EventId == e.Id),
                Sold = db.Seats.Count(s => s.EventId == e.Id && s.Status == SeatStatus.Sold),
                SoldValue = db.Seats.Where(s => s.EventId == e.Id && s.Status == SeatStatus.Sold).Sum(s => (decimal?)s.Price) ?? 0m,
                CheckedIn = db.Tickets.Count(t => t.EventId == e.Id && t.CheckedInAt != null),
            })
            .ToListAsync(cancellationToken);

        return rows
            .OrderBy(r => r.StartsAt < now) // upcoming first...
            .ThenBy(r => r.StartsAt >= now ? r.StartsAt.UtcTicks : -r.StartsAt.UtcTicks) // ...soonest first, then the most recent past
            .Select(r => new SalesOverviewItemDto(
                r.Id, r.Title, r.Venue, r.StartsAt, r.Status, r.Total, r.Sold,
                r.Status == EventStatus.Cancelled ? 0m : r.SoldValue,
                r.CheckedIn))
            .ToList();
    }
}

internal sealed class GetEventSalesQueryHandler(IAppDbContext db)
    : IQueryHandler<GetEventSalesQuery, EventSalesDto>
{
    public async Task<Result<EventSalesDto>> Handle(GetEventSalesQuery query, CancellationToken cancellationToken)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == query.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        var seats = await db.Seats.AsNoTracking()
            .Where(s => s.EventId == query.EventId)
            .GroupBy(s => s.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

        var reservationCounts = await db.Reservations.AsNoTracking()
            .Where(r => r.EventId == query.EventId)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Status, x => x.Count, cancellationToken);

        // Seat prices live in the reservation's jsonb items, so the money is added up here; one event has at most
        // a few thousand seats.
        var paid = await db.Reservations.AsNoTracking()
            .Where(r => r.EventId == query.EventId && (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Refunded))
            .ToListAsync(cancellationToken);

        var confirmed = paid.Where(r => r.Status == ReservationStatus.Confirmed).ToList();
        var salesByDay = confirmed
            .Where(r => r.ConfirmedAt is not null)
            .GroupBy(r => DateOnly.FromDateTime(r.ConfirmedAt!.Value.UtcDateTime))
            .OrderBy(g => g.Key)
            .Select(g => new DailySalesDto(g.Key, g.Sum(r => r.Items.Count), g.Sum(r => r.TotalPrice)))
            .ToList();

        var checkedIn = await db.Tickets.CountAsync(t => t.EventId == query.EventId && t.CheckedInAt != null, cancellationToken);
        var waiting = await db.WaitlistEntries.CountAsync(
            w => w.EventId == query.EventId && w.Status == WaitlistStatus.Waiting, cancellationToken);

        int SeatsIn(SeatStatus status) => seats.GetValueOrDefault(status);
        int ReservationsIn(ReservationStatus status) => reservationCounts.GetValueOrDefault(status);

        return new EventSalesDto(
            @event.Id,
            @event.Title,
            @event.Venue,
            @event.StartsAt,
            @event.Status,
            @event.CancellationReason,
            seats.Values.Sum(),
            SeatsIn(SeatStatus.Sold),
            SeatsIn(SeatStatus.Held),
            SeatsIn(SeatStatus.Available),
            confirmed.Sum(r => r.TotalPrice),
            paid.Where(r => r.Status == ReservationStatus.Refunded).Sum(r => r.TotalPrice),
            new ReservationCountsDto(
                ReservationsIn(ReservationStatus.Pending),
                ReservationsIn(ReservationStatus.Confirmed),
                ReservationsIn(ReservationStatus.Expired),
                ReservationsIn(ReservationStatus.Cancelled),
                ReservationsIn(ReservationStatus.Refunded)),
            checkedIn,
            waiting,
            salesByDay);
    }
}
