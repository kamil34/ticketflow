# Admin sales dashboard

Admins get a sales overview of upcoming events and of the ones that started in the last 30 days (cancelled ones
included), and a detail page per event.

## API

- `GET /api/admin/sales` (admin): per event `totalSeats`, `soldSeats`, `revenue` and `checkedIn`, plus title,
  venue, start and status. Upcoming events first (soonest first), then the past ones (most recent first).
- `GET /api/admin/events/{id}/sales` (admin): seats by status (sold, held, available), `revenue` (paid and not
  refunded), `refunded`, reservations by status, check-ins, people waiting on the waitlist, and `salesByDay`: seats
  and money per UTC day of payment. `404` for an unknown event.

## Where the numbers come from

- **Overview: in SQL, one round trip.** Seats, sold seats, their value and check-ins are counted by subqueries on
  the `seats` and `tickets` tables. A sold seat always belongs to a paid reservation, so the prices of the sold seats
  add up to the revenue without touching the reservations. A cancelled event shows `0` revenue: its paid reservations
  are refunded (event cancellations are the only way money goes back).
- **Detail: counts in SQL, money in memory.** Reservations per status and seats per status are `GROUP BY` queries.
  The prices, though, live in the reservation's seat snapshot (a `jsonb` column), so revenue, refunds and the sales per
  day are added up in memory from the paid reservations of that one event - at most a few thousand rows.
- **Not cached.** Admins look at it rarely and expect live numbers; the hot path (the public event list) is the one
  behind HybridCache.

## Tests

- Integration (`AdminSalesTests`, real PostgreSQL): customers get `403`, unknown event `404`; an event with a paid
  reservation (one ticket scanned at the gate) and a pending one gives the right seats, money, statuses, check-ins
  and one day of sales, in the detail and in the overview; a cancelled event shows the refund and no revenue.
- Web: the overview list and the detail page (tiles, status breakdown, the sales-per-day chart and its empty state,
  a cancelled event with its reason), and the nav link only for admins.
