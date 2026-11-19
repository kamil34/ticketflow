using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.UnitTests.Domain;

public class TicketCheckInTests
{
    private static readonly Guid StaffId = Guid.NewGuid();

    private static (Event Event, Ticket Ticket) IssueTicket()
    {
        var (@event, seats) = TestData.CreateEvent();
        var reservation = Reservation.Create(Guid.NewGuid(), @event, [seats[0]], TestData.Now, TestData.Hold).Value;
        return (@event, Ticket.IssueFor(reservation, TestData.Now).Single());
    }

    [Fact]
    public void CheckIn_AtEventStart_MarksTicketAsUsed()
    {
        var (@event, ticket) = IssueTicket();

        var result = ticket.CheckIn(@event, StaffId, @event.StartsAt);

        Assert.True(result.IsSuccess);
        Assert.True(ticket.IsCheckedIn);
        Assert.Equal(@event.StartsAt, ticket.CheckedInAt);
        Assert.Equal(StaffId, ticket.CheckedInBy);
    }

    [Fact]
    public void CheckIn_Twice_FailsWithTimeOfFirstEntry()
    {
        var (@event, ticket) = IssueTicket();
        var firstScan = @event.StartsAt.AddMinutes(-30);
        ticket.CheckIn(@event, StaffId, firstScan);

        var second = ticket.CheckIn(@event, Guid.NewGuid(), firstScan.AddMinutes(5));

        Assert.True(second.IsFailure);
        Assert.Equal("Ticket.AlreadyCheckedIn", second.Error.Code);
        Assert.Equal(firstScan, second.Error.Metadata!["checkedInAt"]);
        Assert.Equal(firstScan, ticket.CheckedInAt); // first entry is not overwritten
        Assert.Equal(StaffId, ticket.CheckedInBy);
    }

    [Fact]
    public void CheckIn_AtGateOfAnotherEvent_Fails()
    {
        var (@event, ticket) = IssueTicket();
        var (otherEvent, _) = TestData.CreateEvent();

        var result = ticket.CheckIn(otherEvent, StaffId, @event.StartsAt);

        Assert.Equal("Ticket.WrongEvent", result.Error!.Code);
        Assert.False(ticket.IsCheckedIn);
    }

    [Theory]
    [InlineData(-6 * 60)] // gates open
    [InlineData(0)]
    [InlineData(6 * 60)] // last moment
    public void CheckIn_InsideWindow_Succeeds(int minutesFromStart)
    {
        var (@event, ticket) = IssueTicket();

        Assert.True(ticket.CheckIn(@event, StaffId, @event.StartsAt.AddMinutes(minutesFromStart)).IsSuccess);
    }

    [Fact]
    public void CheckIn_TooEarly_FailsWithOpeningTime()
    {
        var (@event, ticket) = IssueTicket();

        var result = ticket.CheckIn(@event, StaffId, @event.StartsAt - Ticket.CheckInOpensBeforeStart - TimeSpan.FromSeconds(1));

        Assert.Equal("Ticket.CheckInNotOpen", result.Error!.Code);
        Assert.Equal(@event.StartsAt - Ticket.CheckInOpensBeforeStart, result.Error.Metadata!["opensAt"]);
        Assert.False(ticket.IsCheckedIn);
    }

    [Fact]
    public void CheckIn_AfterWindowClosed_Fails()
    {
        var (@event, ticket) = IssueTicket();

        var result = ticket.CheckIn(@event, StaffId, @event.StartsAt + Ticket.CheckInClosesAfterStart + TimeSpan.FromSeconds(1));

        Assert.Equal("Ticket.CheckInClosed", result.Error!.Code);
        Assert.False(ticket.IsCheckedIn);
    }
}
