using System.Security.Cryptography;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.Domain.Tickets;

public sealed class Ticket : Entity
{
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I ambiguity
    public const int CodeLength = 12;

    private Ticket(Guid id, Guid reservationId, Guid eventId, Guid userId, Guid seatId, string seatLabel, decimal price, string code, DateTimeOffset issuedAt)
        : base(id)
    {
        ReservationId = reservationId;
        EventId = eventId;
        UserId = userId;
        SeatId = seatId;
        SeatLabel = seatLabel;
        Price = price;
        Code = code;
        IssuedAt = issuedAt;
    }

    private Ticket() { }

    public Guid ReservationId { get; private set; }
    public Guid EventId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid SeatId { get; private set; }
    public string SeatLabel { get; private set; } = null!;
    public decimal Price { get; private set; }
    public string Code { get; private set; } = null!;
    public DateTimeOffset IssuedAt { get; private set; }

    public static IReadOnlyList<Ticket> IssueFor(Reservation reservation, DateTimeOffset now) =>
        [.. reservation.Items.Select(item => new Ticket(
            Guid.CreateVersion7(),
            reservation.Id,
            reservation.EventId,
            reservation.UserId,
            item.SeatId,
            item.SeatLabel,
            item.Price,
            GenerateCode(),
            now))];

    private static string GenerateCode() => RandomNumberGenerator.GetString(CodeAlphabet, CodeLength);
}
