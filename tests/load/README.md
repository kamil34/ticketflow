# Load tests (k6)

Two scripts:

- `reserve-same-seat.js`: 200 users (one account per VU, `per-vu-iterations`) call `POST /api/reservations`
  for the same seat at once. Thresholds require exactly one `201` and all the others `409`. No `500`, no
  double booking.
- `browse.js`: read throughput. Ramping VUs list events and open seat maps. Thresholds are `p(95) < 300 ms`
  per endpoint and under 1% errors.

## 1. Start the stack with a higher auth rate limit

`setup()` in `reserve-same-seat.js` registers one account per VU from a single IP, but the auth endpoints
allow only 20 requests a minute per IP by default. Raise it through `.env` or inline:

```bash
AUTH_RATE_LIMIT_PER_MINUTE=10000 docker compose up --build -d
```

`docker-compose.yml` maps it to `RateLimiting__AuthPerMinute` on the API. The reservation limit (10 per
10 s per user) doesn't need changing since every VU has its own account.

## 2. Run k6

With k6 installed:

```bash
k6 run tests/load/reserve-same-seat.js                       # USERS=200 by default
k6 run -e USERS=500 tests/load/reserve-same-seat.js
k6 run -e VUS=100 -e DURATION=2m tests/load/browse.js
```

Or with Docker, no install. On macOS and Windows the container reaches the host through
`host.docker.internal`:

```bash
docker run --rm -i -e BASE_URL=http://host.docker.internal:8080 grafana/k6 run - < tests/load/reserve-same-seat.js
docker run --rm -i -e BASE_URL=http://host.docker.internal:8080 grafana/k6 run - < tests/load/browse.js
```

On Linux use `--network host` and the default `BASE_URL`.

`BASE_URL` defaults to `http://localhost:8080` (nginx in the web container, which proxies `/api`). Use
`http://localhost:5080` to hit the API directly. The script creates a fresh event as the seeded admin
(override with `ADMIN_EMAIL` / `ADMIN_PASSWORD`), so you can rerun it without cleaning up.

A passing contention run ends with all thresholds green (k6 exits non-zero otherwise) and counters like:

```
✓ reservations_created............: 1
✓ reservations_conflict...........: 199
✓ reservations_unexpected_status..: 0
```

## Results (local run, MacBook with 8 GB RAM, whole stack in Docker Compose)

- `reserve-same-seat.js`, 200 users, 1 seat: 1 x 201, 199 x 409, 0 errors, p95 480 ms.
- `reserve-same-seat.js`, 500 users, 1 seat: 1 x 201, 499 x 409, 0 errors, p95 256 ms.
- `browse.js`, 30 VUs, 30 s: 5 086 requests, 0 % failed, p95 under 7 ms.

The first contention run found a real bug. Under the burst, API and Worker together opened more connections
than PostgreSQL's `max_connections` (100), and 2 requests failed with `53300 too many clients`. I fixed it by
giving each process an explicit `Maximum Pool Size`, so requests wait for a pooled connection instead.
