# Refresh tokens: rotation and reuse detection

## Overview

Two tokens:

- Access token (JWT): 15 min (`Jwt:AccessTokenLifetime`). Lives only in JavaScript memory (a variable in
  `web/src/api/client.ts`). Sent as `Authorization: Bearer` on API calls and as the `access_token` query
  parameter for the SignalR WebSocket.
- Refresh token: 256 random bits, 7 days, renewed on every rotation (`RefreshTokens:Lifetime`). Stored in an
  `httpOnly; Secure; SameSite=Strict; Path=/api/auth` cookie. The database only has its SHA-256 hash. It's
  sent only to `POST /api/auth/refresh` and `/logout`.

Endpoints:

- `POST /api/auth/login` and `/register` return `AuthResponse` (access token + user) and set the cookie.
  Each login starts a new token family.
- `POST /api/auth/refresh` rotates the cookie and returns a new `AuthResponse`. Needs the `X-Requested-With` header.
- `POST /api/auth/logout` revokes the whole family and clears the cookie (`204`, idempotent). Needs `X-Requested-With`.

## Lifecycle

```mermaid
sequenceDiagram
    participant B as Browser (SPA)
    participant A as API
    participant DB as PostgreSQL

    B->>A: POST /login (email, password)
    A->>DB: INSERT refresh_token RT1 (family F, hash only)
    A-->>B: 200 { accessToken } + Set-Cookie RT1 (httpOnly)

    Note over B: access token kept in memory only
    B->>A: GET /api/reservations/mine (Bearer AT)
    A-->>B: 401 (AT expired)
    B->>A: POST /api/auth/refresh (cookie RT1, X-Requested-With)
    A->>DB: UPDATE RT1 SET revoked_at, replaced_by = RT2 WHERE xmin = @v
    A->>DB: INSERT RT2 (family F)
    A-->>B: 200 { accessToken } + Set-Cookie RT2
    B->>A: retry GET /api/reservations/mine (new AT)

    Note over B,A: On page reload memory is empty. App start calls /refresh and the cookie restores the session.

    rect rgba(200, 60, 60, 0.12)
    Note over A: Attacker replays RT1 after the grace period
    A->>DB: RT1 already rotated = reuse: revoke every token of family F
    A-->>B: 401, and RT2 (held by the user) is dead too, both must sign in again
    end

    B->>A: POST /api/auth/logout (cookie)
    A->>DB: revoke family F
    A-->>B: 204 + expired cookie
```

## Rotation and reuse detection

Each refresh revokes the token it received (`revoked_at`, `replaced_by_token_id`) and issues a successor in
the same family. A token works once. If an already-rotated token shows up again, two parties have a copy:
the user and whoever stole it. The server can't tell which is which, so it revokes the whole family. The
thief's successor stops working, the user has to log in again, and a warning goes to the log. Unknown,
expired, revoked and reused tokens all get the same vague `401 Auth.InvalidRefreshToken`.

### Two tabs refreshing at once

Both tabs send the same cookie. Without special handling the slower request looks like reuse and logs the
user out. This happens a lot in practice, since a browser restoring a session opens every tab at once. Two
things deal with it:

1. `refresh_tokens` uses `xmin` as an optimistic concurrency token (same idea as seats,
   [ADR 0002](../adr/0002-seat-concurrency.md)). Rotation is `UPDATE ... WHERE xmin = @read`, so only one of
   the parallel requests can rotate. The other gets a `DbUpdateConcurrencyException`.
2. A grace period (`RefreshTokens:ReuseGracePeriod`, 10 s). The concurrency loser, or a request that arrives
   after the rotation but inside the grace period, gets an access token but no new cookie. The winner's
   response already carries the successor cookie. This only applies while the family is still active. After
   a logout or a reuse revocation there's no grace.

Why a grace period and not "return a 401 and let the client retry"? A retry only works if the winner's
`Set-Cookie` reached the cookie jar before the retry leaves the browser, and across tabs that isn't
guaranteed. Guess wrong and the user is logged out. The cost of the grace period is small: in a 10 s window a
replayed token gets one 15-minute access token. It never gets a refresh token, so the attacker can't keep
the session alive, and any replay after the window kills the family. In the client, a single-flight promise
makes concurrent 401s inside one tab share one refresh request.

### Ending a session during a refresh

Revoking is an `UPDATE ... WHERE revoked_at IS NULL`. If a rotation is in progress, that UPDATE waits for its row
lock and then finds the old token already revoked, while the successor was inserted after the UPDATE's snapshot, so it
isn't touched: the session would survive a logout, a password change or a detected theft. `RevokeAllAsync` repeats
until no active token is left. The next statement sees the successor, and a rotation that comes later loses on `xmin`.

The same kind of race exists between signing in and changing the password: the old password is verified, then
the change ends every session, then the sign-in starts a new one. So the sign-in re-reads the hash with `FOR SHARE`
in the transaction that creates the session. Either it sees the new hash and fails, or the change waits for it and then
ends its session too. Both have a test that holds one side of the race open (`RefreshTokenTests`).

## Maximum session age

Each rotation extends the session by 7 days, but never past `RefreshTokens:MaxSessionAge` (30 days) from the
sign-in, which is the creation time of the first token of the family. The successor's expiry (and the cookie's) is
cut to that moment. A session already past the limit, e.g. after the limit was lowered, gets the usual 401. The API
doesn't start when the limit is shorter than a single token's lifetime. Reuse detection alone doesn't cover this
case: it needs the owner to come back with the old token, and an abandoned browser never does. An access token
issued just before the end still works for its 15 minutes.

## Threat model

- XSS reading tokens: nothing in `localStorage` or `sessionStorage`. The refresh token is `httpOnly`. The
  access token is in memory and dies in 15 min. XSS can still use the session while the page is open (true for
  any SPA) but can't walk away with a long-lived credential.
- CSRF on `/refresh` and `/logout`: `SameSite=Strict` means the cookie isn't sent cross-site, and
  `Path=/api/auth` keeps it away from other endpoints. The `X-Requested-With` header is required. A
  cross-origin page can only add a custom header after a CORS preflight, and CORS only allows the configured
  origins. HTML forms can't set headers at all. Even a successful CSRF on `/refresh` would only rotate the
  cookie in the victim's browser, and the response body can't be read cross-origin.
- Login CSRF: login takes a JSON body, which triggers a preflight. A form post gets 415.
- Stolen refresh token: rotation plus reuse detection. Each token works once and a replay revokes the family.
- Database leak: only SHA-256 hashes are stored. The token is 256 bits from a CSPRNG, so an unsalted fast hash
  is enough, there's nothing to brute-force. The lookup has to be deterministic anyway.
- Stolen access token: short lifetime. JWTs can't be revoked, which is why they're short.
- Role change or deleted user: every refresh loads the user and builds claims from the current DB state.
  Deleting a user cascades to their tokens.

### The `Secure` flag

`Secure` is always set over https and in every non-Development environment. TLS normally ends at the
ingress, so `Request.IsHttps` isn't a reliable signal there. Over plain http it's dropped only:

- In Development, i.e. `docker compose` (`http://localhost:8080`, the API runs as Development) and
  `npm run dev`. Chrome and Firefox accept a `Secure` cookie on `http://localhost` anyway, since localhost
  counts as a secure context. Safari and LAN addresses like `http://192.168.x.x` don't. A demo that only
  works in some browsers isn't worth it.
- When `RefreshTokens:AllowInsecureCookie=true`. I set that only in the local Kubernetes example, whose
  ingress (`ticketflow.localtest.me`) has no TLS. Remove it once the ingress does TLS.

## Client (web/)

- `client.ts` keeps the access token in a module variable. `refreshSession()` is single-flight. A `401` on
  any API call triggers one refresh and one retry. If the refresh fails, or the retry gets 401 again, the
  client logs out and goes to `/login`.
- `AuthProvider` calls `/api/auth/refresh` on start and renders the app once it answers, so protected pages
  don't flash `/login` after a reload. The user profile comes from that response. Nothing about the session
  is stored in the browser.
- Tabs tell each other about signing in and out (`BroadcastChannel`). Signing out clears every tab of the browser, also
  on a shared computer where another tab would have kept its access token for up to 15 minutes. A sign-in as somebody else
  reloads the other tabs, so nothing of the previous account stays on screen.
- A refresh that was in flight when the user signed out is ignored when its answer arrives. The server revokes its token
  anyway, but the access token in it would have worked.
- The SignalR connection is reopened when the user changes.
- The SignalR `accessTokenFactory` uses `getFreshAccessToken()`: the in-memory token, refreshed first if it
  expires within 30 s. That matters for reconnects hours after page load.

## Not done

- A session ended from another device is only noticed on the next refresh (15 minutes at most).

## Sign-in from a new device

A sign-in from a browser (User-Agent) that none of the account's sessions used, kept 30 days after they end, e-mails the
owner: the device in fixed words ("Chrome, macOS", from `DeviceNames`, never the header itself, which any client can fill),
the IP address, the time, and links to set a new password and to the account page. Also when the account has no session left: registering starts one, so that
is an account nobody used for a month, the sign-in most worth knowing about. Never for a failed sign-in. The message in the outbox and the broker carries ids only; the worker reads the rest from the session.
A browser update changes the header, so after one an e-mail can come for a device the owner knows. Tests:
`NewDeviceSignInTests`, `DeviceNamesTests`.

## Account: where you're signed in

- `GET /api/auth/sessions` lists the active families of the user: signed in, last refreshed, IP, user agent, and which
  one is this browser (by its cookie). The newest 50. `Cache-Control: no-store`.
- `DELETE /api/auth/sessions/{id}` (`X-Requested-With` header) ends one. The id is the family id, which isn't a secret and
  opens nothing. Unknown, ended and someone else's session get the same `404 Auth.SessionNotFound`.
- The ended device can use its last access token until it expires, 15 minutes at most. The page says so.
- The user agent is whatever the client sent: stored without control characters, cut to 256 characters, shown as text
  and never used for a decision. Tokens from before this column existed show an unknown device until their next refresh.
- The worker's hourly retention deletes a family 30 days after its last token expired (`Retention:SessionRetention`),
  with its addresses and devices. Whole families only: the first token of a live one dates the sign-in.

## Account: password change and logging out everywhere

- `POST /api/auth/change-password` (signed in, `X-Requested-With` header) with `{ "currentPassword", "newPassword" }`
  returns `{ "endedSessions" }`. The current password is required, so a stolen access token alone can't take the
  account over. Every other token family of the user is revoked; the family of this browser's cookie stays, so the
  user isn't thrown out of the tab they're using. A wrong current password is `400 Account.WrongPassword`, not `401`:
  the user is signed in, and a `401` would make the web app log them out.
- `POST /api/auth/logout-everywhere` revokes every family of the user, this one included, and clears the cookie.
- Both live under `/api/auth` because they need the refresh cookie, whose path is `/api/auth`.
- `PUT /api/account/profile` changes the display name (no line breaks: it goes into e-mails).
- Tests (`AccountTests`) use two browser-like clients (https and a cookie jar) as two devices: after a password
  change on one, its refresh still works and the other's doesn't; after "log out everywhere" neither works.

