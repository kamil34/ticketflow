# Security Policy

## Supported versions

There are no tagged releases yet, so security fixes go to `main`. Once releases are cut with semantic version tags
(see [docs/engineering.md](docs/engineering.md#releases)), only the latest release and `main` will get them.

## Reporting a vulnerability

Please don't open a public issue for security problems. Report them privately through GitHub:
[Security, Report a vulnerability](https://github.com/kamil34/ticketflow/security/advisories/new).

Include:

- the affected component (API, Worker, web frontend, deployment manifests) and the version or commit SHA,
- steps to reproduce, or a proof of concept,
- the impact as you see it.

I'll acknowledge within a few days. Once confirmed, the fix is prepared in a private advisory, released, and
the advisory is published with credit to you unless you'd rather stay anonymous. Please give me reasonable
time to fix it before going public.

## What the app does

- **Authentication:** stateless JWT bearer tokens signed with a symmetric key (HMAC-SHA256). Issuer, audience,
  lifetime and signature are validated with a small clock skew. The signing key must be at least 32
  characters and is checked on startup. Outside Development the API refuses to start with one of the example keys
  from this repository, or with the same key for JWTs and ticket QR codes (the local k8s manifests opt in to their
  examples with `Security__AllowExampleKeys`). SignalR takes the token from the query string only on `/hubs/*`,
  because browsers can't set headers on WebSocket requests.
- **Authorization:** endpoints need an authenticated user, admin operations (like creating events) need the
  `Admin` role, and the gate check-in endpoints need `Staff` or `Admin`. Users only see their own reservations
  and tickets.
- **Passwords:** hashed with ASP.NET Core Identity's PBKDF2 hasher. Login verifies a dummy hash for unknown
  accounts, so response time doesn't reveal whether an e-mail is registered.
- **Rate limiting:** per-IP sliding window on `/api/auth/*` (credential stuffing), wrong passwords per account and per-user fixed window on
  reservation endpoints (bots, double clicks). Extra requests get `429`.
- **Input validation:** FluentValidation, with errors returned as RFC 9457 `problem+json` and no stack traces.
- **CORS:** only the origins in `Cors:AllowedOrigins`.
- **Security headers:** the web app (nginx) sends a strict Content Security Policy - everything from its own origin,
  no `unsafe-inline`, no `data:`, `frame-ancestors 'none'` - plus `nosniff`, `Referrer-Policy`, a
  `Permissions-Policy` that allows the camera (gate scanner) only on its own origin, and HSTS once served over TLS.
  The API answers with `default-src 'none'`, `X-Frame-Options: DENY`, `nosniff` and `no-referrer`, and neither
  advertises a server version. An E2E test walks through the app and fails on any CSP violation.
- **Sessions and passwords:** refresh tokens rotate with reuse detection; a password change or reset ends every
  other session; reset links are single-use, stored only as a hash and created by the worker, not the API.
- **Database account:** the API and the worker connect as `ticketflow_app`, which can read and write rows but not change
  the schema, and can only read and add audit entries. Only the migration step has the owner's password.
  See [details](docs/features/database-account.md). In Azure each app has its own managed identity that can read only its
  own Key Vault secrets.
- **Audit log:** creating, editing and cancelling events, every admin or staff sign-in and password change are recorded
  with the account, IP address and time, in the same transaction as the change. Database triggers refuse updates and
  deletes; the only change allowed is clearing the IP address of an entry older than 90 days.
- **Accounts:** a list of signed-in devices with sign-out per device, an e-mail on a sign-in from a new browser and on
  every password change, sessions capped at 30 days, a limit of wrong passwords per account, and confirmed e-mail
  addresses before a ticket can be passed on to an account. Users can download their data or delete the account; the
  deletion removes personal data and keeps the anonymous sales records.
- **Idempotency keys** are scoped per user, so a key can never replay another user's response.
- **Secrets:** none committed. Config comes from environment variables or Kubernetes Secrets. The values in
  `.env.example`, `docker-compose.yml` and `deploy/k8s` are local placeholders and must be replaced in any
  real deployment.
- **Containers:** .NET images run as the non-root `app` user on minimal ASP.NET runtime images; the web image is
  `nginx-unprivileged` (uid 101, port 8080). In Kubernetes the pods run non-root with a read-only root filesystem,
  no capabilities and the RuntimeDefault seccomp profile; NetworkPolicies deny ingress by default and open only the
  paths the app uses; the JWT and QR signing keys sit in a Secret only the API mounts.
- **Demo accounts:** the admin and staff passwords in the README work in Development only. A deployment seeds those
  accounts only with passwords from its secrets, or not at all.
- **Logs:** SignalR's WebSocket carries the access token in the query string, so nginx keeps `/hubs/` out of its
  access log; the API's request log has paths without query strings; tokens carry no e-mail.
- **Limits:** request bodies up to 1 MB, length limits on every text input, rate limits on auth, session (refresh,
  logout; generous, since every page load refreshes and users may share an IP) and reservation endpoints, at most 10 watched events per SignalR connection.
- **Supply chain:** CodeQL on every PR and weekly, Dependabot alerts and updates for NuGet, npm, GitHub Actions and
  Docker base images, GitHub Actions pinned to commit SHAs (required by the repository settings), base images pinned
  by digest, and least-privilege `GITHUB_TOKEN` permissions in workflows.

## Out of scope

This is a portfolio project. Payments are simulated by default (Stripe only in test mode) and the demo accounts and credentials are public on
purpose. Reports about those, or about the development-only defaults above, aren't treated as vulnerabilities.
