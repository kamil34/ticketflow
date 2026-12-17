# E2E tests (Playwright)

Browser tests against the real stack (nginx + SPA, API, Worker, PostgreSQL, RabbitMQ) started with docker compose.

Specs:

- `events.spec.ts`: event list, search by title and venue, empty result, opening the seat map.
- `purchase.spec.ts`: login, pick 2 seats, reserve, pending + countdown, pay, "Paid", ticket codes issued by the Worker.
- `realtime.spec.ts`: two users in two browser contexts. A hold and a cancel by user B show up on user A's map live (SignalR), no reload.
- `conflict.spec.ts`: two users, same seat. The loser gets the server's 409 as "Someone was faster" and a refreshed map.
- `cancel.spec.ts`: cancelling a pending reservation frees the seat.
- `admin.spec.ts`: admin creates an event through the form (including client-side validation) and lands on its seat map. A customer has no admin link or route.
- `sessions.spec.ts`: two devices on one account, one logs the other out from the account page.
- `tabs.spec.ts`: signing out in one tab signs out the other.
- `delete-account.spec.ts`: deleting the account, after which it can't sign in.
- `ticket-transfer.spec.ts`: the friend confirms the e-mail address with the link from Mailpit, then gets a ticket passed on and sees it under "My tickets".
- `password-reset.spec.ts`: forgotten password, reset link read from Mailpit, new password, and the "password changed" e-mail.
- `event-cancel.spec.ts`: an admin cancels an event; the paid reservation is refunded by the worker and the buyer sees it live.
- `security-headers.spec.ts`: the app is served with a strict CSP and the usual headers, and nothing in it is blocked by the CSP.
- `auth.spec.ts`: wrong password, anonymous reserve then login then back to the event, protected `/reservations`.

Every test that touches seats creates its own event through the API as admin, so tests can run in parallel
and be re-run on the same database without cleanup.

## Running locally

```bash
# 1. start the stack from the repo root (a higher auth rate limit makes repeated runs easier)
AUTH_RATE_LIMIT_PER_MINUTE=1000 SESSION_RATE_LIMIT_PER_MINUTE=10000 docker compose up -d --build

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

`/api/auth/*` allows 20 requests a minute per IP by default and the session endpoints (refresh, logout) 300. A full run
signs in and registers more often than that, and every page load refreshes the session, so start the stack with
`AUTH_RATE_LIMIT_PER_MINUTE=1000 SESSION_RATE_LIMIT_PER_MINUTE=10000` (or put them in `.env`), also when you restart a
single service. CI does the same.

## CI

`.github/workflows/e2e.yml` runs manually (`workflow_dispatch`) and nightly. It builds and starts docker
compose, waits for `http://localhost:8080` and `http://localhost:5080/health/ready`, runs the suite and
uploads `playwright-report/` and `test-results/` as artifacts. After the tests it fails the run if the API, Worker
or migration logged an `ERR`/`FTL` line or any dead-letter queue holds a message. The stack is always torn down at
the end.

`.github/workflows/screenshots.yml` (manual) uses `playwright.screenshots.config.ts` and `screenshots/capture.spec.ts`
to regenerate the README images in `docs/screenshots` from a freshly seeded stack. Locally:
`npx playwright test -c playwright.screenshots.config.ts` against a stack started from an empty database.
