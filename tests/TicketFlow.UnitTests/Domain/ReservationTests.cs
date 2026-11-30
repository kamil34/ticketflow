using TicketFlow.Domain.Events;
using TicketFlow.Domain.Reservations;

namespace TicketFlow.UnitTests.Domain;

public class ReservationTests
{
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public void Create_HoldsSeatsAndRaisesEvent()
    {
        var (@event, seats) = TestData.CreateEvent();
        var selected = seats.Take(2).ToList();

        var reservation = Reservation.Create(UserId, @event, selected, TestData.Now, TestData.Hold).Value;

        Assert.Equal(ReservationStatus.Pending, reservation.Status);
        Assert.Equal(TestData.Now + TestData.Hold, reservation.ExpiresAt);
        Assert.Equal(200m, reservation.TotalPrice);
        Assert.All(selected, s =>
        {
            Assert.Equal(SeatStatus.Held, s.Status);
            Assert.Equal(reservation.Id, s.ReservationId);
        });
        Assert.IsType<ReservationCreatedDomainEvent>(Assert.Single(reservation.DomainEvents));
    }

    [Fact]
    public void Create_WhenSeatAlreadyHeld_FailsWithConflict()
    {
        var (@event, seats) = TestData.CreateEvent();
        Reservation.Create(UserId, @event, [seats[0]], TestData.Now, TestData.Hold);

        var second = Reservation.Create(Guid.NewGuid(), @event, [seats[0], seats[1]], TestData.Now, TestData.Hold);

        Assert.True(second.IsFailure);
        Assert.Equal("Seat.NotAvailable", second.Error!.Code);
    }

    [Fact]
    public void Create_WithMoreThanMaxSeats_Fails()
    {
        var (@event, seats) = TestData.CreateEvent();

        var result = Reservation.Create(UserId, @event, [.. seats.Take(Reservation.MaxSeats + 1)], TestData.Now, TestData.Hold);

        Assert.Equal(ReservationErrors.TooManySeats, result.Error);
    }

    [Fact]
    public void Create_WithSeatsFromAnotherEvent_Fails()
    {
        var (event1, _) = TestData.CreateEvent();
        var (_, seats2) = TestData.CreateEvent();

        var result = Reservation.Create(UserId, event1, [seats2[0]], TestData.Now, TestData.Hold);

        Assert.Equal(ReservationErrors.SeatsFromDifferentEvents, result.Error);
    }

    [Fact]
    public void Create_AfterEventStarted_Fails()
    {
        var (@event, seats) = TestData.CreateEvent();

        var result = Reservation.Create(UserId, @event, [seats[0]], @event.StartsAt, TestData.Hold);

        Assert.Equal(EventErrors.AlreadyStarted, result.Error);
    }

    [Fact]
    public void Confirm_BeforeExpiry_SellsSeats()
    {
        var (reservation, seats) = CreatePending();

        var result = reservation.Confirm(seats, TestData.Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
        Assert.All(seats, s => Assert.Equal(SeatStatus.Sold, s.Status));
        Assert.Contains(reservation.DomainEvents, e => e is ReservationConfirmedDomainEvent);
    }

    [Fact]
    public void Confirm_AfterExpiry_FailsWithGone()
    {
        var (reservation, seats) = CreatePending();

        var result = reservation.Confirm(seats, TestData.Now + TestData.Hold);

        Assert.Equal(ReservationErrors.Expired, result.Error);
        Assert.All(seats, s => Assert.Equal(SeatStatus.Held, s.Status));
    }

    [Fact]
    public void AttachCheckoutSession_IsIdempotent_ButRejectsADifferentSession()
    {
        var (reservation, _) = CreatePending();

        var first = reservation.AttachCheckoutSession("cs_1", TestData.Now);
        var again = reservation.AttachCheckoutSession("cs_1", TestData.Now);
        var other = reservation.AttachCheckoutSession("cs_2", TestData.Now);

        Assert.True(first.IsSuccess);
        Assert.True(again.IsSuccess);
        Assert.Equal(ReservationErrors.CheckoutMismatch, other.Error);
        Assert.Equal("cs_1", reservation.CheckoutSessionId);
    }

    [Fact]
    public void AttachCheckoutSession_AfterHoldOrWhenNotPending_Fails()
    {
        var (expired, _) = CreatePending();
        var (cancelled, seats) = CreatePending();
        cancelled.Cancel(seats, TestData.Now);

        Assert.Equal(ReservationErrors.Expired, expired.AttachCheckoutSession("cs_1", TestData.Now + TestData.Hold).Error);
        Assert.Equal(ReservationErrors.NotPending, cancelled.AttachCheckoutSession("cs_1", TestData.Now).Error);
        Assert.Null(expired.CheckoutSessionId);
    }

    [Fact]
    public void Confirm_WithWrongSeats_Fails()
    {
        var (reservation, seats) = CreatePending();

        var result = reservation.Confirm([seats[0]], TestData.Now);

        Assert.Equal(ReservationErrors.SeatsMismatch, result.Error);
    }

    [Fact]
    public void Expire_AfterHoldDuration_ReleasesSeats()
    {
        var (reservation, seats) = CreatePending();

        var result = reservation.Expire(seats, TestData.Now + TestData.Hold);

        Assert.True(result.IsSuccess);
        Assert.Equal(ReservationStatus.Expired, reservation.Status);
        Assert.All(seats, s =>
        {
            Assert.Equal(SeatStatus.Available, s.Status);
            Assert.Null(s.ReservationId);
        });
    }

    [Fact]
    public void Expire_BeforeHoldDuration_Fails()
    {
        var (reservation, seats) = CreatePending();

        Assert.Equal(ReservationErrors.NotYetExpired, reservation.Expire(seats, TestData.Now.AddMinutes(1)).Error);
    }

    [Fact]
    public void Cancel_ConfirmedReservation_Fails()
    {
        var (reservation, seats) = CreatePending();
        reservation.Confirm(seats, TestData.Now);

        Assert.Equal(ReservationErrors.NotPending, reservation.Cancel(seats, TestData.Now).Error);
    }

    [Fact]
    public void MarkTicketsIssued_IsIdempotent()
    {
        var (reservation, seats) = CreatePending();
        reservation.Confirm(seats, TestData.Now);
        reservation.ClearDomainEvents();

        var first = reservation.MarkTicketsIssued(2, TestData.Now);
        var second = reservation.MarkTicketsIssued(2, TestData.Now);

        Assert.True(first.Value);
        Assert.False(second.Value);
        Assert.Single(reservation.DomainEvents);
    }

    [Fact]
    public void ReleasedSeat_CanBeReservedAgain()
    {
        var (@event, allSeats) = TestData.CreateEvent();
        var seat = allSeats[0];
        var first = Reservation.Create(UserId, @event, [seat], TestData.Now, TestData.Hold).Value;
        first.Cancel([seat], TestData.Now);

        var second = Reservation.Create(Guid.NewGuid(), @event, [seat], TestData.Now, TestData.Hold);

        Assert.True(second.IsSuccess);
        Assert.Equal(second.Value.Id, seat.ReservationId);
    }

    private static (Reservation Reservation, IReadOnlyList<Seat> Seats) CreatePending()
    {
        var (@event, seats) = TestData.CreateEvent();
        var selected = seats.Take(2).ToList();
        return (Reservation.Create(UserId, @event, selected, TestData.Now, TestData.Hold).Value, selected);
    }
}

public class ReservationAtomicityTests
{
    [Fact]
    public void Create_WhenOneSeatIsTaken_LeavesOtherSeatsUntouched()
    {
        var (@event, seats) = TestData.CreateEvent();
        Reservation.Create(Guid.NewGuid(), @event, [seats[1]], TestData.Now, TestData.Hold);

        var result = Reservation.Create(Guid.NewGuid(), @event, [seats[0], seats[1], seats[2]], TestData.Now, TestData.Hold);

        Assert.True(result.IsFailure);
        Assert.Equal(SeatStatus.Available, seats[0].Status);
        Assert.Equal(SeatStatus.Available, seats[2].Status);
    }
}
