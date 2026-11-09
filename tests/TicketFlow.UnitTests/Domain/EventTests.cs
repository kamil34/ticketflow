using TicketFlow.Domain.Events;

namespace TicketFlow.UnitTests.Domain;

public class EventTests
{
    [Fact]
    public void Create_WithValidLayout_GeneratesAllSeatsAsAvailable()
    {
        var (@event, seats) = TestData.CreateEvent(rows: 3, seatsPerRow: 10);

        Assert.Equal(30, seats.Count);
        Assert.All(seats, s => Assert.Equal(SeatStatus.Available, s.Status));
        Assert.All(seats, s => Assert.Equal(@event.Id, s.EventId));
        Assert.Contains(seats, s => s.Label == "C10");
    }

    [Fact]
    public void Create_InThePast_Fails()
    {
        var result = Event.Create("t", "v", TestData.Now.AddMinutes(-1), [new SeatRowDefinition("A", 1, 1)], TestData.Now);

        Assert.Equal(EventErrors.StartsInPast, result.Error);
    }

    [Fact]
    public void Create_WithDuplicateRowsIgnoringCase_Fails()
    {
        var result = Event.Create("t", "v", TestData.Now.AddDays(1),
            [new SeatRowDefinition("a", 1, 1), new SeatRowDefinition("A ", 1, 1)], TestData.Now);

        Assert.Equal(EventErrors.DuplicateRow, result.Error);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(101, 10)]
    [InlineData(5, -1)]
    public void Create_WithInvalidRow_Fails(int seatCount, decimal price)
    {
        var result = Event.Create("t", "v", TestData.Now.AddDays(1), [new SeatRowDefinition("A", seatCount, price)], TestData.Now);

        Assert.Equal(EventErrors.InvalidRow, result.Error);
    }

    [Fact]
    public void Create_ExceedingMaxSeats_Fails()
    {
        var layout = Enumerable.Range(0, 21).Select(i => new SeatRowDefinition($"R{i}", 100, 1)).ToList();

        var result = Event.Create("t", "v", TestData.Now.AddDays(1), layout, TestData.Now);

        Assert.Equal(EventErrors.TooManySeats, result.Error);
    }
}
