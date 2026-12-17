using TicketFlow.Domain.Reservations;

namespace TicketFlow.Application.Reservations;

public sealed record ReservationItemDto(Guid SeatId, string SeatLabel, decimal Price);

public sealed record ReservationDto(
    Guid Id,
    Guid EventId,
    string EventTitle,
    DateTimeOffset EventStartsAt,
    ReservationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ConfirmedAt,
    bool TicketsIssued,
    decimal TotalPrice,
    IReadOnlyList<ReservationItemDto> Items,
    bool FromWaitlist = false);

/// <summary>A ticket of a reservation, with the QR payload for the gate.</summary>
/// <param name="QrToken">Signed payload rendered as the ticket's QR code (see ITicketTokenService); empty once transferred.</param>
/// <param name="TransferredAt">Set when the ticket was passed on to someone else - it no longer gets anyone in.</param>
public sealed record TicketDto(
    Guid Id, string Code, string SeatLabel, decimal Price, DateTimeOffset IssuedAt, DateTimeOffset? CheckedInAt, string QrToken,
    DateTimeOffset? TransferredAt = null);

internal static class ReservationMapping
{
    public static ReservationDto ToDto(this Reservation r, string eventTitle, DateTimeOffset eventStartsAt, bool fromWaitlist = false) => new(
        r.Id,
        r.EventId,
        eventTitle,
        eventStartsAt,
        r.Status,
        r.CreatedAt,
        r.ExpiresAt,
        r.ConfirmedAt,
        r.TicketsIssuedAt is not null,
        r.TotalPrice,
        [.. r.Items.Select(i => new ReservationItemDto(i.SeatId, i.SeatLabel, i.Price))],
        fromWaitlist);
}
