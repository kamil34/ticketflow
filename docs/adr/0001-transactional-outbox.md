# ADR 0001: Transactional outbox for integration events

Status: accepted

## Problem
Confirming a reservation has to do two things: commit the new state to PostgreSQL and publish
`ReservationConfirmedV1` to RabbitMQ so the worker can issue tickets. If I do both directly, one can
succeed without the other. Commit works and publish fails: no tickets. Publish works and the commit
rolls back: tickets for a purchase that doesn't exist.

## What I did
- Aggregates raise domain events. A `SaveChangesInterceptor` turns them into versioned integration
  contracts and inserts them into `outbox_messages` in the same transaction as the business change.
- The worker's `OutboxProcessor` relays the table to RabbitMQ. It claims rows with
  `FOR UPDATE SKIP LOCKED`, so several worker replicas never publish the same row at once.
- Publisher confirms are on. A row is marked processed only after the broker acked it.
- That makes delivery at-least-once, so consumers dedupe with an inbox table
  (`inbox_processed_messages`, primary key = message id + consumer), written in the same transaction
  as their side effects.

## What you get and what you don't
- A crash after publishing but before marking the row processed means the message goes out again.
  That's the at-least-once part.
- No global ordering. With several relays and retried rows, messages can arrive out of order, so
  consumers never rely on order. Ticket issuing, for example, re-reads the reservation state.
- Database side effects in consumers are effectively exactly-once thanks to the inbox. Things outside
  the DB (the e-mail) stay at-least-once. A rare duplicate e-mail is fine with me.
- The publisher also declares the exchanges, durable queues and bindings, so a message published
  before any consumer has started is queued and not dropped.

## Trade-offs
- Consumers must be idempotent. They are, through the inbox plus domain guards like
  `Reservation.MarkTicketsIssued`.
- Up to about 0.5 s of extra latency because the relay polls. PostgreSQL `LISTEN/NOTIFY` could fix that.
- The outbox table only grows. In production I'd add a job that deletes processed rows older than N days.
