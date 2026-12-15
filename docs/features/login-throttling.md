# Limit of wrong passwords per account

The rate limiter on `/api/auth/*` counts per IP address. Guessing one account's password from many addresses goes
around it, so failures are also counted per account: 10 within 15 minutes (`LoginThrottle:MaxFailures`,
`LoginThrottle:Window`). The next attempt gets `429 User.TooManyAttempts` with `retryAfterSeconds`, and the password
isn't checked at all.

- Counted before the password is checked, with one `INSERT ... ON CONFLICT DO UPDATE ... RETURNING`. Counting after
  a failure would let parallel guesses all pass the check first.
- The right password is refused too while blocked. Otherwise the block would tell an attacker which guess was right.
- Same for e-mails without an account, so the limit doesn't tell which ones exist.
- The window starts at the first failure and attempts made while blocked don't extend it.
- Signing in, changing the password and resetting it clear the count.
- `POST /api/auth/change-password` shares the count: a stolen access token isn't a way to guess the password.
- In PostgreSQL, so all API replicas count together. The key is a SHA-256 of the e-mail, because people also type
  passwords into that field. Rows older than a day are deleted by the worker's retention.
- The first blocked attempt of a window is logged as a warning, with the hash.

## The trade-off

Anyone who knows an e-mail can keep its sign-in blocked by sending wrong passwords. Devices that are already signed
in keep working, the block ends after 15 minutes, and a password reset by e-mail clears it. A stubborn attacker can
block it again right after. Telling a known device apart with a signed cookie would solve that; not done.

Guesses are limited to 960 a day per account, so the password policy still has to do its part. One password tried on
many accounts (spraying) is not caught here, only by the per-IP limit.

Attempts in progress count as failures until they succeed, so more than 10 sign-ins to one account at the very
same moment would be refused. Scripts should sign in once and reuse the token.

Tests: `LoginThrottleTests`, `PasswordResetTests.Reset_LetsTheOwnerSignIn_WhileGuessingHasBlockedTheAccount`.
