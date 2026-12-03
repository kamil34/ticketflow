using TicketFlow.Domain.Events;

namespace TicketFlow.UnitTests.Domain;

public class EventUpdateTests
{
    [Fact]
    public void Update_MovingTheEvent_RaisesRescheduled_WithOldAndNewValues()
    {
        var (@event, _) = TestData.CreateEvent();
        var oldStart = @event.StartsAt;

        var result = @event.Update(" New title ", "Stadium", oldStart.AddDays(7), TestData.Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(("New title", "Stadium"), (@event.Title, @event.Venue));
        var moved = Assert.IsType<EventRescheduledDomainEvent>(Assert.Single(@event.DomainEvents));
        Assert.Equal((oldStart, oldStart.AddDays(7), "Arena", "Stadium"), (moved.OldStartsAt, moved.NewStartsAt, moved.OldVenue, moved.NewVenue));
    }

    [Fact]
    public void Update_OnlyTheTitle_RaisesNothing()
    {
        var (@event, _) = TestData.CreateEvent();

        @event.Update("Typo fixed", @event.Venue, @event.StartsAt, TestData.Now);

        Assert.Empty(@event.DomainEvents);
    }

    [Fact]
    public void Update_IsRefused_ForACancelledOrStartedEvent_OrAStartInThePast()
    {
        var (cancelled, _) = TestData.CreateEvent();
        cancelled.Cancel("off", TestData.Now);
        var (@event, _) = TestData.CreateEvent();

        Assert.Equal(EventErrors.Cancelled, cancelled.Update("t", "v", cancelled.StartsAt, TestData.Now).Error);
        Assert.Equal(EventErrors.AlreadyStarted, @event.Update("t", "v", @event.StartsAt.AddDays(1), @event.StartsAt).Error);
        Assert.Equal(EventErrors.StartsInPast, @event.Update("t", "v", TestData.Now.AddMinutes(-1), TestData.Now).Error);
    }
}
