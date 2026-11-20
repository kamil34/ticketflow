# Contributing

Thanks for looking at TicketFlow. This covers local setup, branch and commit conventions and what a PR needs
before it can be merged. For CI/CD, releases and dependency updates see [docs/engineering.md](docs/engineering.md).

## Local setup

You need:

- the [.NET SDK](https://dotnet.microsoft.com/download), version pinned in [`global.json`](global.json) (10.0.x)
- [Node.js](https://nodejs.org/) 24 and npm
- Docker, for the infrastructure containers and the integration tests (Testcontainers)

```bash
git clone https://github.com/kamil34/ticketflow.git && cd ticketflow
dotnet tool restore                                  # dotnet-ef

# everything in containers
docker compose up --build

# ...or only the infrastructure, and the apps from your IDE / terminal
docker compose -f docker-compose.infra.yml up -d     # PostgreSQL, RabbitMQ, Redis, Mailpit, Jaeger
dotnet run --project src/TicketFlow.Api              # migrates + seeds in Development
dotnet run --project src/TicketFlow.Worker
cd web && npm ci && npm run dev
```

Recommended editor extensions are in [`.vscode/extensions.json`](.vscode/extensions.json).

## Branches

- `main` is always releasable and protected. No direct pushes.
- Branch from `main` with a name that says what it is: `feat/seat-map-legend`, `fix/expired-hold-410`,
  `docs/adr-outbox`, `chore/bump-efcore`.
- Open the PR early (drafts are fine) and keep it small.
- PRs are squash-merged, so the PR title becomes the commit on `main` and has to be a Conventional Commit.
- If your branch falls behind, rebase on `main` or merge it in. CI must be green on the latest commit.

## Commit messages

[Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/):

```
<type>(<optional scope>): <short summary in imperative mood>

<optional body: what and why>

<optional footer: BREAKING CHANGE: ..., Closes #123>
```

Types: `feat`, `fix`, `refactor`, `perf`, `test`, `docs`, `build` (build system, dependencies, Dockerfiles),
`ci` (GitHub Actions) and `chore` (anything else that doesn't touch `src/` or `web/src/`).

Scopes I use: `api`, `worker`, `domain`, `infra`, `web`, `k8s`, `deps`. Examples:
`feat(api): add seat hold extension endpoint`, `fix(worker): ack message after inbox insert`.
Breaking changes get a `!` (`feat(api)!: ...`) and a `BREAKING CHANGE:` footer.

## Before opening a PR

Backend:

```bash
dotnet build
dotnet format                                        # CI runs: dotnet format --verify-no-changes
dotnet test --project tests/TicketFlow.UnitTests     # fast, no Docker
dotnet test                                          # everything, integration tests need Docker
```

Frontend (`web/`):

```bash
npm ci
npm run lint                                         # oxlint
npm test                                             # Vitest + Testing Library
npm run typecheck
npm run build
```

### Migrations

The EF Core model is in `TicketFlow.Infrastructure`. If you change entities or their configuration, add a migration:

```bash
dotnet tool restore
dotnet ef migrations add <DescriptiveName> \
  -p src/TicketFlow.Infrastructure -s src/TicketFlow.Infrastructure -o Persistence/Migrations
```

- Commit it with the model change and read the generated SQL (`dotnet ef migrations script`).
- It has to work with the version that's currently deployed (expand, migrate, contract). In Kubernetes the
  `db-migrate` Job runs while pods of the previous version may still be up.
- Don't edit a migration that's already on `main`. Add a new one.

### Message contracts

Types in `TicketFlow.Contracts` go out over RabbitMQ and may be consumed by an older or newer Worker. Add
fields in a backward-compatible way. Don't rename or remove fields without versioning the message.

## PR checklist

The [PR template](.github/pull_request_template.md) has the full list. Roughly:

- CI is green (build, format, tests, frontend lint/build, CodeQL).
- New behaviour and bug fixes have tests.
- Migrations and docs (README, ADRs in `docs/adr`, `.env.example`, k8s manifests) are updated if they need to be.
- Bigger design decisions get a short ADR in [`docs/adr`](docs/adr).

Use the issue templates for bugs and feature requests. Security problems go through
[SECURITY.md](SECURITY.md), not public issues.

## License

By contributing you agree your changes are licensed under the [MIT License](LICENSE).
