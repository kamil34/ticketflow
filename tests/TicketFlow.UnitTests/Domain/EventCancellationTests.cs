using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.UnitTests.Domain;

public class EventCancellationTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public void Cancel_RecordsTheDecision_AndRaisesEventCancelled()
    {
        var (@event, _) = TestData.CreateEvent();

        var result = @event.Cancel("  Artist is ill  ", TestData.Now);

        Assert.True(result.IsSuccess);
        Assert.True(@event.IsCancelled);
        Assert.Equal("Artist is ill", @event.CancellationReason);
        Assert.Equal(TestData.Now, @event.CancelledAt);
        var raised = Assert.IsType<EventCancelledDomainEvent>(Assert.Single(@event.DomainEvents));
        Assert.Equal(@event.Id, raised.EventId);
    }

    [Fact]
    public void Cancel_Twice_OrAfterTheStart_Fails()
    {
        var (cancelled, _) = TestData.CreateEvent();
        var (started, _) = TestData.CreateEvent();
        cancelled.Cancel("first", TestData.Now);

        Assert.Equal(EventErrors.AlreadyCancelled, cancelled.Cancel("second", TestData.Now).Error);
        Assert.Equal(EventErrors.AlreadyStarted, started.Cancel("too late", started.StartsAt).Error);
    }

    [Fact]
    public void Reserve_OnCancelledEvent_Fails()
    {
        var (@event, seats) = TestData.CreateEvent();
        @event.Cancel("off", TestData.Now);

        var result = Reservation.Create(UserId, @event, [seats[0]], TestData.Now, TestData.Hold);

        Assert.Equal(EventErrors.Cancelled, result.Error);
        Assert.Equal(SeatStatus.Available, seats[0].Status);
    }

    [Fact]
    public void Refund_ConfirmedReservation_KeepsSeatsSold_AndRaisesRefunded()
    {
        var (@event, seats) = TestData.CreateEvent();
        var selected = seats.Take(2).ToList();
        var reservation = Reservation.Create(UserId, @event, selected, TestData.Now, TestData.Hold).Value;
        reservation.Confirm(selected, TestData.Now, new ProviderPayment("cs_1", "pi_1"));

        var result = reservation.Refund(TestData.Now.AddDays(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Refunded, reservation.Status);
        Assert.Equal("pi_1", reservation.PaymentId);
        Assert.All(selected, s => Assert.Equal(SeatStatus.Sold, s.Status));
        var refunded = Assert.IsType<ReservationRefundedDomainEvent>(reservation.DomainEvents.Last());
        Assert.Equal(200m, refunded.TotalPrice);
    }

    [Fact]
    public void Refund_PendingReservation_Fails()
    {
        var (@event, seats) = TestData.CreateEvent();
        var reservation = Reservation.Create(UserId, @event, [seats[0]], TestData.Now, TestData.Hold).Value;

        Assert.Equal(ReservationErrors.NotConfirmed, reservation.Refund(TestData.Now).Error);
    }

    [Fact]
    public void JoinWaitlist_OfCancelledEvent_Fails()
    {
        var (@event, _) = TestData.CreateEvent();
        @event.Cancel("off", TestData.Now);

        Assert.Equal(EventErrors.Cancelled, WaitlistEntry.Join(UserId, @event, 1, availableSeats: 0, TestData.Now).Error);
    }

    [Fact]
    public void CloseBecauseEventCancelled_ClosesWaitingAndOfferedEntries_Once()
    {
        var (@event, seats) = TestData.CreateEvent(rows: 1, seatsPerRow: 1);
        var waiting = WaitlistEntry.Join(UserId, @event, 1, availableSeats: 0, TestData.Now).Value;
        var offered = WaitlistEntry.Join(Guid.NewGuid(), @event, 1, availableSeats: 0, TestData.Now).Value;
        offered.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold);

        Assert.True(waiting.CloseBecauseEventCancelled(TestData.Now).IsSuccess);
        Assert.True(offered.CloseBecauseEventCancelled(TestData.Now).IsSuccess);
        Assert.Equal(WaitlistStatus.EventCancelled, waiting.Status);
        Assert.Equal(WaitlistStatus.EventCancelled, offered.Status);
        Assert.Equal(WaitlistErrors.NotWaiting, waiting.CloseBecauseEventCancelled(TestData.Now).Error);
    }
}
