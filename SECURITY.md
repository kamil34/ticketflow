# Security Policy

## Supported versions

Releases are cut from `main` with semantic version tags (see [docs/engineering.md](docs/engineering.md#versioning--releases)).
Only the latest release and `main` get security fixes. If you're on an older one, upgrade.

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
  characters and is checked on startup. SignalR takes the token from the query string only on `/hubs/*`,
  because browsers can't set headers on WebSocket requests.
- **Authorization:** endpoints need an authenticated user, admin operations (like creating events) need the
  `Admin` role, and the gate check-in endpoints need `Staff` or `Admin`. Users only see their own reservations
  and tickets.
- **Passwords:** hashed with ASP.NET Core Identity's PBKDF2 hasher. Login verifies a dummy hash for unknown
  accounts, so response time doesn't reveal whether an e-mail is registered.
- **Rate limiting:** per-IP sliding window on `/api/auth/*` (credential stuffing) and per-user fixed window on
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
- **Idempotency keys** are scoped per user, so a key can never replay another user's response.
- **Secrets:** none committed. Config comes from environment variables or Kubernetes Secrets. The values in
  `.env.example`, `docker-compose.yml` and `deploy/k8s` are local placeholders and must be replaced in any
  real deployment.
- **Containers:** .NET images run as the non-root `app` user on minimal ASP.NET runtime images.
- **Supply chain:** CodeQL on every PR and weekly, Dependabot for NuGet, npm, GitHub Actions and Docker base
  images, and least-privilege `GITHUB_TOKEN` permissions in workflows.

## Out of scope

This is a portfolio project. Payments are simulated by default (Stripe only in test mode) and the demo accounts and credentials are public on
purpose. Reports about those, or about the development-only defaults above, aren't treated as vulnerabilities.
