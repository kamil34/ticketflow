using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.UnitTests.Domain;

public class TicketReminderTests
{
    private static readonly Guid Buyer = Guid.NewGuid();

    [Fact]
    public void Remind_MarksAllTicketsOfTheHolder_AndRaisesOneEvent()
    {
        var (@event, tickets) = IssueTwo();
        var now = @event.StartsAt.AddHours(-20);

        Assert.True(Ticket.Remind(tickets, @event, now));

        Assert.All(tickets, t => Assert.Equal(@event.StartsAt, t.RemindedFor));
        var raised = Assert.IsType<TicketReminderDueDomainEvent>(Assert.Single(tickets.SelectMany(t => t.DomainEvents)));
        Assert.Equal(new TicketReminderDueDomainEvent(@event.Id, Buyer, @event.StartsAt, now), raised);
        Assert.False(Ticket.Remind(tickets, @event, now)); // once is enough
    }

    [Theory]
    [InlineData(-25, false)]
    [InlineData(-24, true)]
    [InlineData(-7, true)]
    [InlineData(-6, false)] // the gates are open
    [InlineData(1, false)]
    public void Remind_OnlyBetweenADayBeforeAndTheGatesOpening(int hoursFromStart, bool expected)
    {
        var (@event, tickets) = IssueTwo();

        Assert.Equal(expected, Ticket.Remind(tickets, @event, @event.StartsAt.AddHours(hoursFromStart)));
    }

    [Fact]
    public void Remind_AgainWhenTheEventMoved()
    {
        var (@event, tickets) = IssueTwo();
        Ticket.Remind(tickets, @event, @event.StartsAt.AddHours(-20));

        Assert.True(@event.Update(@event.Title, @event.Venue, @event.StartsAt.AddDays(7), @event.StartsAt.AddHours(-19)).IsSuccess);

        Assert.True(Ticket.Remind(tickets, @event, @event.StartsAt.AddHours(-20)));
    }

    [Fact]
    public void Remind_SkipsCancelledEvents_PassedOnTicketsAndOtherEvents()
    {
        var (@event, tickets) = IssueTwo();
        var now = @event.StartsAt.AddHours(-20);
        var (other, _) = IssueTwo();
        Assert.False(Ticket.Remind(tickets, other, now));

        Assert.True(tickets[0].TransferTo(Guid.NewGuid(), @event, TestData.Now).IsSuccess);
        Assert.True(Ticket.Remind(tickets, @event, now));
        Assert.Null(tickets[0].RemindedFor);

        var (cancelled, cancelledTickets) = IssueTwo();
        Assert.True(cancelled.Cancel("Flood", TestData.Now).IsSuccess);
        Assert.False(Ticket.Remind(cancelledTickets, cancelled, now));
    }

    [Fact]
    public void Remind_SkipsTicketsIssuedWithinTheLastDay()
    {
        var (@event, seats) = TestData.CreateEvent();
        var reservation = Reservation.Create(Buyer, @event, [seats[0]], TestData.Now, TestData.Hold).Value;
        reservation.Confirm([seats[0]], TestData.Now);
        var fresh = Ticket.IssueFor(reservation, @event.StartsAt.AddHours(-23));

        Assert.False(Ticket.Remind(fresh, @event, @event.StartsAt.AddHours(-20)));
    }

    private static (Event Event, IReadOnlyList<Ticket> Tickets) IssueTwo()
    {
        var (@event, seats) = TestData.CreateEvent();
        Seat[] two = [seats[0], seats[1]];
        var reservation = Reservation.Create(Buyer, @event, two, TestData.Now, TestData.Hold).Value;
        reservation.Confirm(two, TestData.Now);
        return (@event, Ticket.IssueFor(reservation, TestData.Now));
    }
}
