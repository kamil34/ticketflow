using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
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

/// <summary>
/// Cancellation work that should be done by now but isn't: the EventCancelled or ReservationRefunded message was
/// dead-lettered, lost too many races, or the worker was down. Only items older than <paramref name="StartedBefore"/>,
/// so the normal message-driven path gets the first go.
/// </summary>
/// <param name="Now">Refunds still waiting for their next attempt (backoff after a failure) are skipped.</param>
public sealed record GetUnfinishedCancellationsQuery(DateTimeOffset StartedBefore, DateTimeOffset Now, int MaxItems = 50);

/// <summary>Work the reconciliation job still has to finish.</summary>
/// <param name="EventIds">Cancelled events not marked as completed yet.</param>
/// <param name="UnsentRefundIds">Refunded reservations paid through the provider whose refund wasn't accepted yet and is due.</param>
public sealed record UnfinishedCancellations(IReadOnlyList<Guid> EventIds, IReadOnlyList<Guid> UnsentRefundIds);

internal sealed class GetUnfinishedCancellationsQueryHandler(IAppDbContext db)
    : IQueryHandler<GetUnfinishedCancellationsQuery, UnfinishedCancellations>
{
    public async Task<Result<UnfinishedCancellations>> Handle(GetUnfinishedCancellationsQuery query, CancellationToken cancellationToken)
    {
        // Completed cancellations drop out of this query for good, so it doesn't grow with every cancelled event.
        var eventIds = await db.Events.AsNoTracking()
            .Where(e => e.Status == EventStatus.Cancelled && e.CancellationCompletedAt == null && e.CancelledAt < query.StartedBefore)
            .OrderBy(e => e.CancelledAt)
            .Select(e => e.Id)
            .Take(query.MaxItems)
            .ToListAsync(cancellationToken);

        var refundIds = await db.Reservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Refunded && r.PaymentId != null && r.RefundIssuedAt == null
                && r.RefundedAt < query.StartedBefore
                && r.RefundAttempts < Reservation.MaxRefundAttempts
                && (r.NextRefundAttemptAt == null || r.NextRefundAttemptAt <= query.Now))
            .OrderBy(r => r.RefundedAt)
            .Select(r => r.Id)
            .Take(query.MaxItems)
            .ToListAsync(cancellationToken);

        return new UnfinishedCancellations(eventIds, refundIds);
    }
}

/// <summary>
/// Marks a cancelled event as completed when nothing is active any more (checked again here, in the database).
/// Returns true when it was marked now.
/// </summary>
public sealed record CompleteEventCancellationCommand(Guid EventId);

/// <summary>The reconciliation job's refund attempt failed: back off. Returns true when the attempts are used up.</summary>
public sealed record RecordFailedRefundCommand(Guid ReservationId);

internal sealed class CompleteEventCancellationCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<CompleteEventCancellationCommand, bool>
{
    public async Task<Result<bool>> Handle(CompleteEventCancellationCommand command, CancellationToken cancellationToken)
    {
        var @event = await db.Events.SingleOrDefaultAsync(e => e.Id == command.EventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        // Final once true: a cancelled event can't get new reservations or waitlist entries.
        var stillActive =
            await db.Reservations.AnyAsync(r => r.EventId == command.EventId
                && (r.Status == ReservationStatus.Pending || r.Status == ReservationStatus.Confirmed), cancellationToken)
            || await db.WaitlistEntries.AnyAsync(w => w.EventId == command.EventId
                && (w.Status == WaitlistStatus.Waiting || w.Status == WaitlistStatus.Offered), cancellationToken);
        if (stillActive)
        {
            return false;
        }

        var marked = @event.MarkCancellationCompleted(clock.GetUtcNow());
        if (marked.IsFailure || !marked.Value)
        {
            return marked;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false; // another replica marked it at the same moment
        }
    }
}

internal sealed class RecordFailedRefundCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<RecordFailedRefundCommand, bool>
{
    public async Task<Result<bool>> Handle(RecordFailedRefundCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == command.ReservationId, cancellationToken);
        if (reservation is null)
        {
            return ReservationErrors.NotFound;
        }

        var exhausted = reservation.ScheduleRefundRetry(clock.GetUtcNow());
        if (exhausted.IsFailure)
        {
            return exhausted;
        }

        await db.SaveChangesAsync(cancellationToken);
        return exhausted.Value;
    }
}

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

internal sealed class RefundPaymentCommandHandler(IAppDbContext db, IPaymentGateway gateway, TimeProvider clock)
    : ICommandHandler<RefundPaymentCommand, bool>
{
    public async Task<Result<bool>> Handle(RefundPaymentCommand command, CancellationToken cancellationToken)
    {
        var reservation = await db.Reservations.SingleOrDefaultAsync(r => r.Id == command.ReservationId, cancellationToken);
        if (reservation is null)
        {
            return ReservationErrors.NotFound;
        }

        if (reservation.Status != ReservationStatus.Refunded || reservation.PaymentId is null || reservation.RefundIssuedAt is not null)
        {
            return false; // simulated payment (nothing to give back), or already sent
        }

        // Same key as a refund from the webhook path, so one checkout can never be refunded twice. If saving the
        // marker below fails, the next attempt sends the same request again - Stripe answers with the same refund.
        await gateway.RefundAsync(reservation.PaymentId, $"refund-{reservation.CheckoutSessionId ?? reservation.Id.ToString()}", cancellationToken);

        reservation.MarkRefundIssued(clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A parallel attempt recorded it first. Forget the stale change: in RefundPaymentConsumer this context
            // also saves the inbox row next, and must not repeat the failed UPDATE.
            db.ChangeTracker.Clear();
            return false;
        }

        return true;
    }
}

internal sealed class SendRefundEmailCommandHandler(IAppDbContext db, IEmailSender emailSender, EmailTime time)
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
            <p>We're sorry - <b>{WebUtility.HtmlEncode(data.Title)}</b> ({time.Format(data.StartsAt)}) has been cancelled
            by the organiser: {WebUtility.HtmlEncode(data.CancellationReason ?? "")}</p>
            <p>Your tickets for seats {WebUtility.HtmlEncode(seats)} are no longer valid, and the full amount of
            <b>{data.Reservation.TotalPrice:0.00} PLN</b> is being refunded to your original payment method.</p>
            """);

        await emailSender.SendAsync(data.Email, $"Cancelled: {data.Title} - you will get your money back", body, cancellationToken);

        // Tickets of this reservation that were passed on: their holders paid nothing to us, but must not show up.
        var holders = await db.Tickets.AsNoTracking()
            .Where(t => t.ReservationId == command.ReservationId && t.TransferredAt == null && t.UserId != data.Reservation.UserId)
            .Join(db.Users, t => t.UserId, u => u.Id, (t, u) => new { u.Email, u.DisplayName })
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var holder in holders)
        {
            var notice = string.Create(CultureInfo.InvariantCulture, $"""
                <p>Hi {WebUtility.HtmlEncode(holder.DisplayName)},</p>
                <p><b>{WebUtility.HtmlEncode(data.Title)}</b> ({time.Format(data.StartsAt)}) has been cancelled by the
                organiser, so the ticket passed on to you is no longer valid. The person who bought it gets the refund.</p>
                """);
            await emailSender.SendAsync(holder.Email, $"Cancelled: {data.Title}", notice, cancellationToken);
        }

        return true;
    }
}
