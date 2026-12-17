# Waitlist for sold-out events

When an event has no `Available` seats, a logged-in user can join a waitlist for 1-4 seats. When seats get
released (a hold expires or a reservation is cancelled), the worker reserves them for the first people in
line and gives them a short time to pay. If they don't, the seats go to the next person.

## API

- `POST /api/events/{id}/waitlist` with `{ "requestedSeats": 1-4 }`: join. `409` if seats are still
  available or you already joined.
- `GET /api/events/{id}/waitlist/me`: my active entry and position in the queue. `404` if I'm not on the list.
- `DELETE /api/events/{id}/waitlist`: leave. `409` while an offer is pending (cancel the reservation to decline).
- WebSocket `/hubs/events`, message `WaitlistOfferReceived`: pushed to the user when seats are held for them.

`GET /api/reservations/mine` returns `fromWaitlist: true` for reservations created from an offer.

## Model

`WaitlistEntry` is an aggregate: `Waiting -> Offered -> Fulfilled | Expired | Left`, or `Waiting -> Left`.

- An offer is just a normal pending `Reservation` created on the user's behalf. Paying, cancelling, the
  countdown and expiry all reuse the existing reservation flow, so the waitlist only adds a new way to
  create one. The entry creates the reservation itself (`WaitlistEntry.MakeOffer`), so an offer can't hold
  a different number of seats than requested, or seats for someone else.
- Offers hold for `Waitlist:OfferHoldDuration`, 5 minutes by default (normal holds are 10). The user didn't
  pick those seats at that moment, and every minute an ignored offer sits there, the next person waits too.
- One active (`Waiting` or `Offered`) entry per user and event, enforced by the partial unique index
  `IX_waitlist_entries_one_active_per_user_event`. Same idea as the one-pending-reservation index.
- FIFO by `JoinedAt`, with skipping. An entry asking for more seats than are free keeps its place and is
  skipped, so one request for 4 seats doesn't block everyone behind it when 1 seat is released. That's
  `WaitlistOfferPlanner`, a pure function with unit tests. Seats are handed out in row/number order.
- Users who already have a pending reservation for the event are skipped and keep their place.
- You can only join when nothing is `Available` (`Held` counts as unavailable). If seats are free, just
  buy them. Leaving and re-joining puts you at the back.

## Flow

```mermaid
sequenceDiagram
    autonumber
    participant J as ReservationExpiryService
    participant DB as PostgreSQL
    participant O as Outbox relay
    participant MQ as RabbitMQ
    participant W as WaitlistOfferConsumer
    participant E as WaitlistOfferEmailConsumer
    participant API as API (RealtimeNotificationsConsumer)
    participant U as Browser

    J->>DB: Reservation Expired, seats Available + outbox ReservationExpiredV1 (1 tx)
    O->>MQ: reservation.expired.v1
    MQ->>W: worker.waitlist-offers
    W->>DB: entry offered with this reservation? -> Expired
    W->>DB: plan FIFO offers: seats Held, new Pending reservations,<br/>entries Offered + outbox events (1 tx, xmin checked)
    O->>MQ: waitlist.offer-made.v1, reservation.created.v1
    MQ->>E: worker.waitlist-email
    E-->>U: "Seats are waiting for you" e-mail
    MQ->>API: per-instance queue
    API-->>U: SignalR WaitlistOfferReceived + SeatsChanged(Held)
    U->>DB: POST /reservations/{id}/confirm
    O->>MQ: reservation.confirmed.v1
    MQ->>W: entry -> Fulfilled
    Note over W,DB: Offer not paid: its expiry publishes<br/>ReservationExpiredV1 again, entry Expired, seats go to the next person
```

`worker.waitlist-offers` is bound to `reservation.expired.v1`, `reservation.cancelled.v1` and
`reservation.confirmed.v1`. `worker.waitlist-email` is bound to `waitlist.offer-made.v1`. It has its own
queue so an SMTP outage never delays offers (same reasoning as `worker.ticket-email`).

### Why the consumer sets `Fulfilled`, not the confirm handler

Updating the entry inside `ConfirmReservationCommandHandler` would be strongly consistent, but the
reservation code would then need to know about the waitlist, and the payment path gets more work. The
consumer already reacts to expired and cancelled, so `confirmed` is one more binding. One handler,
`ResolveWaitlistOfferCommand`, maps the reservation's final state onto the entry in all three cases.
The cost is a short window where the entry is still `Offered` after payment. The only effect is that the
user can't re-join for that moment, which I can live with.

## Concurrency

- Two worker replicas planning offers for the same event at once: every offer updates its seats (xmin)
  and its entry (xmin), and all offers of one run are saved in one transaction. The loser gets
  `DbUpdateConcurrencyException`, clears the change tracker, re-reads and plans again (up to 5 attempts,
  then the consumer retries the message). A seat or entry can't be offered twice, and FIFO holds because
  every attempt plans from fresh data.
- A normal buyer grabs a released seat before the worker offers it: that's first come, first served.
  Seats are `Available` between the release commit and the offer run (usually under a second). Whoever
  loses fails on the seat's xmin, and the worker just re-plans with what's left. Once offered, seats are
  `Held`, so nobody else can buy them.
- User leaves while an offer is being made: entry xmin again. Either the leave wins (worker re-plans
  without them) or the offer wins (leave returns `409 Waitlist.ConcurrentUpdate`, the UI reloads and
  shows the offer).
- Double click or two tabs on "join": the partial unique index raises `UniqueConstraintViolationException`,
  mapped to `409 Waitlist.AlreadyJoined`.
- Offered user creates a normal reservation at the same time: the one-pending-reservation index fails,
  the run is retried, and the user gets skipped.
- Redelivered or out-of-order messages: inbox dedup in `RabbitMqConsumer`, and both handlers are idempotent
  anyway because they read reservation and entry state from the database, not from the message.
  `ResolveOffer` returns `false` when there's nothing to change, and offers are only made from `Waiting`
  entries and `Available` seats. The offer and its reservation commit together, so an "expired" or
  "confirmed" message for an offered reservation can't be processed before the entry is `Offered`.

Why optimistic concurrency and not `SELECT ... FOR UPDATE SKIP LOCKED`? `SKIP LOCKED` is great for work
queues where any item will do (the outbox relay uses it). Here order matters: a replica skipping a locked
first entry would offer seats to the second person, and if the first replica then failed, FIFO would be
broken. xmin is already used for seats ([ADR 0002](../adr/0002-seat-concurrency.md)), keeps the
Application layer provider-neutral, and contention per event is low (one run per release), so a retry is
cheap. If contention ever got high, the next step would be a per-event `pg_advisory_xact_lock`.

When the run happens inside the consumer's inbox transaction, EF Core wraps each `SaveChanges` in a
savepoint, so a failed attempt rolls back without aborting the outer transaction.

## Known limitations

- Released seats are offered in row/number order, so a group of 3 may get seats that aren't together.
- If someone joins at the exact moment seats are released, and the join commits after the offer run read
  the queue, those seats stay `Available` until the worker's sweep (`Jobs:WaitlistSweepInterval`, 1 minute)
  finds the event and offers them. Until then a normal buyer can still take them.
- An entry isn't removed if the user buys seats directly later. They can leave the list or decline.
- Waiting entries of past events aren't cleaned up. They just never get an offer.
- The cached event list (`GET /api/events`, 30 s HybridCache) can show stale availability for a bit. The
  waitlist isn't affected: the sold-out check on the event page uses the uncached seat map, and joining
  and offer runs read seats from the database.
