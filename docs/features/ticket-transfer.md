# Passing a ticket on

Someone can't make it and gives the ticket to a friend. The friend gets a ticket of their own, with a new code and
a new QR code; the old QR code no longer gets anyone in, so the person who gave it away can't keep a working copy
(a screenshot is worthless).

## API

- `POST /api/tickets/{id}/transfer` with `{ "email" }`: `204`. The recipient needs a TicketFlow account
  with a [confirmed address](email-verification.md).
  `404 Ticket.NotFound` (not your ticket), `404 Ticket.RecipientNotFound`, `400 Ticket.TransferToSelf`,
  `409 Ticket.Transferred` / `Ticket.AlreadyCheckedIn` / `Event.Cancelled` / `Event.AlreadyStarted`.
- `GET /api/tickets/mine`: every ticket you can get in with, bought or received (with who passed it on), not the
  ones you passed on.
- `GET /api/reservations/{id}/tickets` still lists the buyer's tickets of a reservation; a passed-on one shows
  `transferredAt` and no QR token.

## Model

- `Ticket.TransferTo` creates the recipient's ticket (new id and code, same seat, reservation and price) and marks
  the old one `TransferredAt` / `TransferredToTicketId`. The new one points back with `TransferredFromTicketId`, so
  the chain stays as history. A received ticket can be passed on again.
- A new ticket id means a new QR code: the QR token is an HMAC over the ticket id and event id, nothing else had to
  change. The gate looks the ticket up by id and refuses a transferred one with `Ticket.Transferred`.
- `xmin` on the ticket: a gate scanning it at the moment it is passed on, or two transfers at once - one wins.
- The unique index on `SeatId` became partial (`WHERE "TransferredAt" IS NULL`): one valid ticket per seat, history
  allowed. The gate counter counts valid tickets only, and the ticket e-mail of a reservation only the buyer's.
- The recipient gets an e-mail (`TicketTransferred` -> outbox -> worker). Holders of passed-on tickets are also told
  when the event moves or is cancelled (the refund itself goes to the buyer).
- Rolling the `TicketTransfer` migration back fails once transfers exist (the old unique index on `SeatId` can't be
  recreated with two tickets per seat) - by design, the history isn't thrown away.
- The address has to be confirmed: anyone can register with a friend's e-mail and wait for the ticket. An unconfirmed
  account gets the same `404` as an unknown address.
- Transfers go to existing accounts, so a signed-in ticket holder can learn whether an e-mail has an account.
  Accepted for a feature you use with people you know; the endpoint is rate limited.

## Tests

- Unit: new ticket for the recipient, old one void at the gate; refused twice, to yourself, after check-in, for a
  cancelled or started event.
- Integration (`TicketTransferTests`): the friend's QR works and the old one gets `Ticket.Transferred`, the gate
  counter stays at one; the buyer's reservation shows the passed-on ticket without a QR; refusals; the recipient's
  e-mail.
- Web: the transfer form on the reservations and "my tickets" pages, error messages, no QR for a passed-on ticket.
- E2E (`ticket-transfer.spec.ts`): a buyer passes a ticket on and the friend sees it under "Moje bilety".
