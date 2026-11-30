using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Application.Common;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Application.Waitlist;

/// <summary>
/// Offers the event's Available seats to the waitlist (FIFO, see <see cref="WaitlistOfferPlanner"/>).
/// Triggered by ReservationExpired / ReservationCancelled. Returns the number of offers made.
/// </summary>
public sealed record MakeWaitlistOffersCommand(Guid EventId);

/// <summary>
/// Mirrors the final state of a reservation (Confirmed / Expired / Cancelled) onto the waitlist entry that
/// offered it. No-op for reservations that did not come from the waitlist. Returns true when the entry changed.
/// </summary>
public sealed record ResolveWaitlistOfferCommand(Guid ReservationId);

/// <summary>Triggered by WaitlistOfferMade: tells the user that seats are held for them.</summary>
public sealed record SendWaitlistOfferEmailCommand(Guid ReservationId);

internal sealed class MakeWaitlistOffersCommandHandler(
    IAppDbContext db,
    TimeProvider clock,
    IOptions<WaitlistOptions> options,
    ILogger<MakeWaitlistOffersCommandHandler> logger) : ICommandHandler<MakeWaitlistOffersCommand, int>
{
    internal const int MaxAttempts = 5;

    /// <summary>
    /// Optimistic concurrency with retry. Every offer updates the seats (xmin) and the entry (xmin) it uses, so if
    /// another worker replica, a buying user or a leaving user touched any of them since we read them, SaveChanges
    /// fails as a whole and nothing is offered twice. We then re-read the fresh state and plan again.
    /// After <see cref="MaxAttempts"/> lost races the exception propagates and the message consumer retries later.
    /// </summary>
    public async Task<Result<int>> Handle(MakeWaitlistOffersCommand command, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await TryMakeOffersAsync(command.EventId, cancellationToken);
            }
            catch (Exception ex) when ((ex is DbUpdateConcurrencyException or UniqueConstraintViolationException) && attempt < MaxAttempts)
            {
                db.ChangeTracker.Clear(); // drop the failed attempt (incl. its outbox rows) - next attempt starts from fresh data
                logger.LogInformation("Waitlist offers for event {EventId} lost a race (attempt {Attempt}), retrying", command.EventId, attempt);
            }
        }
    }

    private async Task<Result<int>> TryMakeOffersAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var @event = await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == eventId, cancellationToken);
        if (@event is null)
        {
            return EventErrors.NotFound;
        }

        var now = clock.GetUtcNow();
        if (@event.HasStarted(now) || @event.IsCancelled)
        {
            return 0;
        }

        // Users who already hold a pending reservation for this event are skipped (they keep their place):
        // the one-pending-reservation-per-user index would reject a second one anyway.
        var waiting = await db.WaitlistEntries
            .Where(w => w.EventId == eventId && w.Status == WaitlistStatus.Waiting)
            .Where(w => !db.Reservations.Any(r =>
                r.UserId == w.UserId && r.EventId == w.EventId && r.Status == ReservationStatus.Pending))
            .OrderBy(w => w.JoinedAt).ThenBy(w => w.Id)
            .Take(options.Value.MaxEntriesPerRun)
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0)
        {
            return 0;
        }

        var seats = await db.Seats
            .Where(s => s.EventId == eventId && s.Status == SeatStatus.Available)
            .ToListAsync(cancellationToken);

        var plans = WaitlistOfferPlanner.Plan(waiting, seats);
        foreach (var plan in plans)
        {
            var offer = plan.Entry.MakeOffer(@event, plan.Seats, now, options.Value.OfferHoldDuration);
            if (offer.IsFailure)
            {
                return offer.Error; // cannot happen with seats that were just read as Available - a bug, not a race
            }

            db.Reservations.Add(offer.Value);
        }

        if (plans.Count > 0)
        {
            // One transaction for all offers: either every planned offer is made or none (and we retry).
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Made {Count} waitlist offers for event {EventId}", plans.Count, eventId);
        }

        return plans.Count;
    }
}

internal sealed class ResolveWaitlistOfferCommandHandler(IAppDbContext db, TimeProvider clock)
    : ICommandHandler<ResolveWaitlistOfferCommand, bool>
{
    public async Task<Result<bool>> Handle(ResolveWaitlistOfferCommand command, CancellationToken cancellationToken)
    {
        var entry = await db.WaitlistEntries.SingleOrDefaultAsync(w => w.OfferedReservationId == command.ReservationId, cancellationToken);
        if (entry is null)
        {
            return false; // a regular reservation, not a waitlist offer
        }

        // The reservation row is the source of truth, not the message: redelivered or reordered messages are harmless.
        var status = await db.Reservations
            .Where(r => r.Id == command.ReservationId)
            .Select(r => r.Status)
            .SingleAsync(cancellationToken);

        var resolved = entry.ResolveOffer(command.ReservationId, status, clock.GetUtcNow());
        if (resolved.IsFailure || !resolved.Value)
        {
            return resolved;
        }

        await db.SaveChangesAsync(cancellationToken); // xmin: a concurrent duplicate fails here and is retried as a no-op
        return true;
    }
}

internal sealed class SendWaitlistOfferEmailCommandHandler(IAppDbContext db, IEmailSender emailSender)
    : ICommandHandler<SendWaitlistOfferEmailCommand, bool>
{
    public async Task<Result<bool>> Handle(SendWaitlistOfferEmailCommand command, CancellationToken cancellationToken)
    {
        var data = await db.Reservations.AsNoTracking()
            .Where(r => r.Id == command.ReservationId)
            .Join(db.Users, r => r.UserId, u => u.Id, (r, u) => new { Reservation = r, u.Email, u.DisplayName })
            .Join(db.Events, x => x.Reservation.EventId, e => e.Id, (x, e) => new { x.Reservation, x.Email, x.DisplayName, e.Title, e.Venue, e.StartsAt })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return ReservationErrors.NotFound;
        }

        if (data.Reservation.Status != ReservationStatus.Pending)
        {
            return false; // the message arrived late - the offer was already paid, cancelled or expired
        }

        var seats = string.Join(", ", data.Reservation.Items.Select(i => i.SeatLabel));
        var body = string.Create(CultureInfo.InvariantCulture, $"""
            <p>Hi {WebUtility.HtmlEncode(data.DisplayName)},</p>
            <p>Good news - seats freed up for <b>{WebUtility.HtmlEncode(data.Title)}</b>
            ({WebUtility.HtmlEncode(data.Venue)}, {data.StartsAt:yyyy-MM-dd HH:mm} UTC) and we are holding them for you:
            <b>{WebUtility.HtmlEncode(seats)}</b>.</p>
            <p>The offer is valid until <b>{data.Reservation.ExpiresAt:yyyy-MM-dd HH:mm} UTC</b>. Open "My reservations" to pay
            or decline - after that the seats go to the next person in line.</p>
            """);

        await emailSender.SendAsync(data.Email, $"Seats are waiting for you: {data.Title}", body, cancellationToken);
        return true;
    }
}
