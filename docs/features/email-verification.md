# Confirming the e-mail address

Anyone can register with any address. Until the owner of the mailbox confirms it, the account can do everything
except receive tickets from others.

- Registering raises `EmailVerificationRequested` (outbox). The worker creates the token, 256 random bits stored only as a
  SHA-256 hash, and sends the link. Valid 24 hours, works once, only the newest one works. The token is after `#`
  in the link (`/verify-email#token=…`), so it never reaches a server log; see [password reset](password-reset.md).
- `POST /api/account/email-verification` sends it again: at most one per 2 minutes, `202` either way.
- `POST /api/account/email-verification/confirm` with `{ "token" }`: `204`, or `400 EmailVerification.InvalidToken` for an
  unknown, used, expired or replaced link and for a link of another account.
- Confirming needs a session of the same account, not only the link. Otherwise someone could register with a stranger's
  address and wait for the stranger to click the link: the account would be confirmed and its password known to the attacker.
- The page confirms on a click, because mail scanners open links too.
- A password reset confirms the address as well, its link came from the same mailbox, and ends every other session.
- `ticket transfer` answers the same for an unconfirmed address as for an unknown one.

Accounts from before this feature are unconfirmed until their owner opens a link. The seeded demo accounts are confirmed.

Not done: an unconfirmed account still gets its own e-mails (tickets, reminders), so a stranger's mailbox can get mail
about a purchase somebody else made. Requiring confirmation before buying would stop that, at the cost of a step in the
purchase.

Tests: `EmailVerificationTests`, `TicketTransferTests`, and `ticket-transfer.spec.ts` in the browser with the link from Mailpit.
