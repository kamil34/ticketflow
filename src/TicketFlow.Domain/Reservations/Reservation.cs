using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;

namespace TicketFlow.Domain.Reservations;

/// <summary>
/// Lifecycle: Pending (seats held for a limited time) -> Confirmed (paid) | Expired | Cancelled.
/// The reservation coordinates state changes of the seats it owns; both aggregates are saved
/// in a single transaction because double-selling a seat is not an acceptable eventual state.
/// </summary>
public sealed class Reservation : AggregateRoot
{
    public const int MaxSeats = 6;

    /// <summary>Failed refund attempts after which the reconciliation job gives up and a person has to look at it.</summary>
    public const int MaxRefundAttempts = 10;

    private static readonly TimeSpan MaxRefundRetryDelay = TimeSpan.FromHours(6);

    private readonly List<ReservationItem> _items = [];

    private Reservation(Guid id, Guid userId, Guid eventId, DateTimeOffset createdAt, DateTimeOffset expiresAt)
        : base(id)
    {
        UserId = userId;
        EventId = eventId;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Status = ReservationStatus.Pending;
    }

    private Reservation() { }

    public Guid UserId { get; private set; }
    public Guid EventId { get; private set; }
    public ReservationStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? TicketsIssuedAt { get; private set; }

    /// <summary>Payment provider checkout (e.g. Stripe Checkout Session id) started for this reservation, if any.</summary>
    public string? CheckoutSessionId { get; private set; }

    /// <summary>Provider's payment id (Stripe PaymentIntent) once paid through the checkout; needed for a refund.</summary>
    public string? PaymentId { get; private set; }

    public DateTimeOffset? RefundedAt { get; private set; }

    /// <summary>When the provider accepted the refund. Null on a refunded reservation = the money hasn't been sent yet.</summary>
    public DateTimeOffset? RefundIssuedAt { get; private set; }

    /// <summary>Failed refund attempts of the reconciliation job (the message path retries on its own).</summary>
    public int RefundAttempts { get; private set; }

    /// <summary>Earliest time of the next refund attempt (exponential backoff); null = no failed attempt yet.</summary>
    public DateTimeOffset? NextRefundAttemptAt { get; private set; }
    public uint Version { get; private set; }

    public IReadOnlyList<ReservationItem> Items => _items.AsReadOnly();

    public decimal TotalPrice => _items.Sum(i => i.Price);

    public IReadOnlyList<Guid> SeatIds => [.. _items.Select(i => i.SeatId)];

    public bool IsHoldExpired(DateTimeOffset now) => Status == ReservationStatus.Pending && now >= ExpiresAt;

    public static Result<Reservation> Create(
        Guid userId,
        Event @event,
        IReadOnlyCollection<Seat> seats,
        DateTimeOffset now,
        TimeSpan holdDuration)
    {
        if (seats.Count == 0)
        {
            return ReservationErrors.NoSeats;
        }

        if (seats.Count > MaxSeats)
        {
            return ReservationErrors.TooManySeats;
        }

        if (seats.DistinctBy(s => s.Id).Count() != seats.Count)
        {
            return ReservationErrors.DuplicateSeats;
        }

        if (seats.Any(s => s.EventId != @event.Id))
        {
            return ReservationErrors.SeatsFromDifferentEvents;
        }

        if (@event.IsCancelled)
        {
            return EventErrors.Cancelled;
        }

        if (@event.HasStarted(now))
        {
            return EventErrors.AlreadyStarted;
        }

        // Check every seat first, so a failure never leaves some seats modified and others not.
        var unavailable = seats.FirstOrDefault(s => s.Status != SeatStatus.Available);
        if (unavailable is not null)
        {
            return SeatErrors.NotAvailable(unavailable.Label);
        }

        var reservation = new Reservation(Guid.CreateVersion7(), userId, @event.Id, now, now.Add(holdDuration));

        foreach (var seat in seats.OrderBy(s => s.Row, StringComparer.Ordinal).ThenBy(s => s.Number))
        {
            seat.Hold(reservation.Id);
            reservation._items.Add(new ReservationItem(seat.Id, seat.Label, seat.Price));
        }

        reservation.Raise(new ReservationCreatedDomainEvent(
            reservation.Id, reservation.EventId, userId, reservation.SeatIds, reservation.ExpiresAt, now));

        return reservation;
    }

    /// <summary>
    /// Remembers the provider's checkout so it can be closed when the reservation expires or is cancelled.
    /// One checkout per reservation: the provider call is idempotent per reservation, so a retry gets the same id.
    /// </summary>
    public Result AttachCheckoutSession(string sessionId, DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            return ReservationErrors.NotPending;
        }

        if (IsHoldExpired(now))
        {
            return ReservationErrors.Expired;
        }

        if (CheckoutSessionId is not null && CheckoutSessionId != sessionId)
        {
            return ReservationErrors.CheckoutMismatch;
        }

        CheckoutSessionId = sessionId;
        return Result.Success();
    }

    /// <summary>Marks the reservation as paid and its seats as sold.</summary>
    /// <param name="now">
    /// When the payment happened. A provider callback passes the payment time, so a payment made within the hold
    /// still counts when its webhook arrives a few seconds after the hold ended (as long as the seats weren't released).
    /// </param>
    /// <param name="payment">
    /// The provider's checkout and payment, when paid through one. The checkout is linked here too, in case starting
    /// it lost a race and never got saved - the refund key is derived from it.
    /// </param>
    public Result Confirm(IReadOnlyCollection<Seat> seats, DateTimeOffset now, ProviderPayment? payment = null)
    {
        if (Status != ReservationStatus.Pending)
        {
            return ReservationErrors.NotPending;
        }

        if (IsHoldExpired(now))
        {
            return ReservationErrors.Expired;
        }

        var check = EnsureSeatsHeldByThis(seats);
        if (check.IsFailure)
        {
            return check;
        }

        foreach (var seat in seats)
        {
            seat.Sell(Id);
        }

        Status = ReservationStatus.Confirmed;
        ConfirmedAt = now;
        PaymentId = payment?.PaymentId;
        CheckoutSessionId ??= payment?.CheckoutSessionId;
        Raise(new ReservationConfirmedDomainEvent(Id, EventId, UserId, SeatIds, TotalPrice, now));
        return Result.Success();
    }

    public Result Expire(IReadOnlyCollection<Seat> seats, DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            return ReservationErrors.NotPending;
        }

        if (!IsHoldExpired(now))
        {
            return ReservationErrors.NotYetExpired;
        }

        var release = ReleaseSeats(seats);
        if (release.IsFailure)
        {
            return release;
        }

        Status = ReservationStatus.Expired;
        Raise(new ReservationExpiredDomainEvent(Id, EventId, UserId, SeatIds, now));
        return Result.Success();
    }

    public Result Cancel(IReadOnlyCollection<Seat> seats, DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            return ReservationErrors.NotPending;
        }

        var release = ReleaseSeats(seats);
        if (release.IsFailure)
        {
            return release;
        }

        Status = ReservationStatus.Cancelled;
        Raise(new ReservationCancelledDomainEvent(Id, EventId, UserId, SeatIds, now));
        return Result.Success();
    }

    /// <summary>
    /// The event was called off after the reservation was paid. The seats stay sold (there is nothing to resell);
    /// the money goes back - the ReservationRefunded message triggers the provider refund and the e-mail.
    /// </summary>
    public Result Refund(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Confirmed)
        {
            return ReservationErrors.NotConfirmed;
        }

        Status = ReservationStatus.Refunded;
        RefundedAt = now;
        Raise(new ReservationRefundedDomainEvent(Id, EventId, UserId, SeatIds, TotalPrice, now));
        return Result.Success();
    }

    /// <summary>
    /// A refund attempt failed: try again after 1, 2, 4, ... minutes (at most 6 hours apart). Without the backoff a
    /// refund that always fails (a disputed charge, a payment Stripe no longer has) would be retried every run and crowd out the others.
    /// Returns true when the attempts are used up - from then on it needs manual action.
    /// </summary>
    public Result<bool> ScheduleRefundRetry(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Refunded || RefundIssuedAt is not null)
        {
            return Result<bool>.Failure(ReservationErrors.NotRefunded);
        }

        RefundAttempts++;
        var delay = TimeSpan.FromMinutes(Math.Pow(2, Math.Min(RefundAttempts - 1, 20)));
        NextRefundAttemptAt = now + (delay < MaxRefundRetryDelay ? delay : MaxRefundRetryDelay);
        return RefundAttempts >= MaxRefundAttempts;
    }

    /// <summary>The provider accepted the refund. Returns false when that was already recorded.</summary>
    public Result<bool> MarkRefundIssued(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Refunded)
        {
            return Result<bool>.Failure(ReservationErrors.NotRefunded);
        }

        if (RefundIssuedAt is not null)
        {
            return false;
        }

        RefundIssuedAt = now;
        return true;
    }

    /// <summary>Idempotency guard for the ticket issuing consumer: returns false when tickets were already issued.</summary>
    public Result<bool> MarkTicketsIssued(int ticketCount, DateTimeOffset now)
    {
        if (Status != ReservationStatus.Confirmed)
        {
            return Result<bool>.Failure(ReservationErrors.NotConfirmed);
        }

        if (TicketsIssuedAt is not null)
        {
            return false;
        }

        TicketsIssuedAt = now;
        Raise(new TicketsIssuedDomainEvent(Id, EventId, UserId, ticketCount, now));
        return true;
    }

    private Result ReleaseSeats(IReadOnlyCollection<Seat> seats)
    {
        var check = EnsureSeatsHeldByThis(seats);
        if (check.IsFailure)
        {
            return check;
        }

        foreach (var seat in seats)
        {
            seat.Release(Id);
        }

        return Result.Success();
    }

    /// <summary>All-or-nothing precondition: validated before any seat is touched.</summary>
    private Result EnsureSeatsHeldByThis(IReadOnlyCollection<Seat> seats)
    {
        var expected = _items.Select(i => i.SeatId).ToHashSet();
        if (seats.Count != expected.Count || !seats.All(s => expected.Contains(s.Id)))
        {
            return ReservationErrors.SeatsMismatch;
        }

        var foreign = seats.FirstOrDefault(s => s.Status != SeatStatus.Held || s.ReservationId != Id);
        return foreign is null ? Result.Success() : SeatErrors.NotHeldByReservation(foreign.Label);
    }
}

/// <summary>A payment made through the provider's checkout (Stripe Checkout Session + PaymentIntent).</summary>
public sealed record ProviderPayment(string CheckoutSessionId, string PaymentId);
