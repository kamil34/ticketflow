using TicketFlow.Domain.Events;

namespace TicketFlow.UnitTests.Domain;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Hold = TimeSpan.FromMinutes(10);

    public static (Event Event, IReadOnlyList<Seat> Seats) CreateEvent(int rows = 2, int seatsPerRow = 5, decimal price = 100m)
    {
        var layout = Enumerable.Range(0, rows)
            .Select(i => new SeatRowDefinition(((char)('A' + i)).ToString(), seatsPerRow, price))
            .ToList();

        return Event.Create("Concert", "Arena", Now.AddDays(30), layout, Now).Value;
    }
}
