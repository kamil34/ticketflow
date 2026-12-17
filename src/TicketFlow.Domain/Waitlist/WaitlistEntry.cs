using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Domain.Waitlist;

/// <summary>
/// A user's place in the queue for a sold-out event.
/// Lifecycle: Waiting -> Offered -> Fulfilled | Expired | Left, or Waiting -> Left.
/// An offer is a normal pending <see cref="Reservation"/> created on behalf of the user, so paying, cancelling
/// and expiring an offer reuse the existing reservation flow. <see cref="Version"/> maps to xmin: two worker
/// replicas (or a worker and the user leaving) racing on the same entry surface as a concurrency conflict.
/// </summary>
public sealed class WaitlistEntry : AggregateRoot
{
    public const int MaxRequestedSeats = 4;

    private WaitlistEntry(Guid id, Guid userId, Guid eventId, int requestedSeats, DateTimeOffset joinedAt) : base(id)
    {
        UserId = userId;
        EventId = eventId;
        RequestedSeats = requestedSeats;
        JoinedAt = joinedAt;
        Status = WaitlistStatus.Waiting;
    }

    private WaitlistEntry() { }

    public Guid UserId { get; private set; }
    public Guid EventId { get; private set; }
    public int RequestedSeats { get; private set; }
    public WaitlistStatus Status { get; private set; }
    public DateTimeOffset JoinedAt { get; private set; }
    public Guid? OfferedReservationId { get; private set; }
    public DateTimeOffset? OfferedAt { get; private set; }
    public DateTimeOffset? OfferExpiresAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public uint Version { get; private set; }

    public bool IsActive => Status is WaitlistStatus.Waiting or WaitlistStatus.Offered;

    /// <summary>Puts the user on the waitlist of a sold-out event.</summary>
    /// <param name="availableSeats">Number of seats of the event currently in status Available.</param>
    public static Result<WaitlistEntry> Join(Guid userId, Event @event, int requestedSeats, int availableSeats, DateTimeOffset now)
    {
        if (requestedSeats is < 1 or > MaxRequestedSeats)
        {
            return WaitlistErrors.InvalidSeatCount;
        }

        if (@event.IsCancelled)
        {
            return EventErrors.Cancelled;
        }

        if (@event.HasStarted(now))
        {
            return EventErrors.AlreadyStarted;
        }

        // The waitlist is for sold-out events only: if anything is free, the user should simply reserve it.
        if (availableSeats > 0)
        {
            return WaitlistErrors.SeatsAvailable;
        }

        return new WaitlistEntry(Guid.CreateVersion7(), userId, @event.Id, requestedSeats, now);
    }

    public Result Leave(DateTimeOffset now)
    {
        if (Status == WaitlistStatus.Offered)
        {
            return WaitlistErrors.OfferPending;
        }

        if (Status != WaitlistStatus.Waiting)
        {
            return WaitlistErrors.NotWaiting;
        }

        Close(WaitlistStatus.Left, now);
        return Result.Success();
    }

    /// <summary>
    /// Holds exactly <see cref="RequestedSeats"/> seats for this user in a new pending reservation.
    /// The reservation is created here (not by the caller) so an offer can never hold the wrong number of seats
    /// or seats for somebody else.
    /// </summary>
    public Result<Reservation> MakeOffer(Event @event, IReadOnlyCollection<Seat> seats, DateTimeOffset now, TimeSpan holdDuration)
    {
        if (Status != WaitlistStatus.Waiting)
        {
            return Result<Reservation>.Failure(WaitlistErrors.NotWaiting);
        }

        if (@event.Id != EventId || seats.Count != RequestedSeats)
        {
            return Result<Reservation>.Failure(WaitlistErrors.OfferMismatch);
        }

        var created = Reservation.Create(UserId, @event, seats, now, holdDuration);
        if (created.IsFailure)
        {
            return created;
        }

        var reservation = created.Value;
        Status = WaitlistStatus.Offered;
        OfferedReservationId = reservation.Id;
        OfferedAt = now;
        OfferExpiresAt = reservation.ExpiresAt;

        Raise(new WaitlistOfferMadeDomainEvent(Id, EventId, UserId, reservation.Id, reservation.SeatIds, reservation.ExpiresAt, now));
        return reservation;
    }

    /// <summary>
    /// Mirrors the final state of the offered reservation onto the entry. Idempotent: returns false when there
    /// is nothing to change (already resolved, or the reservation is still pending), so redelivered messages are harmless.
    /// </summary>
    public Result<bool> ResolveOffer(Guid reservationId, ReservationStatus reservationStatus, DateTimeOffset now)
    {
        if (OfferedReservationId != reservationId)
        {
            return Result<bool>.Failure(WaitlistErrors.OfferMismatch);
        }

        if (Status != WaitlistStatus.Offered)
        {
            return false;
        }

        WaitlistStatus? outcome = reservationStatus switch
        {
            ReservationStatus.Confirmed => WaitlistStatus.Fulfilled,
            ReservationStatus.Expired => WaitlistStatus.Expired,
            ReservationStatus.Cancelled => WaitlistStatus.Left, // the user declined the offer
            _ => null,
        };

        if (outcome is null)
        {
            return false;
        }

        Close(outcome.Value, now);
        return true;
    }

    /// <summary>
    /// The event was called off. An offered entry is closed too: its pending reservation is cancelled separately,
    /// and the late ResolveOffer then finds nothing to change.
    /// </summary>
    public Result CloseBecauseEventCancelled(DateTimeOffset now)
    {
        if (!IsActive)
        {
            return WaitlistErrors.NotWaiting;
        }

        Close(WaitlistStatus.EventCancelled, now);
        return Result.Success();
    }

    private void Close(WaitlistStatus status, DateTimeOffset now)
    {
        Status = status;
        ClosedAt = now;
    }
}
