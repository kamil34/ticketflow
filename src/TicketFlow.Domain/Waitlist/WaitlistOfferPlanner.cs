using TicketFlow.Domain.Events;

namespace TicketFlow.Domain.Waitlist;

public sealed record WaitlistOfferPlan(WaitlistEntry Entry, IReadOnlyList<Seat> Seats);

/// <summary>
/// Pure allocation policy: walks the queue in FIFO order (JoinedAt, then Id) and gives each entry its requested
/// number of seats while they last. An entry asking for more seats than are left is skipped - it keeps its place -
/// so one large request cannot block everybody behind it; it gets the next release that is big enough.
/// Seats are allocated in row/number order, so a group usually gets neighbouring seats.
/// </summary>
public static class WaitlistOfferPlanner
{
    public static IReadOnlyList<WaitlistOfferPlan> Plan(IEnumerable<WaitlistEntry> waiting, IEnumerable<Seat> availableSeats)
    {
        var seats = new Queue<Seat>(availableSeats
            .Where(s => s.Status == SeatStatus.Available)
            .OrderBy(s => s.Row, StringComparer.Ordinal)
            .ThenBy(s => s.Number));

        var plans = new List<WaitlistOfferPlan>();
        foreach (var entry in waiting
                     .Where(e => e.Status == WaitlistStatus.Waiting)
                     .OrderBy(e => e.JoinedAt)
                     .ThenBy(e => e.Id))
        {
            if (seats.Count == 0)
            {
                break;
            }

            if (entry.RequestedSeats > seats.Count)
            {
                continue;
            }

            var allocated = Enumerable.Range(0, entry.RequestedSeats).Select(_ => seats.Dequeue()).ToList();
            plans.Add(new WaitlistOfferPlan(entry, allocated));
        }

        return plans;
    }
}
