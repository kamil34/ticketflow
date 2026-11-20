using TicketFlow.Domain.Reservations;
using TicketFlow.Domain.Waitlist;

namespace TicketFlow.UnitTests.Domain;

public class WaitlistOfferPlannerTests
{
    [Fact]
    public void Plan_ServesQueueInJoinOrder()
    {
        var (@event, seats) = TestData.CreateEvent(rows: 1, seatsPerRow: 3);
        var second = WaitlistEntryTests.CreateEntry(1, @event, TestData.Now.AddMinutes(2));
        var first = WaitlistEntryTests.CreateEntry(1, @event, TestData.Now.AddMinutes(1));

        var plans = WaitlistOfferPlanner.Plan([second, first], [seats[2]]);

        var plan = Assert.Single(plans);
        Assert.Same(first, plan.Entry);
        Assert.Equal(seats[2].Id, Assert.Single(plan.Seats).Id);
    }

    [Fact]
    public void Plan_SkipsEntriesThatDoNotFit_ButKeepsServingSmallerOnes()
    {
        var (@event, seats) = TestData.CreateEvent(rows: 1, seatsPerRow: 5);
        var wantsFour = WaitlistEntryTests.CreateEntry(4, @event, TestData.Now.AddMinutes(1));
        var wantsTwo = WaitlistEntryTests.CreateEntry(2, @event, TestData.Now.AddMinutes(2));
        var wantsOne = WaitlistEntryTests.CreateEntry(1, @event, TestData.Now.AddMinutes(3));

        var plans = WaitlistOfferPlanner.Plan([wantsFour, wantsTwo, wantsOne], seats.Take(3));

        Assert.Equal([wantsTwo, wantsOne], plans.Select(p => p.Entry));
        Assert.Equal(seats.Take(2).Select(s => s.Id), plans[0].Seats.Select(s => s.Id)); // neighbouring seats, in order
        Assert.Equal(seats[2].Id, Assert.Single(plans[1].Seats).Id);
    }

    [Fact]
    public void Plan_NeverAllocatesASeatTwiceOrANonAvailableSeat()
    {
        var (@event, seats) = TestData.CreateEvent(rows: 1, seatsPerRow: 4);
        Reservation.Create(Guid.NewGuid(), @event, [seats[0]], TestData.Now, TestData.Hold); // seat 1 is held
        var entries = Enumerable.Range(0, 5).Select(i => WaitlistEntryTests.CreateEntry(1, @event, TestData.Now.AddSeconds(i))).ToList();

        var plans = WaitlistOfferPlanner.Plan(entries, seats);

        var allocated = plans.SelectMany(p => p.Seats).Select(s => s.Id).ToList();
        Assert.Equal(3, allocated.Count);
        Assert.Equal(allocated.Count, allocated.Distinct().Count());
        Assert.DoesNotContain(seats[0].Id, allocated);
        Assert.Equal(entries.Take(3), plans.Select(p => p.Entry));
    }

    [Fact]
    public void Plan_IgnoresEntriesThatAreNotWaiting()
    {
        var (@event, seats) = TestData.CreateEvent(rows: 1, seatsPerRow: 2);
        var left = WaitlistEntryTests.CreateEntry(1, @event, TestData.Now);
        left.Leave(TestData.Now);
        var waiting = WaitlistEntryTests.CreateEntry(1, @event, TestData.Now.AddMinutes(1));

        var plans = WaitlistOfferPlanner.Plan([left, waiting], seats);

        Assert.Same(waiting, Assert.Single(plans).Entry);
    }
}
