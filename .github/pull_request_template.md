## Summary

<!-- What does this PR change and why? Link the issue it closes, e.g. "Closes #123". -->

## Type of change

- [ ] New feature
- [ ] Bug fix
- [ ] Refactoring or performance, no behaviour change
- [ ] Tests or documentation only
- [ ] Tooling, dependencies, pipelines
- [ ] Breaking change (API contract, message contract, configuration or database schema)

## How has this been tested?

<!-- Commands you ran, scenarios you checked manually (e.g. two browsers on the same event), screenshots for UI changes. -->

- [ ] `dotnet test` (unit + integration)
- [ ] `npm run lint && npm test && npm run build` in `web/`
- [ ] Manually via `docker compose up --build`

## Checklist

- [ ] PR title says what changes in plain words (see [CONTRIBUTING.md](../CONTRIBUTING.md#commit-messages))
- [ ] Tests added or updated for new behaviour / bug fixes
- [ ] `dotnet format --verify-no-changes` passes
- [ ] EF Core migration added if the model changed (and it is backward compatible with the running version)
- [ ] Message contracts in `TicketFlow.Contracts` stay backward compatible (or the change is versioned)
- [ ] Docs updated (README, ADR in `docs/adr`, `.env.example`, k8s manifests) where relevant
- [ ] No secrets, credentials or personal data committed
