# ADR 0005: Delayed retries through TTL queues

Status: accepted

## Problem
When a handler threw, `RabbitMqConsumer` made three quick attempts in the process, 0.4 s and 0.8 s apart, and
then sent the message to its dead-letter queue. That covers a deadlock or a quick failover, but a restart of
PostgreSQL or the SMTP server, or a short Stripe outage, takes longer than a second or two. Every message that
failed during such a restart ended up in a DLQ and stayed there until someone moved it back by hand.

## What I did
- The quick attempts stay. When all three fail, the consumer publishes a copy of the message to a retry tier and
  acks the original. The copy comes back to the same queue after the tier's delay: 5 s, then 30 s, 2 min and
  10 min. The delays are configurable as `RabbitMq:RetryDelays`, and a configured list replaces the defaults.
- A tier is a fanout exchange plus a queue, both named after the delay (`ticketflow.retry.5s`, `.30s`, `.120s`,
  `.600s`) and shared by all queues. The tier queue has `x-message-ttl` and dead-letters to the default exchange.
  The delay is in the name because a queue's arguments are fixed once it exists (declaring it again with another
  TTL fails), so a new delay simply gets a new queue.
- The copy is published with the consumer's queue name as its routing key. The fanout exchange ignores it, but
  the message keeps it, so when the TTL runs out the default exchange delivers it to the queue of that name, the
  one it came from.
- Since a retried message arrives with the queue name as its routing key, the event's own routing key (it tells
  the consumer the message type) travels in the `x-original-routing-key` header, and the number of delayed
  retries so far in `x-retry-attempt`. Message id, content type and the other headers are copied, `traceparent`
  too, so a retry stays in the original trace. Broker headers (`x-death`, `x-first-death-*`, ...) are not, the
  broker maintains them itself.
- A message can't get lost on its way to a tier. The copy goes out on the consumer's own channel with publisher
  confirms, and the original is acked only after the broker confirmed the copy. If the process dies in between,
  the original is redelivered and the copy still comes back later. That's a duplicate like any other, and
  consumers already handle those (the inbox, ADR 0001).
- Every delivery, retried or not, gets the three quick attempts. After the last tier the message goes to
  `<queue>.dlq` as before, with `x-retry-attempt` saying how many delayed retries it had. With the defaults, a
  message that keeps failing is tried 15 times before it gets there.
- Poison messages (`PoisonMessageException`, unknown type, malformed JSON) still go to the DLQ at once, without
  retries. Messages on per-instance queues (live SignalR notifications) get no delayed retries and are dropped
  after the quick attempts, as before: a UI notification that arrives minutes late is useless.

## Other options I looked at
- One retry queue where each message carries its own expiration. RabbitMQ only expires messages at the head of
  a queue, so a message waiting 10 minutes would hold back a 5 s one behind it. In a tier every message has the
  same TTL, so the head is always the first to expire.
- The delayed message exchange plugin. One exchange instead of four tiers, but it isn't in the stock RabbitMQ
  image or on every managed broker, and it's one more moving part to install and upgrade.
- Longer waits inside the consumer (`Task.Delay` between attempts). A waiting message holds a prefetch slot the
  whole time, so ten failing messages stall the consumer, and the schedule lives only in memory, so a restart
  starts it over.
- Retrying through the outbox. Wrong layer: the outbox is for publishing together with a business change, and
  consumers would need a table and a poller of their own. It also can't help when PostgreSQL is what's down.

## What you get and what you don't
- A dependency can be down for about 13 minutes (5 s + 30 s + 2 min + 10 min, plus the quick attempts) and the
  message still gets handled. After that it's in the DLQ, as before.
- Beyond that window, the reconciliation job still finishes event cancellations and refunds
  ([event cancellation](../features/event-cancellation.md)). Other messages, a ticket e-mail say, wait in the
  DLQ for someone to move them back.
- No ordering. A retried message comes back behind newer ones. Order was never guaranteed (ADR 0001), and
  consumers don't rely on it.

## Trade-offs
- Four more exchanges and queues on the broker, and a message waiting for its retry sits in one of them, not in
  its own queue. Changing the delays adds new tiers and leaves the old ones behind: whatever is still in them
  comes back as usual, and then they can be deleted by hand.
- The way back from a tier is the broker's own dead-lettering, which for classic queues isn't confirmed
  internally: if the target queue can't take the message at that moment, it's lost. Here the broker is a single
  node, where the target queue is always there. On a cluster I'd make the tiers quorum queues with at-least-once
  dead-lettering.

## Tests
- Unit (`MessageRetryHeadersTests`): headers read the way the broker delivers them (strings as byte arrays,
  numbers possibly as `long`), broker headers not copied to the retry, tier names, and configured delays
  replacing the defaults.
- Integration (`MessagingTests`, real RabbitMQ through Testcontainers, tiers of 1 s and 2 s): a handler that
  fails for a while gets a delayed retry and then handles the message, its type found through the original
  routing key. A handler that keeps failing goes through every tier and ends up in the DLQ with
  `x-retry-attempt` = 2.
