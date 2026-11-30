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
   in one transaction. `xmin` on the event: two admins at once, one wins, the other gets `409`. After a failed
   cancel the web page reloads the event, so the second admin sees it cancelled, with the first one's reason.
2. `EventCancellationConsumer` (worker) handles `event.cancelled.v1`. The work itself is in
   `EventCancellationProcessor`, which the reconciliation job (below) uses too:
   - closes the waitlist first, so seats released in the next step are never offered to anyone (the offer
     handler also skips cancelled events, belt and braces),
   - then takes the event's pending and confirmed reservations and handles **each one in its own scope and
     transaction**: pending ones are cancelled, confirmed ones refunded (`Reservation.Refund`).
3. `ReservationRefunded` goes through the outbox to two queues: `worker.refund-payment` (Stripe refund) and
   `worker.refund-email`. Separate queues, so an SMTP outage never delays the money. Once Stripe accepts the
   refund, `RefundPaymentCommand` sets `RefundIssuedAt` on the reservation, and later attempts do nothing. If
   saving it fails, the next attempt sends the same request with the same key and gets the same refund back.

### Why per reservation, and why no inbox here

A big event has hundreds of reservations, and some buyers are paying or cancelling while the admin presses the
button. One transaction for all of them would be rolled back by a single conflict. Per reservation, a conflict
(`xmin`) costs one reservation: the consumer finishes the rest and then throws, the base class retries the
message, and the retry only finds the reservations that are still active. If the retries run out (three attempts,
then the DLQ), the reconciliation job finishes what's left.

The consumer has no inbox row on purpose: the work is "whatever is still active for a cancelled event", read from
the database. Running it twice is harmless, and an inbox row would actually be wrong here - it would mark the
message done even when some reservations still need a retry.

### Safety net: reconciliation job

A message is retried only a few times before it goes to the DLQ, and Stripe, the database or the worker itself can
be down for longer than that. For seats and money that isn't enough, so `CancellationReconciliationService`
(worker) checks every `Reconciliation:Interval` (1 minute by default) for cancellation work that should be done by
now, up to 50 of each kind per run:

- **Cancelled events with something still active**: pending or confirmed reservations, waiting or offered waitlist
  entries. The job runs `EventCancellationProcessor` for them, the same code as the consumer.
- **Refunds that never reached Stripe**: refunded reservations with a `PaymentId` but no `RefundIssuedAt`. The job
  runs `RefundPaymentCommand` again, with the same idempotency key. If Stripe answers `charge_already_refunded`
  (for example a retry after it dropped the key, which it keeps for 24 hours), the money is already back and that
  counts as done.

Only work older than `Reconciliation:Grace` (2 minutes by default) is picked up, so the message-driven path gets a
head start, and when the two do meet, nothing happens twice. One failing item (Stripe still down, say) is logged and
doesn't stop the others; it's tried again on the next run. A partial index, `IX_reservations_refund_not_issued`
(refunded and `RefundIssuedAt` null), backs the refund query and only holds the few rows still waiting. The job
covers seats and money only: a refund e-mail whose message ends up in the DLQ is not sent again.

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
  Also the reconciliation job finishing a cancellation whose message was lost.
- Integration (`PaymentTests`): refund through Stripe after the cancellation (fake gateway, real signatures), a
  payment that arrives after the cancellation, and a lost refund message: the reconciliation job sends the refund
  exactly once and records `RefundIssuedAt`.
- Web: the cancelled banner (on load and pushed by the hub), the cancel form for admins only, the event reloaded
  after a failed cancel (another admin was first), and a refunded reservation without tickets.
- E2E (`event-cancel.spec.ts`): customer pays, admin cancels in the UI, the worker refunds through RabbitMQ and the
  customer's reservation turns "Zwrócona" without a reload.
