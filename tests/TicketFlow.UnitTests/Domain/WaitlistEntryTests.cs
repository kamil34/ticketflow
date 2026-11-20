using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.UnitTests.Domain;

public class WaitlistEntryTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    [Theory]
    [InlineData(0)]
    [InlineData(WaitlistEntry.MaxRequestedSeats + 1)]
    public void Join_WithInvalidSeatCount_Fails(int requested)
    {
        var (@event, _) = TestData.CreateEvent();

        var result = WaitlistEntry.Join(UserId, @event, requested, availableSeats: 0, TestData.Now);

        Assert.Equal(WaitlistErrors.InvalidSeatCount, result.Error);
    }

    [Fact]
    public void Join_WhenSeatsAreAvailable_Fails()
    {
        var (@event, _) = TestData.CreateEvent();

        var result = WaitlistEntry.Join(UserId, @event, 2, availableSeats: 1, TestData.Now);

        Assert.Equal(WaitlistErrors.SeatsAvailable, result.Error);
    }

    [Fact]
    public void Join_AfterEventStarted_Fails()
    {
        var (@event, _) = TestData.CreateEvent();

        var result = WaitlistEntry.Join(UserId, @event, 2, availableSeats: 0, @event.StartsAt);

        Assert.Equal(EventErrors.AlreadyStarted, result.Error);
    }

    [Fact]
    public void Join_SoldOutEvent_CreatesWaitingEntry()
    {
        var (@event, _) = TestData.CreateEvent();

        var entry = WaitlistEntry.Join(UserId, @event, 3, availableSeats: 0, TestData.Now).Value;

        Assert.Equal(WaitlistStatus.Waiting, entry.Status);
        Assert.Equal(3, entry.RequestedSeats);
        Assert.Equal(TestData.Now, entry.JoinedAt);
        Assert.True(entry.IsActive);
        Assert.Null(entry.OfferedReservationId);
    }

    [Fact]
    public void Leave_WhenWaiting_ClosesEntry()
    {
        var entry = CreateEntry(1);

        var result = entry.Leave(TestData.Now.AddMinutes(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(WaitlistStatus.Left, entry.Status);
        Assert.False(entry.IsActive);
        Assert.Equal(WaitlistErrors.NotWaiting, entry.Leave(TestData.Now).Error);
    }

    [Fact]
    public void Leave_WithPendingOffer_IsRejected()
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(1, @event);
        entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold);

        Assert.Equal(WaitlistErrors.OfferPending, entry.Leave(TestData.Now).Error);
    }

    [Fact]
    public void MakeOffer_HoldsSeatsForTheUserAndRaisesEvent()
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(2, @event);
        var offered = seats.Take(2).ToList();

        var reservation = entry.MakeOffer(@event, offered, TestData.Now, TimeSpan.FromMinutes(5)).Value;

        Assert.Equal(UserId, reservation.UserId);
        Assert.Equal(ReservationStatus.Pending, reservation.Status);
        Assert.All(offered, s => Assert.Equal(SeatStatus.Held, s.Status));
        Assert.Equal(WaitlistStatus.Offered, entry.Status);
        Assert.Equal(reservation.Id, entry.OfferedReservationId);
        Assert.Equal(TestData.Now.AddMinutes(5), entry.OfferExpiresAt);

        var raised = Assert.IsType<WaitlistOfferMadeDomainEvent>(Assert.Single(entry.DomainEvents));
        Assert.Equal(reservation.Id, raised.ReservationId);
        Assert.Equal(reservation.SeatIds, raised.SeatIds);
    }

    [Fact]
    public void MakeOffer_WithWrongSeatCount_FailsWithoutTouchingSeats()
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(2, @event);

        var result = entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold);

        Assert.Equal(WaitlistErrors.OfferMismatch, result.Error);
        Assert.Equal(SeatStatus.Available, seats[0].Status);
        Assert.Equal(WaitlistStatus.Waiting, entry.Status);
    }

    [Fact]
    public void MakeOffer_Twice_IsRejected()
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(1, @event);
        entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold);

        var second = entry.MakeOffer(@event, [seats[1]], TestData.Now, TestData.Hold);

        Assert.Equal(WaitlistErrors.NotWaiting, second.Error);
        Assert.Equal(SeatStatus.Available, seats[1].Status);
    }

    [Fact]
    public void MakeOffer_WhenSeatWasTakenMeanwhile_FailsAndEntryKeepsWaiting()
    {
        var (@event, seats) = TestData.CreateEvent();
        Reservation.Create(Guid.NewGuid(), @event, [seats[0]], TestData.Now, TestData.Hold);
        var entry = CreateEntry(1, @event);

        var result = entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold);

        Assert.Equal("Seat.NotAvailable", result.Error!.Code);
        Assert.Equal(WaitlistStatus.Waiting, entry.Status);
        Assert.Empty(entry.DomainEvents);
    }

    [Theory]
    [InlineData(ReservationStatus.Confirmed, WaitlistStatus.Fulfilled)]
    [InlineData(ReservationStatus.Expired, WaitlistStatus.Expired)]
    [InlineData(ReservationStatus.Cancelled, WaitlistStatus.Left)]
    public void ResolveOffer_MirrorsReservationOutcome(ReservationStatus reservationStatus, WaitlistStatus expected)
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(1, @event);
        var reservation = entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold).Value;

        var changed = entry.ResolveOffer(reservation.Id, reservationStatus, TestData.Now.AddMinutes(1));

        Assert.True(changed.Value);
        Assert.Equal(expected, entry.Status);
        Assert.NotNull(entry.ClosedAt);
    }

    [Fact]
    public void ResolveOffer_IsIdempotentAndIgnoresPendingReservation()
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(1, @event);
        var reservation = entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold).Value;

        Assert.False(entry.ResolveOffer(reservation.Id, ReservationStatus.Pending, TestData.Now).Value);
        Assert.Equal(WaitlistStatus.Offered, entry.Status);

        Assert.True(entry.ResolveOffer(reservation.Id, ReservationStatus.Expired, TestData.Now).Value);
        Assert.False(entry.ResolveOffer(reservation.Id, ReservationStatus.Expired, TestData.Now).Value);
        Assert.Equal(WaitlistStatus.Expired, entry.Status);
    }

    [Fact]
    public void ResolveOffer_ForAnotherReservation_Fails()
    {
        var (@event, seats) = TestData.CreateEvent();
        var entry = CreateEntry(1, @event);
        entry.MakeOffer(@event, [seats[0]], TestData.Now, TestData.Hold);

        var result = entry.ResolveOffer(Guid.NewGuid(), ReservationStatus.Confirmed, TestData.Now);

        Assert.Equal(WaitlistErrors.OfferMismatch, result.Error);
        Assert.Equal(WaitlistStatus.Offered, entry.Status);
    }

    internal static WaitlistEntry CreateEntry(int requestedSeats, Event? @event = null, DateTimeOffset? joinedAt = null, Guid? userId = null)
    {
        @event ??= TestData.CreateEvent().Event;
        return WaitlistEntry.Join(userId ?? UserId, @event, requestedSeats, availableSeats: 0, joinedAt ?? TestData.Now).Value;
    }
}
