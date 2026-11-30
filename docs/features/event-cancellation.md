# Event cancellation

An admin can call an event off with a reason. From that moment nobody can reserve, pay, join the waitlist or get
through the gate. What happens to existing reservations is done by the worker, asynchronously:

| Before | After |
|---|---|
| Pending reservation | Cancelled, seats released, its Stripe checkout closed |
| Paid reservation | Refunded: money back through Stripe (simulated payments: nothing to send), e-mail to the buyer, tickets invalid |
| Waitlist entry (waiting or offered) | Closed as `EventCancelled` |

## API

- `POST /api/events/{id}/cancel` (admin) with `{ "reason": "..." }` (1-500 chars): `204`. `409` if it's already
  cancelled or has started.
- `GET /api/events/{id}/seats` returns `status` (`Scheduled` | `Cancelled`) and `cancellationReason`. Read live
  together with the seat statuses, not from the cached layout, so every API replica shows it at once.
- Cancelled events disappear from `GET /api/events` and from the check-in event list.
- Reserve, confirm, checkout and join waitlist answer `409 Event.Cancelled`. Check-in of a ticket of a cancelled
  event answers `409 Event.Cancelled`.
- WebSocket `/hubs/events`, message `EventCancelled` `{ eventId, reason }` to everyone watching the seat map; buyers
  get `ReservationChanged` with status `Refunded`.

## How it works

1. `Event.Cancel(reason)` records the decision and raises `EventCancelled`. The API saves it with the outbox row
   in one transaction. `xmin` on the event: two admins at once, one wins, the other gets `409`.
2. `EventCancellationConsumer` (worker) handles `event.cancelled.v1`:
   - closes the waitlist first, so seats released in the next step are never offered to anyone (the offer
     handler also skips cancelled events, belt and braces),
   - then takes the event's pending and confirmed reservations and handles **each one in its own scope and
     transaction**: pending ones are cancelled, confirmed ones refunded (`Reservation.Refund`).
3. `ReservationRefunded` goes through the outbox to two queues: `worker.refund-payment` (Stripe refund) and
   `worker.refund-email`. Separate queues, so an SMTP outage never delays the money.

### Why per reservation, and why no inbox here

A big event has hundreds of reservations, and some buyers are paying or cancelling while the admin presses the
button. One transaction for all of them would be rolled back by a single conflict. Per reservation, a conflict
(`xmin`) costs one reservation: the consumer finishes the rest and then throws, the base class retries the
message, and the retry only finds the reservations that are still active.

The consumer has no inbox row on purpose: the work is "whatever is still active for a cancelled event", read from
the database. Running it twice is harmless, and an inbox row would actually be wrong here - it would mark the
message done even when some reservations still need a retry.

### Races that are handled

- **User pays while the event is being cancelled.** Simulated confirm and Stripe checkout check the event first
  (`409 Event.Cancelled`). A Stripe payment that still arrives is refunded by the webhook handler, same key as any
  other refund of that checkout (`refund-<session id>`), so it can't be refunded twice.
- **Payment confirmed just before the cancellation, tickets not issued yet.** `ReservationConfirmed` may still be
  in the queue when the reservation is refunded. Ticket issuing and the ticket e-mail skip refunded reservations
  instead of failing into the DLQ.
- **An offered waitlist entry.** It's closed as `EventCancelled` together with the waiting ones; when its pending
  reservation is cancelled a moment later, resolving the offer finds nothing to change.

## Tests

- Unit: `Event.Cancel` rules and event, reservation on a cancelled event, `Reservation.Refund`, waitlist join and
  close.
- Integration (`EventCancellationTests`, real PostgreSQL): admin only, list/seat map/reservation behaviour, and the
  worker steps on one event with a pending reservation, a paid one with a ticket and a waitlist entry - including
  running them twice, the gate rejecting the ticket, no waitlist offers, and ticket issuing skipped after a refund.
- Integration (`PaymentTests`): refund through Stripe after the cancellation (fake gateway, real signatures), and a
  payment that arrives after the cancellation.
- E2E (`event-cancel.spec.ts`): customer pays, admin cancels in the UI, the worker refunds through RabbitMQ and the
  customer's reservation turns "Zwrócona" without a reload.
