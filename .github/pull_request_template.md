## Summary

<!-- What does this PR change and why? Link the issue it closes, e.g. "Closes #123". -->

## Type of change

- [ ] `feat` - new feature
- [ ] `fix` - bug fix
- [ ] `refactor` / `perf` - no behaviour change / performance
- [ ] `test` - tests only
- [ ] `docs` - documentation only
- [ ] `build` / `ci` / `chore` - tooling, dependencies, pipelines
- [ ] Breaking change (API contract, message contract, configuration or database schema)

## How has this been tested?

<!-- Commands you ran, scenarios you checked manually (e.g. two browsers on the same event), screenshots for UI changes. -->

- [ ] `dotnet test` (unit + integration)
- [ ] `npm run lint && npm test && npm run build` in `web/`
- [ ] Manually via `docker compose up --build`

## Checklist

- [ ] PR title follows [Conventional Commits](https://www.conventionalcommits.org/) (`feat(api): ...`)
- [ ] Tests added or updated for new behaviour / bug fixes
- [ ] `dotnet format --verify-no-changes` passes
- [ ] EF Core migration added if the model changed (and it is backward compatible with the running version)
- [ ] Message contracts in `TicketFlow.Contracts` stay backward compatible (or the change is versioned)
- [ ] Docs updated (README, ADR in `docs/adr`, `.env.example`, k8s manifests) where relevant
- [ ] No secrets, credentials or personal data committed
