# Idempotency keys

A client that sent "reserve these seats" or "pay" and lost the response (timeout, dropped Wi-Fi) doesn't know
whether it worked. Sending it again used to mean `409 Seat.NotAvailable` for the seats it already holds, or a
second attempt at a payment. With an `Idempotency-Key` header the repeat gets the first response back.

## Where

`POST /api/reservations`, `POST /api/reservations/{id}/confirm` and `POST /api/reservations/{id}/checkout`, for
signed-in users. The web app sends a new key (a UUID) with every such call and retries once, with the same key,
when the connection fails before an answer arrives. Requests without the header behave exactly as before.

## Behaviour

| Request | Answer |
|---|---|
| First one with a key | Handled normally; status and body are stored for 24 hours |
| Same key, same request, after the first finished | The stored response, with `Idempotent-Replayed: true` |
| Same key while the first is still running | `409 Idempotency.InProgress`, retry in a moment |
| Same key, different method, path or body | `422 Idempotency.KeyReused` (a client bug) |
| First one ended with a 5xx | Nothing stored, the key is released: retrying is fine |

Keys are per user (`(user id, key)` is the primary key), so two users picking the same key never see each other's
responses. Keys are 1-100 characters.

## How it works

- `IdempotencyMiddleware` runs after authentication and only for endpoints marked `.WithIdempotency()`.
- Claiming a key is one `INSERT ... ON CONFLICT DO NOTHING`: of several parallel requests with the same key exactly
  one inserts the row and runs; the others read the row and get the stored response or `409`.
- The request is identified by a SHA-256 of method, path and body. The body is buffered (at most 64 KB) so the
  endpoint can still read it.
- The response body is captured while the endpoint runs, then stored with the status code and content type.
- The retention job in the worker deletes keys older than 24 hours.
- A claim without a response for more than 2 minutes was abandoned (the process died mid-request): the next request
  with the same key and body takes it over instead of getting `409 Idempotency.InProgress` for a day.
- `Location` is stored with the response, so a replayed `201` still points to the created resource.
- The web client retries `409 Idempotency.InProgress` with the same key after 0.5, 1 and 2 seconds: the first request
  is still running, so the answer is only a moment away.

## Tests

- Integration (`IdempotencyTests`): a repeated reservation returns the same reservation (and only one exists),
  a reused key with another request gives `422`, keys are per user, five parallel requests with one key create one
  reservation, requests without a key are unchanged, and retention removes keys older than 24 hours.
- Web: the client sends a key, retries a dropped connection with the same key, and uses a new key per attempt.
