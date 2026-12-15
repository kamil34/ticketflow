# Audit log

Who created, edited or cancelled an event, and when an admin or staff account signed in or got another password. Admins see it under
`/admin/audit`.

## API

`GET /api/admin/audit?action=&page=1&pageSize=50` (admin): newest first, optionally one action only
(`event.created`, `event.updated`, `event.cancelled`, `session.signed_in`, `password.changed`, `password.reset`).

## How it works

- **Same transaction.** The handler adds the entry to the `DbContext` before its `SaveChanges`, so a change is never
  stored without its entry, and a lost race (`409`) leaves no entry behind.
- **Only real changes.** An edit lists the fields that changed, old and new value. Saving the form unchanged records nothing.
- **Append-only.** The app's database account has no right to change entries, and triggers on `audit_entries`
  refuse `UPDATE`, `DELETE` and `TRUNCATE` from everyone. One exception: the IP address of an entry older than 90 days
  may be set to null and nothing else. The app's account may update that one column, the trigger checks the age and that
  nothing else changed, and the worker's hourly retention does it. So a stolen connection can't erase the address of a
  recent sign-in.
- **Who.** The account id from the access token and the client IP (from the trusted proxy's `X-Forwarded-For`). There is no foreign
  key to `users`, so the history outlives an account. Name and e-mail are read from the account when the log is shown.
- **Not recorded:** customers' own actions, passwords and tokens.

## Limits

The app's [database account](database-account.md) can only read and add entries, and the trigger stops the owner from changing
them by accident. Whoever has the owner's password (only the migration step does) can still drop the trigger; protecting
against that needs shipping the entries elsewhere. Entries are kept forever, their
IP addresses 90 days.

## Tests

`AuditLogTests` (integration, real PostgreSQL): entries of create, edit and cancel, unchanged and refused edits leave
nothing, staff sign-ins are recorded and customers' are not, only admins may read, the trigger refuses changes, and only old IP addresses can be cleared.
`AuditEntryTests` (unit): long texts are cut without breaking a character.
