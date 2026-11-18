# Caching: HybridCache + Redis

## Setup

`HybridCache` (`Microsoft.Extensions.Caching.Hybrid`) is a two-level cache behind one API:

- L1 is in-process memory on each API replica. Always on.
- L2 is Redis (`Microsoft.Extensions.Caching.StackExchangeRedis`), shared by all replicas. It's only enabled
  when `ConnectionStrings:Redis` is set (Docker Compose, Kubernetes, `appsettings.Development.json`). Without
  it, like in the integration tests or when running from the IDE without Redis, the app uses L1 only and
  needs no code changes.

HybridCache also does stampede protection: when an entry expires under load, concurrent requests for the
same key run the query once and the rest wait for that result.

Application only uses the abstract `HybridCache` class (from `Microsoft.Extensions.Caching.Abstractions`).
Redis, the connection multiplexer and the health check live in `Infrastructure/Caching`.

## What's cached

- `GET /api/events` browse pages (no search term): 30 s TTL. Done by the `CachingQueryHandler<TQuery, TResponse>`
  decorator for queries that implement `ICachedQuery`. Tag `events`, removed when an admin creates an event.
- Event header and seat layout (id, row, number, price) for `GET /api/events/{id}/seats`: 10 min, inside
  `GetEventSeatMapQueryHandler`. No invalidation, because events and layouts can't change after creation.
- Seat statuses: not cached. Read from PostgreSQL on every request (two columns, no join).

The decorator is applied by convention in `AddApplication()`. Endpoints still inject
`IQueryHandler<GetEventsQuery, ...>` and the handler has no caching code. `Result` errors are never cached,
and neither is "not found" for a seat map. Otherwise probing random IDs would fill the cache.

Searches aren't cached. Browse pages carry nearly all the traffic. Search terms are an unbounded,
user-controlled key space with a low hit rate, so caching them costs memory and gives anyone a cheap way
to flood the cache.

## Why seat statuses aren't cached

During a sale, statuses change several times a second, and the seat map is what people act on. A status
that's a few seconds stale shows seats that are already gone, people click them and collect `409`s.
SignalR pushes changes to the open page, but the snapshot loaded right after subscribing has to be current
or those deltas are applied to the wrong base. Correctness wins here. The expensive, unchanging part (event
header and the layout of hundreds of seats) is cached, the cheap, changing part isn't.

## Availability counts on the list: TTL instead of invalidation

The list shows "X of Y seats available". I considered two options:

1. Have `RealtimeNotificationsConsumer`, which already receives every `reservation.*.v1` on every replica,
   call `RemoveByTagAsync("events")`.
2. Accept up to 30 s of staleness.

I went with 2. Reservation events come fastest exactly when the cache matters. With option 1 a popular sale
would clear the list several times per second and the hit rate would drop to about zero at the worst
moment. On the list the count is a hint ("is it worth clicking?"), not a promise. The seat map is live and
the database enforces correctness (409). Thirty seconds of lag on a hint is fine.

New events are invalidated immediately though, since an admin who just created one expects to see it.

### Several replicas

`RemoveByTagAsync` takes effect right away in the L1 of the replica that handled the request and records
the invalidation in Redis. HybridCache has no backplane yet, so other replicas may serve their L1 copy until
its TTL (30 s at most) runs out. Fine for this data. If it weren't, I'd publish an `event.created.v1`
message and invalidate in the per-replica realtime consumer, or shorten `LocalCacheExpiration`.

## Operations

- Redis is only a cache. Compose and Kubernetes run it with no persistence (`--save "" --appendonly no`),
  `maxmemory 128mb` and `allkeys-lru`.
- Redis outage: the multiplexer uses `AbortOnConnectFail=false` (the app starts without Redis and keeps
  reconnecting) and `BacklogPolicy.FailFast` (while disconnected, calls fail right away instead of queueing,
  and HybridCache falls back to L1 and the database).
- Health check: `redis` is part of `/health/ready` with failure status Degraded, not Unhealthy. Degraded
  still returns HTTP 200, so it shows in the report but Kubernetes doesn't pull every API pod out of
  rotation. A cache outage should make the API slower, not unavailable.
- Serialization is System.Text.Json (the HybridCache default). The cached DTOs are sealed records marked
  `[ImmutableObject(true)]`, so L1 hands out the same instance instead of deserializing a copy on every hit.
