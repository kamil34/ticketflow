# Engineering notes

How code gets from a branch to a running cluster. Local setup, commands and commit format are in
[CONTRIBUTING.md](../CONTRIBUTING.md).

## Branches and PRs

`main` is always releasable. Work happens on short-lived branches merged through pull requests. Every PR runs CI and CodeQL, and the
[PR template](../.github/pull_request_template.md) has the checklist (tests, migrations, contracts, docs).
[CODEOWNERS](../.github/CODEOWNERS) asks for the owner's review.

PR and commit titles say what changes in plain words ([CONTRIBUTING.md](../CONTRIBUTING.md#commit-messages)), which
keeps the history on `main` readable and the generated release notes useful.

A ruleset on `main` blocks force pushes and deleting the branch. With more people I'd add: PR required, `CI` and
`CodeQL` must pass, branch up to date, conversations resolved.

## CI/CD

```mermaid
flowchart LR
    PR[Pull request] --> CI["CI<br/>build, format, unit + integration tests<br/>web lint, test, build<br/>Docker build (no push)"]
    PR --> CQ[CodeQL<br/>C# + TypeScript]
    CI --> M{Merge to main}
    CQ --> M
    M --> IMG["CI on main: push images to GHCR<br/>:sha and :latest"]
    M --> TAG[git tag vX.Y.Z]
    TAG --> REL["Release workflow<br/>images :X.Y.Z, :X.Y, :latest<br/>GitHub Release + notes"]
    REL --> K8S["Kubernetes<br/>kustomize edit set image ... :X.Y.Z<br/>kubectl apply -k deploy/k8s"]
    IMG -.-> K8S
```

- [`ci.yml`](../.github/workflows/ci.yml) runs on PRs and pushes to `main`. .NET build, `dotnet format` check,
  unit and integration tests (Testcontainers), frontend lint/test/build and Docker image builds. On `main`
  it also pushes `ghcr.io/kamil34/ticketflow/{api,worker,web}` tagged `:<sha>` and `:latest`.
- [`codeql.yml`](../.github/workflows/codeql.yml) runs on PRs, pushes to `main` and weekly. It uses the
  `security-and-quality` queries for C# (manual build with the SDK from `global.json`) and JS/TS.
- [`release.yml`](../.github/workflows/release.yml) runs on tags `v*.*.*`. It builds and pushes images tagged
  with the version and creates the GitHub Release.
- [`e2e.yml`](../.github/workflows/e2e.yml) runs nightly and on demand: Playwright against `docker compose`, then
  fails if the API, Worker or migration logged an error or a message ended in a dead-letter queue.
- [`screenshots.yml`](../.github/workflows/screenshots.yml) runs on demand and regenerates the README screenshots
  from a freshly seeded stack (download the `screenshots` artifact and commit the images).

All workflows use least-privilege `GITHUB_TOKEN` permissions. Write access is only where needed:
`packages` for image pushes, `security-events` for CodeQL, `contents` for releases.

## Releases

Semantic Versioning. A release is a tag on `main`:

```bash
git switch main && git pull
git tag -a v1.2.0 -m "v1.2.0"
git push origin v1.2.0
```

The [release workflow](../.github/workflows/release.yml) then builds the `api`, `worker` and `web` images and
pushes them to GHCR as `1.2.0`, `1.2`, `latest` and the full commit SHA (pre-releases like `v1.3.0-rc.1` only
get their exact version), and creates a GitHub Release with notes generated from the merged PRs since the
previous tag.

To deploy a specific version instead of `latest`, pin the tags in the Kustomize overlay:

```bash
cd deploy/k8s
kustomize edit set image ghcr.io/kamil34/ticketflow/api=ghcr.io/kamil34/ticketflow/api:1.2.0
# same for -worker and -web, then
kubectl apply -k .
```

Version bump: a fix is a patch, a new feature a minor, and a major for anything breaking (API, message contract, or a
schema change that isn't backward compatible).

## Dependencies

[Dependabot](../.github/dependabot.yml) opens weekly PRs on Mondays for NuGet (central versions in
`Directory.Packages.props`, grouped into `Microsoft.*`/`System.*`, OpenTelemetry, Serilog and test packages),
npm in `web/` and `e2e/` (dev dependencies grouped, React packages grouped), GitHub Actions (all in one PR) and the
Docker base images of the API, Worker and web Dockerfiles, which are pinned by digest, so an update changes tag and digest
together. They go through the same CI as any PR; a Playwright update also gets an E2E run before it's merged. Major
versions are ignored there and upgraded by hand, checked against the upstream changelog.

## Security scanning

CodeQL on every PR, on `main` and weekly (so new queries catch old code). Dependabot alerts. Secret scanning with
push protection. CodeQL and secret scanning need a public repository (or GitHub Advanced Security), so the CodeQL job
skips itself while the repository is private. Vulnerabilities get reported privately, see [SECURITY.md](../SECURITY.md).
