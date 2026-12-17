# TicketFlow

[![CI](https://github.com/kamil34/ticketflow/actions/workflows/ci.yml/badge.svg)](https://github.com/kamil34/ticketflow/actions/workflows/ci.yml)
[![CodeQL](https://github.com/kamil34/ticketflow/actions/workflows/codeql.yml/badge.svg)](https://github.com/kamil34/ticketflow/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A real-time seat reservation app for events. C# / .NET 10, ASP.NET Core, EF Core, PostgreSQL, RabbitMQ,
SignalR, React + TypeScript, Docker and Kubernetes.

You browse events, pick seats on a live seat map, hold them for 10 minutes and pay (simulated, or Stripe Checkout in test mode). A background
worker issues the tickets and e-mails them. Every seat change is pushed to all open browsers.

| Live seat map | My reservations |
|---|---|
| ![Seat map with held, sold and selected seats](docs/screenshots/seat-map.png) | ![Pending reservation with countdown and issued tickets](docs/screenshots/reservations.png) |

| Upcoming events | Admin: create event with live hall preview |
|---|---|
| ![Upcoming events](docs/screenshots/events.png) | ![Admin create event form](docs/screenshots/admin-create-event.png) |

I picked ticketing because it can't be done as plain CRUD. Some of the problems it forced me to solve:

- Two users click the same seat at the same moment. Optimistic concurrency on PostgreSQL `xmin`, the loser gets `409` ([ADR 0002](docs/adr/0002-seat-concurrency.md)).
- DB write and broker publish must not drift apart. Transactional outbox with a relay using `FOR UPDATE SKIP LOCKED` ([ADR 0001](docs/adr/0001-transactional-outbox.md)).
- Messages can arrive twice. Inbox table for idempotent consumers, publisher confirms, delayed retries (5 s, 30 s, 2 min, 10 min) and then dead-letter queues ([ADR 0005](docs/adr/0005-delayed-retries.md)).
- A lost response must not mean a second reservation. `Idempotency-Key` on reserve and pay: a repeat gets the first response back, claimed with `INSERT ... ON CONFLICT` so parallel repeats can't both run ([details](docs/features/idempotency-keys.md)).
- Unpaid holds have to free their seats. A `BackgroundService` with `PeriodicTimer` expires them.
- The seat map has to update across several API replicas. SignalR hub fed by a per-instance RabbitMQ queue, so no sticky sessions.
- One pending reservation per user and event, even with double clicks or two tabs. A partial unique index in PostgreSQL, mapped to `409`.
- Bots and credential stuffing. ASP.NET Core rate limiting per user and per IP, plus a limit of wrong passwords per account for guesses that come from many addresses ([details](docs/features/login-throttling.md)).
- A stolen token shouldn't mean a stolen account. 15 min access token kept in memory, rotating refresh token in an `httpOnly` `SameSite=Strict` cookie (hashed in the DB), and reuse detection that revokes the whole token family ([details](docs/features/auth-refresh-tokens.md)).
- Forgotten passwords. Reset link by e-mail with a one-time token that only the worker ever sees in plain text (the database keeps a hash), the same answer for unknown accounts, and every session ended after the reset ([details](docs/features/password-reset.md)).
- Hot read endpoints. HybridCache (memory L1 + Redis L2) with stampede protection and tag invalidation. Seat statuses are never cached on purpose ([details](docs/features/caching.md)).
- Testing messaging for real. Integration tests against a real RabbitMQ (Testcontainers): relay to consumer, duplicate delivery, delayed retries, poison message to DLQ.
- Proof under load. k6 with 500 users on one seat gives exactly 1 sale, 499 x `409` and 0 errors ([results](tests/load/README.md#results-local-run-macbook-with-8-gb-ram-whole-stack-in-docker-compose)).
- Forged QR tickets, or one ticket scanned at two gates at once. HMAC-signed compact QR token plus `xmin` on the ticket, so exactly one gate lets it in ([details](docs/features/qr-check-in.md)).
- Paying through an external provider. Stripe Checkout where only a signature-verified webhook confirms, one checkout per reservation, and an automatic refund when a payment lands after the seats were released ([details](docs/features/payments.md)).
- An organiser calls an event off. Pending reservations are cancelled, paid ones refunded and the waitlist closed by the worker, one reservation per transaction so a buyer paying at that very second can't roll back the rest, and a reconciliation job finishes whatever a lost message left undone ([details](docs/features/event-cancellation.md)).
- Sold-out events. A waitlist where released seats are offered FIFO as time-limited reservations, with `xmin` on seats and entries so two worker replicas never double-offer ([docs](docs/features/waitlist.md)).
- Who changed what. An audit log written in the same transaction as the change, and append-only in PostgreSQL itself: a trigger refuses edits, and the app connects with an account that can only read and add rows ([audit log](docs/features/audit-log.md), [database account](docs/features/database-account.md)).
- An account taken over without the owner noticing. A list of signed-in devices with sign-out per device, an e-mail on a sign-in from a new browser and on every password change, sessions capped at 30 days, and sign-out in one tab signing out the others ([details](docs/features/auth-refresh-tokens.md)).
- Giving a ticket to a friend. The friend gets a new ticket and QR code and the old one stops working at the gate; only to accounts whose owner confirmed the e-mail address ([transfer](docs/features/ticket-transfer.md), [confirmation](docs/features/email-verification.md)).
- Personal data. Users download everything stored about them as one file, or delete the account: personal data goes, the venue's books stay, and the deletion can't race with a ticket being passed on ([details](docs/features/account-deletion.md)).
- Not just for mouse users. The seat map works with the keyboard and screen readers, with live announcements of seat changes (WCAG 2.2 AA).

## Where to look in the code

If you have five minutes, these are the places I'd open:

- Two people, one seat: [Reservation.cs](src/TicketFlow.Domain/Reservations/Reservation.cs) and
  [CreateReservation.cs](src/TicketFlow.Application/Reservations/CreateReservation.cs), with the test that fires parallel
  requests at one seat in [ReservationTests.cs](tests/TicketFlow.IntegrationTests/ReservationTests.cs)
  (`Reserve_SameSeatConcurrently_ExactlyOneUserWins`).
- Outbox and messaging: [DomainEventsToOutboxInterceptor.cs](src/TicketFlow.Infrastructure/Outbox/DomainEventsToOutboxInterceptor.cs),
  [OutboxProcessor.cs](src/TicketFlow.Infrastructure/Outbox/OutboxProcessor.cs) and the consumer base with inbox and retries,
  [RabbitMqConsumer.cs](src/TicketFlow.Infrastructure/Messaging/RabbitMqConsumer.cs), tested against a real broker in
  [MessagingTests.cs](tests/TicketFlow.IntegrationTests/Messaging/MessagingTests.cs).
- Sessions: refresh token rotation with reuse detection in [RefreshTokens.cs](src/TicketFlow.Application/Auth/RefreshTokens.cs).
- Repeated requests: the `Idempotency-Key` middleware in [Idempotency.cs](src/TicketFlow.Api/Common/Idempotency.cs).
- Least privilege in the database: [DatabaseAppUser.cs](src/TicketFlow.Infrastructure/Persistence/DatabaseAppUser.cs).
- Layering rules that fail the build: [tests/TicketFlow.ArchitectureTests](tests/TicketFlow.ArchitectureTests).
- The live seat map in the browser: [EventPage.tsx](web/src/pages/EventPage.tsx).

## Status

Working end to end and covered by unit, integration, architecture and browser tests that run in CI. I'm still adding
to it; the "Not done" and "Limits" notes in [docs/features](docs/features) are the next steps, not missing pieces of what's described here.

## Architecture

```mermaid
flowchart LR
    Web[React + TS<br/>SPA] -- REST /api --> API
    Web <-- WebSocket /hubs --> API
    subgraph API[TicketFlow.Api]
      EP[Minimal API endpoints] --> H[Command / Query handlers]
      Hub[SignalR hub]
      RC[Realtime consumer]
    end
    H -- "EF Core (1 transaction):<br/>state + outbox row" --> PG[(PostgreSQL)]
    subgraph Worker[TicketFlow.Worker]
      OR[Outbox relay]
      EX[Reservation expiry job]
      TI[Ticket issuance consumer]
      EM[E-mail consumer]
    end
    PG --> OR -- publish + confirm --> MQ{{RabbitMQ<br/>topic exchange}}
    EX --> PG
    MQ -- reservation.confirmed --> TI --> PG
    MQ -- tickets.issued --> EM --> SMTP[(Mailpit / SMTP)]
    MQ -- "reservation.* / tickets.*" --> RC --> Hub
```

Clean Architecture, dependencies point inwards:

```
src/
  TicketFlow.Domain          Aggregates (Event, Seat, Reservation, Ticket, User), domain events, Result pattern. No dependencies.
  TicketFlow.Application     Use cases (CQRS handlers), FluentValidation validators, abstractions.
  TicketFlow.Contracts       Versioned integration events shared over RabbitMQ (ReservationConfirmedV1, ...).
  TicketFlow.Infrastructure  EF Core + Npgsql, migrations, outbox/inbox, RabbitMQ publisher & consumer base, SMTP, health checks.
  TicketFlow.Api             Minimal API, JWT auth, SignalR, OpenAPI (Scalar), ProblemDetails, rate limiting.
  TicketFlow.Worker          Worker Service: outbox relay (LISTEN/NOTIFY), expiry, retention, cancellation reconciliation and [event reminder](docs/features/event-reminders.md) jobs, message consumers.
tests/
  TicketFlow.UnitTests         xUnit, domain rules and message contracts.
  TicketFlow.IntegrationTests  xUnit + WebApplicationFactory + Testcontainers (real PostgreSQL), incl. a concurrency test;
                               messaging tests against a real RabbitMQ (outbox -> broker -> Worker consumer, inbox, delayed retries, DLQ).
  TicketFlow.ArchitectureTests  ArchUnitNET rules for layering and conventions (ADR 0004).
  load/                        k6 scripts: same-seat contention (exactly one 201) and read throughput.
e2e/                         Playwright E2E tests (purchase, real-time seat map, conflicts, admin) against docker compose, see e2e/README.md.
web/                         React 19 + TypeScript + Vite, SignalR client.
deploy/k8s/                  Kubernetes manifests (Kustomize): Deployments, probes, migration Job, Ingress.
deploy/azure/                Bicep for Azure Container Apps + manual deploy workflow.
docs/adr/                    Architecture Decision Records.
docs/features/               Longer write-ups of individual features.
```

### Reservation lifecycle

```mermaid
stateDiagram-v2
    [*] --> Pending: POST /api/reservations (seats Held)
    Pending --> Confirmed: POST /confirm (seats Sold)
    Pending --> Cancelled: POST /cancel (seats Available)
    Pending --> Expired: hold time elapsed - worker job (seats Available)
    Confirmed --> Confirmed: worker issues tickets, sends e-mail
```

## Observability

API and Worker use OpenTelemetry (shared setup in `AddTicketFlowTelemetry`) and export over OTLP to Jaeger when
`OTEL_EXPORTER_OTLP_ENDPOINT` is set. Compose sets it, otherwise nothing is exported.

- Traces cover ASP.NET Core, HttpClient, Npgsql (SQL only inside an existing trace, so polling loops stay quiet) and a
  custom `TicketFlow.Messaging` source with producer/consumer spans.
- The W3C `traceparent` of the request is stored on the outbox row. The relay starts its `publish` span as a child of it
  and injects it into the AMQP headers, and consumers extract it. So one trace covers `POST /confirm` -> outbox ->
  publish -> `TicketIssuanceConsumer` -> outbox -> `tickets.issued.v1` -> e-mail consumer, even though those steps run
  seconds apart in different processes.
- Metrics: ASP.NET Core, HttpClient, .NET runtime, Npgsql, plus business metrics of the `TicketFlow` meter
  (reservations by status, revenue, refunds, gate scans by result, outbox publish lag, consumer outcomes:
  handled / retried / dead-lettered). They're recorded from the domain events of a committed transaction - inside a
  consumer's inbox transaction only once it commits - so a rolled-back or retried change isn't counted twice. Serilog writes the `TraceId` on every console line.
- `docker compose --profile observability up` adds Prometheus (it receives the metrics over OTLP, no collector) and
  Grafana with a provisioned TicketFlow dashboard at http://localhost:3000. A profile, so the default stack stays
  light on an 8 GB laptop.

![Grafana TicketFlow dashboard: revenue, reservations per minute by status, gate and messaging panels](docs/screenshots/grafana-dashboard.png)

Open Jaeger at http://localhost:16686, pick service `ticketflow-api` and the `POST .../confirm` operation.

![One trace across API and Worker: HTTP request, outbox publish, RabbitMQ consumers, SQL](docs/screenshots/jaeger-trace.png)

## Tech stack

- Backend: C# 14, .NET 10 (LTS), ASP.NET Core Minimal APIs, EF Core 10, Npgsql, FluentValidation, Serilog, SignalR
- Observability: OpenTelemetry (traces + metrics, OTLP), Jaeger, Serilog with trace/span ids
- Messaging: RabbitMQ (RabbitMQ.Client 7, topic exchange, publisher confirms, DLQ), delayed retries (TTL + DLX), transactional outbox / inbox, LISTEN/NOTIFY wake-up, retention job
- Payments: Stripe Checkout (Stripe.net), signature-verified webhooks, idempotent checkout and refunds
- Database: PostgreSQL 17 (EF Core migrations, `jsonb`, partial indexes, `xmin` concurrency token)
- Caching: HybridCache (`Microsoft.Extensions.Caching.Hybrid`) with Redis 8 as the distributed L2
- Security: JWT bearer auth, role-based authorization policies, PBKDF2 password hashing, rate limiting
- Frontend: React 19, TypeScript, Vite, React Router, @microsoft/signalr
- Testing: xUnit v3, Testcontainers, WebApplicationFactory, Microsoft.Testing.Platform, code coverage
- Architecture tests: ArchUnitNET
- Frontend testing: Vitest, Testing Library (React, user-event, jest-dom), jsdom
- E2E: Playwright
- DevOps: Docker (multi-stage, non-root images), Docker Compose, Kubernetes (Kustomize), GitHub Actions CI (build, test, lint, push images to GHCR), Azure Container Apps + Bicep, deploy workflow with OIDC
- Practices: Clean Architecture, DDD (aggregates, domain events), CQRS with hand-written handlers instead of MediatR ([ADR 0003](docs/adr/0003-no-mediatr.md)), Result pattern, RFC 9457 ProblemDetails, health checks (liveness/readiness), central package management, warnings as errors with .NET analyzers

## Running locally

You need Docker Desktop. The .NET 10 SDK and Node 24 are only for development outside containers.

```bash
cp .env.example .env        # optional, defaults work out of the box
docker compose up --build
```

- Web app: http://localhost:8080
- API docs (Scalar / OpenAPI): http://localhost:5080/scalar
- RabbitMQ management: http://localhost:15672 (ticketflow / ticketflow)
- Mailpit (ticket e-mails): http://localhost:8025
- Jaeger (traces): http://localhost:16686

Demo accounts (seeded in Development only): `demo@ticketflow.local` / `Demo1234!`, admin: `admin@ticketflow.local` / `Admin123!`, gate staff: `staff@ticketflow.local` / `Staff123!`. A deployment never gets these admin and staff passwords: it seeds those accounts only with passwords from its secrets.

To see the real-time part, open the same event in two browser windows (one incognito, two different users)
and reserve a seat in one. It turns yellow in the other right away.

### Without containers for the apps

```bash
docker compose -f docker-compose.infra.yml up -d     # PostgreSQL, RabbitMQ, Redis, Mailpit, Jaeger
dotnet run --project src/TicketFlow.Api              # http://localhost:5080 (migrates + seeds in Development)
dotnet run --project src/TicketFlow.Worker
cd web && npm install && npm run dev                 # http://localhost:5173 (proxies /api and /hubs)
```

### Tests

```bash
dotnet test                                            # everything (integration tests need Docker running)
dotnet test --project tests/TicketFlow.UnitTests       # fast, no Docker
cd web && npm test                                    # frontend, Vitest + Testing Library
```

The integration tests start PostgreSQL and RabbitMQ containers through Testcontainers. Load tests (k6) are in
[`tests/load`](tests/load/README.md).
Browser tests (Playwright) run against the compose stack, see [e2e/README.md](e2e/README.md). They also run nightly
in GitHub Actions. The architecture tests are part of `dotnet test` and break the build if someone breaks the layering
([ADR 0004](docs/adr/0004-architecture-tests.md)).

### Database migrations

```bash
dotnet tool restore
dotnet ef migrations add <Name> -p src/TicketFlow.Infrastructure -s src/TicketFlow.Infrastructure -o Persistence/Migrations
```

### Kubernetes (local cluster)

```bash
kubectl apply -k deploy/k8s     # images are pushed to GHCR by CI on every merge to main
```

Azure (Container Apps + Bicep, manual deploy workflow, costs and teardown): [deploy/azure/README.md](deploy/azure/README.md).
It's infrastructure as code only. I haven't deployed it, so it costs nothing.

## API overview

| Method | Endpoint | Auth | Description |
|---|---|---|---|
| POST | `/api/auth/register` | - | Create account, returns JWT |
| POST | `/api/auth/login` | - | Returns JWT |
| POST | `/api/auth/refresh` | cookie | Rotate refresh token, new access token |
| POST | `/api/auth/logout` | cookie | Revoke the token family |
| POST | `/api/auth/change-password` | User + cookie | New password, other devices logged out |
| POST | `/api/auth/logout-everywhere` | User + cookie | End every session |
| GET | `/api/auth/sessions` | User + cookie | Where the account is signed in |
| DELETE | `/api/auth/sessions/{id}` | User | End one session |
| POST | `/api/account/email-verification` | User | Send the confirmation link again |
| POST | `/api/account/email-verification/confirm` | User | Confirm the address |
| GET | `/api/account/export` | User | Everything stored about the account, as a JSON file |
| POST | `/api/auth/delete-account` | User + cookie | Delete the account and its personal data |
| PUT | `/api/account/profile` | User | Change the display name |
| POST | `/api/auth/password-reset` | - | E-mail a reset link (`202` for any address) |
| POST | `/api/auth/password-reset/confirm` | - | New password with the e-mailed token, ends all sessions |
| GET | `/api/events?search=&page=` | - | Upcoming events with availability |
| GET | `/api/events/{id}/seats` | - | Seat map |
| POST | `/api/events` | Admin | Create event with seat layout |
| PUT | `/api/events/{id}` | Admin | Edit title, venue, start; buyers e-mailed when it moves ([details](docs/features/event-editing.md)) |
| POST | `/api/events/{id}/cancel` | Admin | Cancel the event: reservations released or refunded by the worker |
| GET | `/api/admin/sales` | Admin | Sales overview per event ([details](docs/features/admin-sales.md)) |
| GET | `/api/admin/events/{id}/sales` | Admin | Seats, money, reservation statuses, check-ins, sales per day |
| GET | `/api/admin/audit` | Admin | Audit log: event changes and staff sign-ins ([details](docs/features/audit-log.md)) |
| POST | `/api/reservations` | User | Hold seats (`409` if taken) |
| GET | `/api/reservations/mine` | User | My reservations |
| POST | `/api/reservations/{id}/confirm` | User | Pay (simulated provider), `410` if the hold expired |
| POST | `/api/reservations/{id}/checkout` | User | Stripe: start checkout, returns the URL to redirect to |
| POST | `/api/payments/stripe/webhook` | signature | Stripe webhook: confirms or refunds |
| GET | `/api/payments/config` | - | Which payment flow is active |
| POST | `/api/reservations/{id}/cancel` | User | Release seats |
| GET | `/api/reservations/{id}/tickets` | User | Issued tickets |
| GET | `/api/tickets/mine` | User | My tickets, bought or received |
| GET | `/api/tickets/{id}/calendar.ics` | User | The ticket's event for any calendar; re-import updates it (stable UID, SEQUENCE) |
| POST | `/api/tickets/{id}/transfer` | User | Pass a ticket on: new QR for the friend, old one void ([details](docs/features/ticket-transfer.md)) |
| POST | `/api/check-in` | Staff | Admit a ticket from its QR token |
| GET | `/api/check-in/events` | Staff | Events a gate can admit to right now |
| GET | `/api/events/{id}/check-in-stats` | Staff | Checked-in count for the gate page |
| POST | `/api/events/{id}/waitlist` | User | Join the waitlist (sold-out events) |
| GET | `/api/events/{id}/waitlist/me` | User | My position in the queue |
| DELETE | `/api/events/{id}/waitlist` | User | Leave the waitlist |
| WS | `/hubs/events` | optional | `SeatsChanged`, `ReservationChanged`, `EventCancelled` |
| GET | `/health/live`, `/health/ready` | - | Kubernetes probes |

Errors are RFC 9457 `application/problem+json` with a stable `code` (e.g. `Seat.NotAvailable`).

## Contributing

PRs are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) covers setup, conventions and the PR flow,
[docs/engineering.md](docs/engineering.md) covers CI/CD and releases, and [SECURITY.md](SECURITY.md) is for
reporting vulnerabilities. MIT licensed, see [LICENSE](LICENSE).
