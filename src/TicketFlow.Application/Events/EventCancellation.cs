using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Events;

// The consequences of EventCancelled, carried out by the worker. Every step reads the current state and only acts
// on what is still active, so a redelivered message or a second run simply finds less to do.

/// <summary>Pending and confirmed reservations of a cancelled event - the ones that still need releasing / refunding.</summary>
public sealed record GetActiveReservationsOfEventQuery(Guid EventId);

/// <summary>Pending: cancelled (seats released, checkout closed). Confirmed: refunded. Anything else: left alone.</summary>
public sealed record ReleaseReservationOfCancelledEventCommand(Guid ReservationId);

/// <summary>Closes every waiting / offered waitlist entry of a cancelled event. Returns how many were closed.</summary>
public sealed record CloseWaitlistOfCancelledEventCommand(Guid EventId);

/// <summary>ReservationRefunded: give the money back through the payment provider (no-op for simulated payments).</summary>
public sealed record RefundPaymentCommand(Guid ReservationId);

/// <summary>ReservationRefunded: tell the customer the event is off and the money is on its way back.</summary>
public sealed record SendRefundEmailCommand(Guid ReservationId);

internal sealed class GetActiveReservationsOfEventQueryHandler(IAppDbContext db)
    : IQueryHandler<GetActiveReservationsOfEventQuery, IReadOnlyList<Guid>>
{
    public async Task<Result<IReadOnlyList<Guid>>> Handle(GetActiveReservationsOfEventQuery query, CancellationToken cancellationToken) =>
        await db.Reservations.AsNoTracking()
            .Where(r => r.EventId == query.EventId
                && (r.Status == ReservationStatus.Pending || r.Status == ReservationStatus.Confirmed)
                && db.Events.Any(e => e.Id == r.EventId && e.Status == EventStatus.Cancelled))
            .OrderBy(r => r.CreatedAt)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
}

internal sealed class ReleaseReservationOfCancelledEventCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<ReleaseReservationOfCancelledEventCommand, bool>
{
    public async Task<Result<bool>> Handle(ReleaseReservationOfCancelledEventCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == command.ReservationId, cancellationToken);
        if (reservation is null)
        {
            return ReservationErrors.NotFound;
        }

        var eventCancelled = await db.Events.AnyAsync(e => e.Id == reservation.EventId && e.Status == EventStatus.Cancelled, cancellationToken);
        if (!eventCancelled)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        Result changed;
        switch (reservation.Status)
        {
            case ReservationStatus.Pending:
                var seatIds = reservation.SeatIds;
                var seats = await db.Seats.Where(s => seatIds.Contains(s.Id)).ToListAsync(cancellationToken);
                changed = reservation.Cancel(seats, now);
                break;
            case ReservationStatus.Confirmed:
                changed = reservation.Refund(now);
                break;
            default:
                return false; // already expired, cancelled or refunded
        }

        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // The user paid / cancelled at this very moment. The caller retries and sees the new state.
            return ReservationErrors.ConcurrentUpdate;
        }
    }
}

internal sealed class CloseWaitlistOfCancelledEventCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<CloseWaitlistOfCancelledEventCommand, int>
{
    public async Task<Result<int>> Handle(CloseWaitlistOfCancelledEventCommand command, CancellationToken cancellationToken)
    {
        var entries = await db.WaitlistEntries
            .Where(w => w.EventId == command.EventId && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered))
            .ToListAsync(cancellationToken);

        var now = clock.GetUtcNow();
        foreach (var entry in entries)
        {
            entry.CloseBecauseEventCancelled(now);
        }

        // A concurrent change (an offer resolved this second) throws; the consumer retries with fresh entries.
        await db.SaveChangesAsync(cancellationToken);
        return entries.Count;
    }
}

internal sealed class RefundPaymentCommandHandler(IAppDbContext db, IPaymentGateway gateway)
    : ICommandHandler<RefundPaymentCommand, bool>
{
    public async Task<Result<bool>> Handle(RefundPaymentCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.AsNoTracking()
            .Where(r => r.Id == command.ReservationId)
            .Select(r => new { r.Status, r.PaymentId, r.CheckoutSessionId })
            .SingleOrDefaultAsync(cancellationToken);
        if (reservation is null)
        {
            return ReservationErrors.NotFound;
        }

        if (reservation.Status != ReservationStatus.Refunded || reservation.PaymentId is null)
        {
            return false; // simulated payment: nothing to give back
        }

        // Same key as a refund from the webhook path, so one checkout can never be refunded twice.
        await gateway.RefundAsync(reservation.PaymentId, $"refund-{reservation.CheckoutSessionId ?? command.ReservationId.ToString()}", cancellationToken);
        return true;
    }
}

internal sealed class SendRefundEmailCommandHandler(IAppDbContext db, IEmailSender emailSender)
    : ICommandHandler<SendRefundEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendRefundEmailCommand command, CancellationToken cancellationToken)
    {
        var data = await db.Reservations.AsNoTracking()
            .Where(r => r.Id == command.ReservationId)
            .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { Reservation = r, u.Email, u.DisplayName })
            .Join(db.Events, x => x.Reservation.EventId, e => e.Id, (x, e) => new { x.Reservation, x.Email, x.DisplayName, e.Title, e.StartsAt, e.CancellationReason })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return ReservationErrors.NotFound;
        }

        if (data.Reservation.Status != ReservationStatus.Refunded)
        {
            return false;
        }

        var seats = string.Join(", ", data.Reservation.Items.Select(i => i.SeatLabel));
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(data.DisplayName)},</p>
            <p>We're sorry - <b>{WebUtility.HtmlEncode(data.Title)}</b> ({data.StartsAt:yyyy-MM-dd HH:mm} UTC) has been cancelled
            by the organiser: {WebUtility.HtmlEncode(data.CancellationReason ?? "")}</p>
            <p>Your tickets for seats {WebUtility.HtmlEncode(seats)} are no longer valid, and the full amount of
            <b>{data.Reservation.TotalPrice:0.00} PLN</b> is being refunded to your original payment method.</p>
            """);

        await emailSender.SendAsync(data.Email, $"Cancelled: {data.Title} - you will get your money back", body, cancellationToken);
        return true;
    }
}
