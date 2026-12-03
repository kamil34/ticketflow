using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.UnitTests.Domain;

public class TicketTransferTests
{
    private static readonly Guid Buyer = Guid.NewGuid();
    private static readonly Guid Friend = Guid.NewGuid();

    private static (Event Event, Ticket Ticket) IssueOne()
    {
        var (@event, seats) = TestData.CreateEvent();
        var reservation = Reservation.Create(Buyer, @event, [seats[0]], TestData.Now, TestData.Hold).Value;
        reservation.Confirm([seats[0]], TestData.Now);
        return (@event, Ticket.IssueFor(reservation, TestData.Now)[0]);
    }

    [Fact]
    public void TransferTo_GivesTheRecipientANewTicket_AndVoidsTheOldOne()
    {
        var (@event, ticket) = IssueOne();

        var result = ticket.TransferTo(Friend, @event, TestData.Now);

        var transferred = result.Value;
        Assert.Equal((Friend, ticket.SeatId, ticket.Id), (transferred.UserId, transferred.SeatId, transferred.TransferredFromTicketId));
        Assert.NotEqual(ticket.Id, transferred.Id);
        Assert.NotEqual(ticket.Code, transferred.Code);
        Assert.True(ticket.IsTransferred);
        Assert.Equal(transferred.Id, ticket.TransferredToTicketId);
        Assert.IsType<TicketTransferredDomainEvent>(Assert.Single(ticket.DomainEvents));
        Assert.Equal(TicketErrors.Transferred, ticket.CheckIn(@event, Guid.NewGuid(), @event.StartsAt).Error);
    }

    [Fact]
    public void TransferTo_IsRefused_Twice_ToSelf_AfterCheckIn_OrForACancelledOrStartedEvent()
    {
        var (@event, once) = IssueOne();
        once.TransferTo(Friend, @event, TestData.Now);
        var (selfEvent, toSelf) = IssueOne();
        var (scannedEvent, scanned) = IssueOne();
        scanned.CheckIn(scannedEvent, Guid.NewGuid(), scannedEvent.StartsAt);
        var (cancelledEvent, ofCancelled) = IssueOne();
        cancelledEvent.Cancel("off", TestData.Now);
        var (startedEvent, ofStarted) = IssueOne();

        Assert.Equal(TicketErrors.Transferred, once.TransferTo(Guid.NewGuid(), @event, TestData.Now).Error);
        Assert.Equal(TicketErrors.TransferToSelf, toSelf.TransferTo(Buyer, selfEvent, TestData.Now).Error);
        Assert.Equal("Ticket.AlreadyCheckedIn", scanned.TransferTo(Friend, scannedEvent, scannedEvent.StartsAt).Error!.Code);
        Assert.Equal(EventErrors.Cancelled, ofCancelled.TransferTo(Friend, cancelledEvent, TestData.Now).Error);
        Assert.Equal(EventErrors.AlreadyStarted, ofStarted.TransferTo(Friend, startedEvent, startedEvent.StartsAt).Error);
    }
}
