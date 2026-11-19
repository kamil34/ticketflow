# QR tickets and gate check-in

Every issued ticket has a signed QR code. Venue staff scan it at the gate (`/gate`, roles `Staff` and
`Admin`). The API lets each ticket in exactly once, only for its own event and only around the start time.

## Flow

```mermaid
sequenceDiagram
    actor Holder as Ticket holder
    participant Web as Web (Moje rezerwacje)
    participant Gate as Web (/gate, staff phone)
    participant API
    participant DB as PostgreSQL

    Holder->>Web: open my tickets
    Web->>API: GET /api/reservations/{id}/tickets
    API-->>Web: tickets + qrToken = payload.HMAC(payload)
    Web-->>Holder: QR rendered in the browser
    Holder->>Gate: shows QR
    Gate->>API: POST /api/check-in { eventId, token }
    API->>API: verify HMAC (forged codes never hit the DB) -> 400 Ticket.InvalidToken
    API->>DB: load ticket + event
    API->>API: Ticket.CheckIn(): right event? not used yet? inside window?
    API->>DB: UPDATE tickets SET CheckedInAt... WHERE Id = @id AND xmin = @version
    alt first scan
        API-->>Gate: 200 seat, holder name, event
    else already used / lost the race with another gate
        API-->>Gate: 409 Ticket.AlreadyCheckedIn + checkedInAt
    end
    Gate->>API: GET /api/events/{id}/check-in-stats (polled every 5 s)
```

## Token format

```
base64url( 0x01 | ticketId (16 B) | eventId (16 B) ) . base64url( HMAC-SHA256(key, payload)[0..16] )
```

67 characters, URL-safe, no padding. It's computed on demand from the ticket ids, so nothing extra is
stored in the database.

## Responses

- Valid ticket, first scan, window open: `200` with seat, holder name and event.
- Same ticket again, or at a second gate at the same moment: `409 Ticket.AlreadyCheckedIn` with `checkedInAt`.
- Bad signature, malformed or truncated token: `400 Ticket.InvalidToken`.
- Ticket for a different event than the gate is set to: `409 Ticket.WrongEvent`.
- More than 6 h before the start: `409 Ticket.CheckInNotOpen` (with `opensAt`). More than 6 h after: `409 Ticket.CheckInClosed`.
- A customer calling the endpoint: `403` (policy `Staff` = role Staff or Admin).

## Security notes

- HMAC-SHA256 with a server-only secret, `Tickets:SigningKey` (32+ chars, separate from the JWT key,
  checked at startup with `ValidateOnStart`). Without the key nobody can make a valid code for a ticket
  they don't own, and flipping one bit of a real code breaks it. Only the API loads the key, not the worker.
- Signature comparison is constant-time (`CryptographicOperations.FixedTimeEquals`), so timing doesn't
  leak how many bytes of a guess were right.
- The MAC is truncated to 128 bits. That's still far out of reach for online guessing (every guess is an
  authenticated HTTP request) and keeps the code short.
- Why not a JWT? With the same two ids a JWT is 3-4x longer (base64 JSON header, claim names, 256-bit
  signature). A longer payload means a denser QR code, which is harder to scan off a phone with glare or
  a cracked screen. I also don't need anything JWT offers (expiry, audience, algorithm negotiation, which
  is a classic source of bugs).
- A valid signature isn't authorization. A screenshot of a real code still works, but only once. The
  database prevents double entry, not the token: the ticket row has an `xmin` concurrency token, so if
  two gates scan the same ticket at once, one `UPDATE` wins and the other request gets `409`.
- The ids inside the token aren't secret. It's signed, not encrypted.

## QR is rendered in the browser

The token is already in the tickets response for the owner, so a server-side image endpoint would add no
security, just one authenticated request per ticket (an `<img>` can't send a Bearer header). I render it
locally with `uqr` (MIT, no dependencies). As a bonus the codes still show without mobile signal at the
venue entrance.

## Config

`Tickets__SigningKey` is set in `docker-compose.yml` (`TICKETS_SIGNING_KEY` in `.env`), in the Secret in
`deploy/k8s/config.yaml`, and in `appsettings.Development.json` for local runs.

## Trying it

Log in as `staff@ticketflow.local` / `Staff123!` and open **Bramka**. Seeded events start in 2+ weeks, so
for a successful scan create an event as admin (`POST /api/events` in Scalar) that starts in the next few
hours, buy a ticket, and paste its "Kod tekstowy" into the gate page. Or scan the QR with a phone in
Chrome (camera access needs HTTPS or localhost).
