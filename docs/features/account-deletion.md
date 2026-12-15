# Deleting an account, and getting your data

`GET /api/account/export` gives everything stored about the account as a JSON file: profile, sessions with addresses and
devices, reservations, tickets, waitlist entries and the user's own audit entries. No QR tokens (a file lying around
must not get anyone in), no hashes. `Cache-Control: no-store`, behind the auth rate limit. Tests: `DataExportTests`.


`POST /api/auth/delete-account` with `{ "currentPassword" }` (signed in, `X-Requested-With` header): `204` and the refresh
cookie is cleared. Wrong passwords count towards the [limit per account](login-throttling.md).

## What goes and what stays

- Gone: e-mail, display name, password hash, sessions with their addresses and devices, reset and confirmation links,
  places in waitlists. The e-mail can register again, as a new account.
- Stays: reservations and tickets, because they are the venue's books and the gate's history. They point to the user row,
  which is now "Deleted account" with an address under `.invalid` (RFC 2606: never resolves). Nobody may register an
  address of that domain, and the e-mail sender skips it.
- Not touched: server logs, backups, e-mails already sent, idempotency keys (a day) and data held by the payment provider.

## When it is refused

- `409 Account.HasPendingReservations`: seats are held.
- `409 Account.HasUpcomingTickets`: a valid ticket for a coming event. Passing it on is enough.
- `409 Account.HasOpenPayments`: paid but tickets not issued, or a refund not made yet.
- `403 Account.NotDeletable`: staff and admins. The audit log and the gate history need to say who it was.

## Races

- Refresh tokens are deleted before the user row is changed and once more after, so a rotation in progress can't leave its
  successor behind. Not the other way round: changing the e-mail (a unique column) locks the user row against the foreign
  key check of the rotation, which already holds its token - a deadlock. A sign-in in progress re-reads the password hash under a lock and fails.
- A waitlist offer made at the same moment makes the deletion fail with `409 User.ConcurrentUpdate`.
- The access token works until it expires, 15 minutes at most. Reserving, joining a waitlist and changing the account
  check for a deleted owner and answer `401`.
- The deletion locks the user row (`FOR NO KEY UPDATE`) before it looks for open matters. Making a reservation, joining a
  waitlist and receiving a ticket lock the same row (`FOR SHARE`) and check that the account still exists. Whichever comes
  second waits for the first: a reservation or ticket that committed first stops the deletion, one that comes later gets
  `401` or "no such recipient". `NO KEY UPDATE` and not `UPDATE`: a refresh token rotation checks its foreign key to the
  user with a key-share lock, which `UPDATE` would block - a deadlock with the sessions deleted next.

Tests: `DeleteAccountTests` (both orders of the race held open on purpose), `TicketTransferTests`, `delete-account.spec.ts`.
