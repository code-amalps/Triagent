# Contributing to TokenGate

Thanks for helping. This is a small, opinionated project: keep changes focused, keep the tests
green, and do not invent benchmark or capacity numbers.

## Before you start

- Open an issue for anything larger than a typo or a one-line fix. Describe the problem, the
  expected behaviour and how you will verify it.
- Security issues go through the private process in [SECURITY.md](SECURITY.md), not a public
  issue.
- By participating you agree to the [Code of Conduct](CODE_OF_CONDUCT.md).

## What you need

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 10.0.x | API, tests, benchmark |
| Node.js | 24.x | Angular dashboard |
| Docker | current | Optional: images and Compose |
| SQL Server / LocalDB | 2022+ | Optional: SQL Server migration checks |
| PowerShell | 7 preferred; 5.1 works | Scripts on Windows |

The default developer path needs only .NET and Node: SQLite, the mock provider and the in-memory
cache. Redis, SQL Server and Azure are optional.

## Build and test

```bash
dotnet restore TokenGate.sln
dotnet build TokenGate.sln -c Release
dotnet test TokenGate.sln -c Release --no-build
dotnet format TokenGate.sln --verify-no-changes --no-restore
```

```bash
cd web/tokengate-ui
npm ci
npm run build
npm test -- --watch=false
```

Useful focused runs:

```bash
dotnet test tests/TokenGate.Api.Tests --filter FullyQualifiedName~Chat
dotnet test tests/TokenGate.Api.Tests --filter FullyQualifiedName~MigrationTests
./scripts/verify-operations.ps1          # migrate, cache, config transfer, backup, key, restore
./scripts/verify-sqlserver.ps1           # SQL Server migrate/backup/restore (LocalDB is enough)
```

The operations scripts are not load tests. Do not put their timings in the README or a CV.

## Code rules

- `TokenGate.Core` must not reference ASP.NET, EF Core, Redis or other infrastructure packages.
  It holds models, interfaces, options and pure logic.
- New behaviour needs a test alongside it. Bug fixes get a regression test.
- Cache, telemetry and budget-store failures must fail open; authentication and rate limiting
  fail closed. Do not turn a dependency outage into a request outage.
- Every cache key includes the tenant id. Never log prompts, keys, tokens or provider
  credentials in application logs.
- Follow the existing naming, nullable annotations, file-scoped namespaces and option-binding
  patterns. Treat warnings as errors; the build already does.
- Public API or configuration changes update `README.md`, `docs/CONFIGURATION.md` and
  `CHANGELOG.md` in the same pull request.
- Database changes need a migration for **both** providers, a note in `docs/MIGRATIONS.md` if the
  rollout is non-trivial, and `MigrationTests` green.
- Do not hand-edit benchmark tables. Regenerate them from the harness and commit the artifacts
  with the report.

## Commit and pull request

- Conventional commit prefixes: `feat:`, `fix:`, `docs:`, `test:`, `refactor:`, `perf:`,
  `build:`, `ci:`, `chore:`.
- One logical change per commit. Keep formatting-only changes separate from behaviour changes.
- The PR template asks for the problem, the change, the tests and any migration/rollback notes.
- CI must pass on Linux and Windows, plus the dashboard, Bicep, Helm, container and secret scans.
  Do not disable or skip a check to get green; fix the cause or explain why the check is wrong in
  the PR.

## Documentation

- `docs/` is the source of truth and is published to GitHub Pages by
  `.github/workflows/docs.yml`.
- Prefer a short procedure with exact commands over prose. Mark anything not executed as not
  executed.
- Keep relative links working: `mkdocs build` runs in CI, and a broken nav entry fails the build.

## Release work

Maintainers follow [docs/RELEASING.md](docs/RELEASING.md). Contributors do not tag releases.
