namespace TicketFlow.Domain.Events;

/// <summary>Describes one row of the venue when an event is created, e.g. row "A", 20 seats, 149.00 each.</summary>
public sealed record SeatRowDefinition(string Row, int SeatCount, decimal Price);
