# Database account of the app

The API and the worker don't connect to PostgreSQL as the owner of the schema. They use `ticketflow_app`, so an
SQL injection or a stolen connection string can't drop tables, change the schema or rewrite the audit log.

| | `ticketflow` (owner) | `ticketflow_app` |
|---|---|---|
| Used by | migration step only | API, worker |
| Schema changes | yes | no |
| Rows | all | `SELECT`, `INSERT`, `UPDATE`, `DELETE` |
| `audit_entries` | all, but the triggers refuse changes | `SELECT`, `INSERT`, `UPDATE` of `IpAddress` (only to clear it after 90 days, checked by a trigger) |
| `__EFMigrationsHistory` | all | nothing |

## How it works

`--migrate-only` runs the migrations (and the seed) as the owner, then creates the account or updates its password and
resets its rights, in one transaction. It runs after every migration, so new tables are covered without a list to
maintain. Settings: `Database:AppUser:Name` and `Database:AppUser:Password` (12+ printable ASCII characters).
Without a name nothing happens, e.g. with `dotnet run` against a local database.

- The password is hashed (SCRAM-SHA-256) before it is sent, so it can't show up in a server log.
- An account with more rights (superuser, creates roles, owns tables, member of another role) is refused:
  the limits wouldn't mean anything.
- Two migration steps at once wait for each other on an advisory lock.

Where it runs: the `migrate` service in docker compose, the `db-migrate` Job in Kubernetes (the owner's password is in a
Secret the app pods don't mount) and the migrate job in Azure.

A `.env` made from an older `.env.example` has no `POSTGRES_APP_PASSWORD`; compose then uses its local default.

## Tests

The integration tests migrate as the owner and then run the API and the consumers with the limited account, so a
missing right fails them. `DatabaseAppUserTests` checks what the account can't do, that provisioning again takes
extra rights back, and which accounts and passwords are refused.

`python3 deploy/check.py` fails when anything but the migration step (and PostgreSQL itself) gets the owner's password.
Run it after changing the deployment files; it isn't part of CI.

Not tried yet: a real Azure server and a real cluster.
