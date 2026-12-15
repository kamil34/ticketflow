# E2E tests (Playwright)

Browser tests against the real stack (nginx + SPA, API, Worker, PostgreSQL, RabbitMQ) started with docker compose.

Specs:

- `events.spec.ts`: event list, search by title and venue, empty result, opening the seat map.
- `purchase.spec.ts`: login, pick 2 seats, reserve, pending + countdown, pay, "Opłacona", ticket codes issued by the Worker.
- `realtime.spec.ts`: two users in two browser contexts. A hold and a cancel by user B show up on user A's map live (SignalR), no reload.
- `conflict.spec.ts`: two users, same seat. The loser gets the server's 409 as "Ktoś był szybszy" and a refreshed map.
- `cancel.spec.ts`: cancelling a pending reservation frees the seat.
- `admin.spec.ts`: admin creates an event through the form (including client-side validation) and lands on its seat map. A customer has no admin link or route.
- `sessions.spec.ts`: two devices on one account, one logs the other out from the account page.
- `tabs.spec.ts`: signing out in one tab signs out the other.
- `delete-account.spec.ts`: deleting the account, after which it can't sign in.
- `auth.spec.ts`: wrong password, anonymous reserve then login then back to the event, protected `/reservations`.

Every test that touches seats creates its own event through the API as admin, so tests can run in parallel
and be re-run on the same database without cleanup.

## Running locally

```bash
# 1. start the stack from the repo root (a higher auth rate limit makes repeated runs easier)
AUTH_RATE_LIMIT_PER_MINUTE=1000 docker compose up -d --build

# 2. install the runner and the browser (once)
cd e2e
npm install
npx playwright install chromium

# 3. run
npm test                      # headless, all specs
npm run test:headed           # watch the browser
npm run test:ui               # Playwright UI mode
npx playwright test realtime  # a single spec
```

The app URL defaults to `http://localhost:8080`. Override with `BASE_URL=http://host:port npm test`.

Report and traces:

```bash
npm run report                # = npx playwright show-report (opens playwright-report/index.html)
npx playwright show-trace test-results/<test>/trace.zip
```

Traces are recorded on the first retry (`retries: 2` in CI). Screenshots and videos are kept for failed tests.

## Accounts and data

- Seeded accounts (the API runs with `Database__Seed=true` in compose): `demo@ticketflow.local / Demo1234!`
  (customer) and `admin@ticketflow.local / Admin123!` (admin).
- `global-setup.ts` registers one extra customer per run (`e2e-...@ticketflow.local`) for the two-user tests.
  To reuse an existing account set `E2E_SECOND_USER_EMAIL` and `E2E_SECOND_USER_PASSWORD`.
- Users log in through the UI, no tokens injected into storage, so the tests don't depend on how the SPA
  keeps its session.

## Rate limits

`/api/auth/*` allows 20 requests a minute per IP by default. A full run needs about 15 auth calls (UI logins,
one admin API login per worker, one registration), which fits, but quick re-runs can hit `429`. Start the
stack with `AUTH_RATE_LIMIT_PER_MINUTE=1000` (or put it in `.env`). CI does the same.

## CI

`.github/workflows/e2e.yml` runs manually (`workflow_dispatch`) and nightly. It builds and starts docker
compose, waits for `http://localhost:8080` and `http://localhost:5080/health/ready`, runs the suite and
uploads `playwright-report/` and `test-results/` as artifacts. The stack is always torn down at the end.
