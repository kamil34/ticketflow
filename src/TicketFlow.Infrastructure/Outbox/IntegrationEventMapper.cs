using TicketFlow.Contracts;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;
using TicketFlow.Domain.Users;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.Infrastructure.Outbox;

/// <summary>Translates internal domain events into public integration contracts.</summary>
internal static class IntegrationEventMapper
{
    public static IntegrationEvent? Map(IDomainEvent domainEvent) => domainEvent switch
    {
        ReservationCreatedDomainEvent e => new ReservationCreatedV1(e.ReservationId, e.EventId, e.UserId, e.SeatIds, e.ExpiresAt)
        { OccurredAt = e.OccurredAt },
        ReservationConfirmedDomainEvent e => new ReservationConfirmedV1(e.ReservationId, e.EventId, e.UserId, e.SeatIds, e.TotalPrice)
        { OccurredAt = e.OccurredAt },
        ReservationExpiredDomainEvent e => new ReservationExpiredV1(e.ReservationId, e.EventId, e.UserId, e.SeatIds)
        { OccurredAt = e.OccurredAt },
        ReservationCancelledDomainEvent e => new ReservationCancelledV1(e.ReservationId, e.EventId, e.UserId, e.SeatIds)
        { OccurredAt = e.OccurredAt },
        TicketsIssuedDomainEvent e => new TicketsIssuedV1(e.ReservationId, e.EventId, e.UserId, e.TicketCount)
        { OccurredAt = e.OccurredAt },
        WaitlistOfferMadeDomainEvent e => new WaitlistOfferMadeV1(
            e.WaitlistEntryId, e.EventId, e.UserId, e.ReservationId, e.SeatIds, e.ExpiresAt)
        { OccurredAt = e.OccurredAt },
        ReservationRefundedDomainEvent e => new ReservationRefundedV1(e.ReservationId, e.EventId, e.UserId, e.SeatIds, e.TotalPrice)
        { OccurredAt = e.OccurredAt },
        EventRescheduledDomainEvent e => new EventRescheduledV1(e.EventId, e.OldStartsAt, e.NewStartsAt, e.OldVenue, e.NewVenue)
        { OccurredAt = e.OccurredAt },
        EventCancelledDomainEvent e => new EventCancelledV1(e.EventId, e.Reason) { OccurredAt = e.OccurredAt },
        PasswordResetRequestedDomainEvent e => new PasswordResetRequestedV1(e.UserId) { OccurredAt = e.OccurredAt },
        EmailVerificationRequestedDomainEvent e => new EmailVerificationRequestedV1(e.UserId) { OccurredAt = e.OccurredAt },
        NewDeviceSignInDomainEvent e => new NewDeviceSignInV1(e.UserId, e.SessionTokenId) { OccurredAt = e.OccurredAt },
        PasswordChangedDomainEvent e => new PasswordChangedV1(e.UserId) { OccurredAt = e.OccurredAt },
        TicketTransferredDomainEvent e => new TicketTransferredV1(e.TicketId, e.NewTicketId, e.EventId, e.FromUserId, e.ToUserId)
        { OccurredAt = e.OccurredAt },
        TicketReminderDueDomainEvent e => new TicketReminderDueV1(e.EventId, e.UserId, e.StartsAt) { OccurredAt = e.OccurredAt },
        _ => null, // purely internal event, not published
    };
}
