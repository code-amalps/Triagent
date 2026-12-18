# Changelog

All notable changes to TokenGate are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). See
[docs/RELEASING.md](docs/RELEASING.md) for the policy and the release process.

## [Unreleased]

### Added

- **P14 verification attempt:** added `docs/operations/2026-12-18-p14-preflight.md` and
  `docs/operations/spend-ledger.json` (`$0.00` real-provider spend; cap variable absent). P14
  preflight found `gh`, the Docker daemon, `kind`, `helm`, `az`, `ffmpeg`/Playwright and all
  real-provider/embedding credentials unavailable or absent, so CI checks, `verify-docker`,
  `azure-whatif`, real benchmark/embedding runs and demo GIF capture were blocked with exact human
  commands; no real-provider result or new verification claim was added.
- **P13 verification workflows:** `.github/workflows/verify-docker.yml` (manual dispatch plus
  weekly) runs the Compose smoke test, Redis Stack HNSW live test and kind 2-replica smoke with
  uploaded artifacts; `.github/workflows/azure-whatif.yml` runs read-only Bicep build/what-if
  when Azure repository secrets exist. Neither workflow was executed in the development
  environment (`gh`/Docker/Azure credentials unavailable), so this is not verification evidence
  yet.
- **P13 Engram joint-benchmark scaffold:** task-set validation, E0/E1 protocol scripts
  (`scripts/engram-bench.ps1`), TokenGate request attribution/export queries, paired reductions
  with bootstrap CIs and a report generator (`src/TokenGate.Benchmark/EngramBenchmark.cs`).
  Tested end-to-end against the mock provider only; see `bench/engram/README.md` and
  `docs/benchmark/engram-mock.md`. Not an Engram measurement.
- Planned for 1.1: external (shared) rate limiting, verified Redis Stack HNSW, GenAI
  OpenTelemetry spans and an OIDC/Entra integration. See [ROADMAP.md](ROADMAP.md).

## [1.0.0] - 2026-12-14

The first stable release: an OpenAI-compatible gateway with caching, routing, attribution,
budgets, logging, evaluation and the operational story to run it.

### Added

- **Gateway:** OpenAI-compatible `POST /v1/chat/completions` (streaming and non-streaming),
  `POST /v1/embeddings`, model listing, structured OpenAI-format errors, request ids and
  per-key authentication. The development key prefixes are `tg_` (tenant) and `tg_admin_`
  (admin).
- **Exact cache:** tenant-scoped keys (`tg:cache:`), TTL, temperature guard, fail-open Redis or
  in-memory backends, `x-tg-cache` status and manual refresh/purge.
- **Semantic cache:** embedding-based reuse (`tg:semantic:`), threshold tuning, Redis Stack
  HNSW when available and an in-memory fallback.
- **Routing:** alias chains, fallback, retries, circuit breaking, cost/latency policies,
  experiments with sticky assignment and a persisted version history.
- **Usage and cost:** request rows, token and cost attribution by tenant/team/app/feature/model,
  effective-dated pricing, CSV/JSON exports and an admin query API.
- **Budgets:** soft and hard monthly limits, Redis or database spend counters, alerts and a
  structured `budget_exceeded` rejection.
- **Dashboard:** Angular console with overview, spend, cache/routing, requests, evaluations,
  budgets, access management, audit log and settings; dark/light themes, admin/viewer roles.
- **Logging and evaluation:** opt-in payload logging with redaction and retention, user hashing,
  LLM-as-judge evaluation with sampling and A/B comparison.
- **Operations (P10c):** `--migrate`, `--backup` and `--restore` CLI modes; separate SQL Server
  migration set; Helm migration Job; config export/import; SLOs and four Azure Monitor alert
  rules; gateway health endpoint and dashboard specification; degradation matrix; provider and
  gateway key rotation procedures; executed SQLite and SQL Server backup/restore rehearsal.
- **Delivery:** multi-stage Dockerfiles, Docker Compose, Helm chart with HPA/PDB/probes,
  kind smoke test, Bicep template for Container Apps + Azure SQL + Redis + Key Vault +
  Application Insights, and CI for .NET, the dashboard, Bicep, Helm, containers, secrets and
  dependency vulnerabilities.
- **Benchmark harness:** deterministic mock workload, capped real-provider probe and generated
  report with confidence intervals, cost and quality tables. Committed numbers come only from
  the generated artifacts.

### Changed

- `ApiKeys.TeamId -> Teams` uses `NO ACTION` on SQL Server to avoid multiple cascade paths; the
  API already refuses to delete a team that still has keys or budgets. SQLite receives the
  matching migration.
- Database schema changes are applied with EF Core migrations for both providers. SQL Server no
  longer uses `EnsureCreated`.
- The Helm chart stores database and Redis connection strings in a Secret, not a ConfigMap.

### Security

- Gateway keys are stored as hashes; plaintext is shown once.
- Admin and viewer roles are separate from gateway keys; all admin routes are role-checked.
- Provider credentials and the user-hash secret are environment/Key Vault values, never stored
  in the database, config export bundles or logs.
- Config export excludes gateway keys, key hashes and provider credentials.

### Known limitations

- The real-model benchmark, live Redis Stack HNSW, Docker/kind smoke test, Azure deployment,
  OIDC/Entra and a real provider outage were not executed in the development environment. See
  [docs/LIMITATIONS.md](docs/LIMITATIONS.md).
- Rate limiting is process-local; with N replicas the effective limit is roughly N times the
  configured value.
- Semantic cache sharing requires Redis Stack; plain Redis gives each replica its own index.

[Unreleased]: https://github.com/code-amalps/Triagent/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/code-amalps/Triagent/releases/tag/v1.0.0
