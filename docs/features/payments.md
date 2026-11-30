# Payments (simulated or Stripe Checkout)

By default payments are simulated: "Pay" confirms the reservation straight away, so the demo runs without any
account or key. With `Payments:Provider = Stripe` the user pays on Stripe's hosted checkout page (test mode keys
are enough), and the reservation is confirmed only by Stripe's webhook. Card data never touches TicketFlow.

## API

- `GET /api/payments/config`: `{ "provider": "Simulated" | "Stripe" }`, so the web app knows which button to show.
- `POST /api/reservations/{id}/checkout` (user): starts the checkout and returns `{ "checkoutUrl" }` to redirect
  to. `409` with the simulated provider, `410` if the hold expired.
- `POST /api/payments/stripe/webhook` (Stripe only, no auth - the signature is the authentication).
- `POST /api/reservations/{id}/confirm` still exists for the simulated provider. With Stripe it answers `409
  Payment.CheckoutRequired`, otherwise anyone could skip paying.

## Flow

1. The user clicks "Zapłać kartą". The API creates a Checkout Session with one line per seat, the user's e-mail
   and the reservation id in the metadata, stores the session id on the reservation and returns the URL.
2. The user pays on Stripe and comes back to `/reservations?paid=<id>`. The page says the payment is being
   confirmed.
3. Stripe calls the webhook with `checkout.session.completed` (or `checkout.session.async_payment_succeeded` for
   delayed methods). The API checks the signature, the amount and the currency, and confirms the reservation.
   From here it's the normal flow: `ReservationConfirmed` in the outbox, tickets issued by the worker, and the page
   updates over SignalR.

## Details that matter

- **The webhook is the source of truth, not the redirect.** The user may close the tab before coming back, and
  the success URL can be opened by hand. Only a signed webhook confirms.
- **Signature check on the raw body.** `Stripe-Signature` is an HMAC-SHA256 of `<timestamp>.<raw body>` with the
  endpoint secret, with a 5 minute tolerance against replays. The endpoint reads the body as a string and never
  re-serializes it, and caps it at 256 KB.
- **One checkout per reservation.** The session is created with the idempotency key `checkout-<reservation id>`
  and all parameters are derived from the reservation (not from "now"), so a double click or a retry gets the same
  session back instead of a second one that could be paid twice.
- **The hold is shorter than a checkout.** Stripe wants a session to stay open for at least 30 minutes, the seat
  hold is 10. So when a reservation expires or is cancelled, the worker (`CheckoutCleanupConsumer`) expires its
  session and it can't be paid any more.
- **Paid too late: refund.** If a payment still gets through after the seats were released (expired, cancelled,
  maybe already sold to someone else), the webhook handler refunds it in full. Same for a wrong amount or currency,
  and for a second payment of an already confirmed reservation. Refunds use the idempotency key
  `refund-<session id>`, so a redelivered webhook can't refund twice.
- **Unknown reservation: ignored, not refunded.** A paid checkout for a reservation this installation doesn't know
  is logged and answered `200`, nothing more. Stripe sends every event of the account to every endpoint, so a local
  `stripe listen` and a deployed demo on the same test account each see the other's payments. Refunding them would
  undo someone else's sale.
- **One refund key per payment.** Refunds after an event cancellation are sent by the worker (see
  [event cancellation](event-cancellation.md)) with the same `refund-<session id>` key as the webhook, so one
  payment is never refunded twice. That's why confirming also links the checkout to the reservation, in case
  starting the checkout lost a race and its session id never got saved.
- **Refunds are recorded.** Once Stripe accepts such a refund, the reservation gets `RefundIssuedAt` and later
  attempts do nothing. Until then a reconciliation job in the worker re-sends it, waiting longer after each
  failure; after 10 failed attempts the refund has to be made by hand in the Stripe dashboard. A refund from the
  webhook needs no marker: if it fails, the webhook fails and Stripe delivers it again. Stripe's
  `charge_already_refunded` error counts as success, since the money is already back (for example a retry after
  Stripe has dropped the idempotency key, which it keeps for 24 hours).
- **Paid in time, webhook a bit late.** The reservation is confirmed against the payment time from the event, not
  the time the webhook arrives. A payment made in the last seconds of the hold counts, as long as the expiry job
  hasn't released the seats yet. If the job and the webhook race, `xmin` lets only one of them win. A losing webhook
  gets `409`, Stripe retries it, and the retry sees the final state (confirmed or refunded).
- **Duplicates.** Stripe delivers webhooks at least once. A second `completed` for the linked session is answered
  `200` and changes nothing.
- **The pay button waits for the provider.** The reservations page keeps it disabled until
  `GET /api/payments/config` answers, so a quick click can't start the wrong flow. If that call fails, the page
  assumes the simulated flow; on a Stripe installation `confirm` then answers `409 Payment.CheckoutRequired`, and
  the page goes to the Stripe checkout instead of showing the error.

## Configuration

| Setting | Where | |
|---|---|---|
| `Payments:Provider` | API + worker | `Simulated` (default) or `Stripe` |
| `Payments:Stripe:SecretKey` | API + worker | `sk_test_...`; the worker needs it to expire checkouts |
| `Payments:Stripe:WebhookSecret` | API | `whsec_...` of the endpoint |
| `Payments:PublicWebUrl` | API | where Stripe sends the user back, default `http://localhost:8080` |
| `Payments:Currency` | API | `pln` |

Missing keys with `Provider = Stripe` fail the start-up (options validated on start), not the first checkout.

## Trying it locally with Stripe test mode

Needs a free Stripe account and the [Stripe CLI](https://docs.stripe.com/stripe-cli). Use test keys only.

```bash
stripe login
stripe listen --forward-to localhost:5080/api/payments/stripe/webhook   # prints whsec_...
# in .env: PAYMENTS_PROVIDER=Stripe, STRIPE_SECRET_KEY=sk_test_..., STRIPE_WEBHOOK_SECRET=whsec_...
docker compose up -d --build
```

Pay with the test card `4242 4242 4242 4242`, any future date and any CVC.

## Tests

- Integration (`PaymentTests`): a second API host with `Provider = Stripe` on the same database. Stripe is replaced
  by a fake gateway, but webhook signatures are checked for real by Stripe.net. Covers direct confirm refused,
  checkout parameters and idempotency, paid webhook delivered twice, forged and unsigned webhooks, refund for a
  cancelled reservation, refund for a wrong amount, payment within the hold with a late webhook, ignored events,
  a payment for a reservation this installation doesn't know (ignored, not refunded), and closing the checkout of
  a released reservation.
- Unit: `AttachCheckoutSession` rules on the `Reservation` aggregate.
- Web: the reservations page confirms directly or redirects to the checkout, depending on the provider, keeps the
  pay button disabled until the provider is known, and falls back to the checkout when the server answers
  `Payment.CheckoutRequired`.
