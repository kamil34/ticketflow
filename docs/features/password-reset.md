# Password reset by e-mail

A user who forgot the password asks for a link on `/forgot-password`, gets an e-mail and sets a new password on
`/reset-password`.

The link carries the token after `#` (`/reset-password#token=…`): browsers never send the fragment to a server, so
it stays out of nginx and proxy access logs and out of `Referer` headers. The page still reads `?token=` from links
sent before this change.

## API

- `POST /api/auth/password-reset` with `{ "email" }`: always `202`, whether the account exists or not.
- `POST /api/auth/password-reset/confirm` with `{ "token", "newPassword" }`: `204`, or `400` with
  `PasswordReset.InvalidToken` for an unknown, used or expired link (one message for all three), or the usual
  password rule errors (same rules as registration).
- Both are behind the per-IP auth rate limit.

## How it works

1. The API looks the e-mail up. For an existing account it records the request on the user and raises
   `PasswordResetRequested`, which goes through the outbox. Nothing else: no token, no e-mail in the request. The
   answer is the same `202` either way, so the endpoint can't be used to find out who has an account.
2. The worker (`PasswordResetEmailConsumer`) creates the token: 256 random bits. Only its SHA-256 hash is stored
   (`password_reset_tokens`), the raw token exists only in the e-mail - not in the API, the outbox or the broker. Older
   unused links of the user are deleted, so only the newest one works. Token and e-mail are in the inbox transaction:
   if sending fails, the token is rolled back and the message retried.
3. The reset claims the token with one conditional `UPDATE ... WHERE used_at IS NULL AND expires_at > now`, so two
   requests with the same link can't both win. Then the password is set and every refresh token of the account is
   revoked - whoever knew the old password may hold a session.

The three writes of the reset (claim, password, sessions) run in one transaction: either the link is used and the
password changed with every session ended, or nothing happened.

After a change or a reset:

- The owner gets an e-mail (`PasswordChanged` through the outbox, `PasswordChangedEmailConsumer`) with the time and a link
  to set another password, so a change that wasn't theirs doesn't go unnoticed. It goes to the account's address;
  someone who also reads that mailbox can delete it.
- Every unused reset link of the account is deleted. An old link from the mailbox would undo the change.
- Changes of admin and staff passwords are in the [audit log](audit-log.md).

Two changes at the same moment: `xmin` on the user lets one through, the other gets `409 User.ConcurrentUpdate`. A reset
that loses is rolled back, so its link still works.

Limits: a link is valid for 30 minutes and works once; one reset e-mail per account per 2 minutes, so a stranger
can't flood someone's inbox. `xmin` on the user makes the cooldown hold for parallel requests too.

Known trade-off: for an existing account the request does a write, for an unknown one it doesn't, so the answer time
differs slightly. The rate limit makes measuring it slow; a constant-time variant would need a queue in front.

## Tests

- Unit: the 2-minute cooldown, token lifetime.
- Integration (`PasswordResetTests`): unknown e-mail answers `202` and queues nothing; two requests queue one e-mail;
  the link from the e-mail changes the password, the old password stops working and an open session can't refresh
  any more; a used, expired or unknown token and a weak password are refused; only the newest link works.
- Integration (`PasswordChangedTests`): one e-mail per change, earlier links refused, the race, the audit entries.
- E2E (`password-reset.spec.ts`): the whole flow in the browser, with the e-mail read from Mailpit's API.
