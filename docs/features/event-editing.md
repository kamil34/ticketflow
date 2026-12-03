# Editing an event

An admin can change an event's title, venue and start time on the event page. Seats and prices can't be changed
here: they are part of what people paid for.

## API

`PUT /api/events/{id}` (admin) with `{ "title", "venue", "startsAt" }`: `204`. `400` for invalid input (same rules as
creating, start in the future), `409` with `Event.Cancelled`, `Event.AlreadyStarted` or `Event.ConcurrentUpdate`.

## What happens

- `Event.Update` checks the rules. If the start time or the venue changed, it raises `EventRescheduled` (a title
  fix alone doesn't); it goes through the outbox in the same transaction as the change.
- `xmin` on the event, checked against the version the admin's form was loaded with (`version` in the seat map and
  in the request): an edit from a stale form gets `409 Event.ConcurrentUpdate` instead of silently overwriting
  someone else's change. Two admins saving at the same moment: one wins, the other gets `409`.
- `RescheduleEmailConsumer` (worker) e-mails everyone who will come - holders of valid tickets (also tickets passed
  on to them) and buyers whose tickets aren't issued yet: the new date and venue, and the old
  ones. It reads the event from the database, not from the message, so two quick edits still end with the right
  e-mail; a cancelled event gets none (the cancellation e-mail is what matters). E-mail stays at-least-once: a retry
  after a failure halfway sends the batch again.
- The check-in window follows the new start time automatically; tickets stay valid.

## Caching

The seat map's layout (event header and seats) is cached for 10 minutes, in Redis and in each API replica's memory.
Removing a key reaches Redis and the local memory of one replica, not the others. So the header - title, venue,
start - is now read live together with the seat statuses and the cancellation, and only the seat layout, which
never changes, comes from the cache. The event list is invalidated by its tag and expires within 30 seconds anyway.

## Tests

- Unit: moving the event raises `EventRescheduled` with old and new values, a title fix raises nothing, and a
  cancelled or started event or a start in the past is refused.
- Integration (`EventEditTests`): admin only; the seat map shows the change at once; `EventRescheduled` is queued
  only when the event moved; invalid input and a cancelled event are refused; the e-mails go to buyers with paid
  reservations only.
- Web: the edit form for admins (not on a cancelled event), prefilled, save only with changes, reload after saving
  or after a `409`.
