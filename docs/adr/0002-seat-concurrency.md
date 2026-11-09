# ADR 0002: Seats as aggregates with optimistic concurrency (xmin)

Status: accepted

## Problem
The main business risk is selling one seat twice when lots of people click it at the same moment
(a popular concert, the minute a sale opens). I looked at three options:

- Pessimistic lock (`SELECT ... FOR UPDATE`). Easy to reason about, but locks are held for the whole
  request and picking several seats risks deadlocks.
- Distributed lock in Redis. Extra infrastructure, and I'd still want a database-level safety net.
- Optimistic concurrency per seat. No locks, conflicts are cheap, but the loser gets a 409 and has to
  pick again.

## Decision
Optimistic concurrency. Each `Seat` is its own aggregate and PostgreSQL's `xmin` system column is its
concurrency token (`IsRowVersion()` in Npgsql). For the slower request, `UPDATE ... WHERE xmin = @original`
touches 0 rows, EF Core throws `DbUpdateConcurrencyException` and the API answers `409 Conflict`.

Seats are sorted before they're held so the order of updates is always the same. `Reservation` uses
`xmin` too, which means "confirm" and "expire" can't both win when they race.

## Consequences
- `ReservationTests.Reserve_SameSeatConcurrently_ExactlyOneUserWins` covers it: 8 parallel users on a
  real PostgreSQL, one winner.
- A reservation and its seats are saved in one transaction. That bends the "one aggregate per
  transaction" rule on purpose, because a double booking that is only eventually fixed isn't acceptable.
