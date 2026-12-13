# Audit log

Who created, edited or cancelled an event, and when an admin or staff account signed in. Admins see it under
`/admin/audit`.

## API

`GET /api/admin/audit?action=&page=1&pageSize=50` (admin): newest first, optionally one action only
(`event.created`, `event.updated`, `event.cancelled`, `session.signed_in`).

## How it works

- **Same transaction.** The handler adds the entry to the `DbContext` before its `SaveChanges`, so a change is never
  stored without its entry, and a lost race (`409`) leaves no entry behind.
- **Only real changes.** An edit lists the fields that changed, old and new value. Saving the form unchanged records nothing.
- **Append-only.** A trigger on `audit_entries` refuses `UPDATE`, `DELETE` and `TRUNCATE`.
- **Who.** The account id from the access token and the client IP (from the trusted proxy's `X-Forwarded-For`). There is no foreign
  key to `users`, so the history outlives an account. Name and e-mail are read from the account when the log is shown.
- **Not recorded:** customers' own actions, passwords and tokens.

## Limits

The app connects as the owner of the table, so whoever has its database password can drop the trigger. Protecting
against that needs a separate database role or shipping the entries elsewhere. Entries hold IP addresses
of admin and staff accounts and are kept forever; there's no retention job yet.

## Tests

`AuditLogTests` (integration, real PostgreSQL): entries of create, edit and cancel, unchanged and refused edits leave
nothing, staff sign-ins are recorded and customers' are not, only admins may read, the trigger refuses changes.
`AuditEntryTests` (unit): long texts are cut without breaking a character.
