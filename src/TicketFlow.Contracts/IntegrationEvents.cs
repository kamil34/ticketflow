namespace TicketFlow.Contracts;

/// <summary>
/// Messages published to RabbitMQ. They are public, versioned contracts between services,
/// deliberately decoupled from internal domain events so the domain can evolve freely.
/// </summary>
public abstract record IntegrationEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public DateTimeOffset OccurredAt { get; init; }
}

public sealed record ReservationCreatedV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, DateTimeOffset ExpiresAt) : IntegrationEvent;

public sealed record ReservationConfirmedV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, decimal TotalPrice) : IntegrationEvent;

public sealed record ReservationExpiredV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds) : IntegrationEvent;

public sealed record ReservationCancelledV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds) : IntegrationEvent;

public sealed record TicketsIssuedV1(
    Guid ReservationId, Guid EventId, Guid UserId, int TicketCount) : IntegrationEvent;

/// <summary>Released seats are held for a waitlisted user in the pending reservation <paramref name="ReservationId"/>.</summary>
public sealed record WaitlistOfferMadeV1(
    Guid WaitlistEntryId, Guid EventId, Guid UserId, Guid ReservationId, IReadOnlyList<Guid> SeatIds, DateTimeOffset ExpiresAt)
    : IntegrationEvent;

/// <summary>The paid reservation was refunded because its event was cancelled.</summary>
public sealed record ReservationRefundedV1(
    Guid ReservationId, Guid EventId, Guid UserId, IReadOnlyList<Guid> SeatIds, decimal TotalPrice) : IntegrationEvent;

/// <summary>The organiser called the event off.</summary>
public sealed record EventCancelledV1(Guid EventId, string Reason) : IntegrationEvent;

/// <summary>A user asked for a password reset; the worker creates the one-time token and e-mails the link.</summary>
public sealed record PasswordResetRequestedV1(Guid UserId) : IntegrationEvent;

/// <summary>The worker creates a one-time token and e-mails the confirmation link.</summary>
public sealed record EmailVerificationRequestedV1(Guid UserId) : IntegrationEvent;

/// <summary>A sign-in from a browser the account hadn't used; the worker tells the owner. Only ids: no address or device in the broker.</summary>
public sealed record NewDeviceSignInV1(Guid UserId, Guid SessionTokenId) : IntegrationEvent;

/// <summary>The password was changed or reset; the owner is told by e-mail.</summary>
public sealed record PasswordChangedV1(Guid UserId) : IntegrationEvent;

/// <summary>The event moved: another start time and/or venue. Buyers are told by e-mail.</summary>
public sealed record EventRescheduledV1(
    Guid EventId, DateTimeOffset OldStartsAt, DateTimeOffset NewStartsAt, string OldVenue, string NewVenue) : IntegrationEvent;

/// <summary>A ticket holder should be reminded of an event that starts soon, at <paramref name="StartsAt"/>.</summary>
public sealed record TicketReminderDueV1(Guid EventId, Guid UserId, DateTimeOffset StartsAt) : IntegrationEvent;

/// <summary>A ticket was passed on; <paramref name="NewTicketId"/> is the recipient's new ticket.</summary>
public sealed record TicketTransferredV1(Guid TicketId, Guid NewTicketId, Guid EventId, Guid FromUserId, Guid ToUserId) : IntegrationEvent;
