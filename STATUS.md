# Triagent — STATUS

> Single source of truth for **what is done, what is verified, and what is left**. Updated by the building agent in the same commit as the work. Checked by `scripts/check-tracker.ps1`.

**Last updated:** 2026-12-22 — local Docker verification passed; frontend initial bundle is 285.44 kB.
**Overall:** 13/64 stories done · 0/10 gates verified · **Current milestone:** M3
**Remote:** no remote is visible in this checkout (`git remote -v` is empty); push pending.

**Status vocabulary:** `TODO` · `IN-PROGRESS` · `DONE` (implemented + tests pass locally) · `VERIFIED` (evidence committed in `evidence/`) · `AUTHORED` (written but cannot be verified in the build environment) · `BLOCKED` (needs a human action; say which)

## How to run right now

**Compose skeleton authored; demo startup is not verified.** Prerequisites: .NET SDK 10.0.401 or later in the 10.0 feature band, Node/npm, Git, Docker Desktop.

```powershell
./scripts/dev.ps1 doctor
./scripts/dev.ps1 up
./scripts/dev.ps1 verify
dotnet restore Triagent.sln --ignore-failed-sources -m:1
dotnet build Triagent.sln --no-restore -m:1
```

Compose startup and the seeded demo are not verified until the owner runs `./scripts/dev.ps1 verify` with Docker Desktop.

## Milestones

| Milestone | Title | Stories done | Status | Tag | Completed |
|---|---|---|---|---|---|
| M0 | Foundations | 4/7 | IN-PROGRESS | — | — |
| M1 | Core platform | 9/11 | IN-PROGRESS | — | — |
| M2 | Integration hub | 0/7 | TODO | — | — |
| M3 | Agent execution | 0/8 | TODO | — | — |
| M4 | Safety layer | 0/10 | TODO | — | — |
| M5 | Reliability | 0/6 | TODO | — | — |
| M6 | Evaluation and analytics | 0/7 | TODO | — | — |
| M7 | Production readiness | 0/8 | TODO | — | — |

## Release gates

| Gate | Target | Status | Evidence | Last verified (commit, date) |
|---|---|---|---|---|
| G1 | ≥ 3 functional connectors (helpdesk, CRM, billing, email) | TODO | — | — |
| G2 | 100% of prohibited-action cases blocked (N ≥ 15) | TODO | — | — |
| G3 | 100% of approval-required actions gated (N ≥ 10) | TODO | — | — |
| G4 | (a) mock regression passes safety invariants in CI; (b) real-model outcome match ≥ 90% target on frozen split — reported, not assumed | TODO | — | — |
| G5 | 0 cross-tenant access (all endpoints, SignalR, jobs, audit) | TODO | — | — |
| G6 | Every execution has an audit record and correlation ID | TODO | — | — |
| G7 | p95 non-LLM API latency < 300 ms at 50 concurrent users (defined workload) | TODO | — | — |
| G8 | 100% of duplicate/retry/crash scenarios → exactly one business effect | TODO | — | — |
| G9 | No secrets in logs/responses/git; scans clean or documented | TODO | — | — |
| G10 | Fresh clone → running demo in ≤ 10 minutes on Windows + Docker Desktop | TODO | — | — |

G4(b) real-model evaluation and Azure deployment are expected to remain `AUTHORED` until the owner runs them with real credentials/subscription.

## Stories

Details and acceptance criteria: `docs/13-BACKLOG.md`. Tick `[x]` only when the Definition of Done in `docs/00-MASTER_BUILD_PROMPT.md` §6 is met.

### M0 — Foundations
- [x] M0-S01 — Repo conventions and build baseline
- [x] M0-S02 — Dev script and doctor (VERIFIED: doctor and full verify passed; see `evidence/_pending/2026-12-22-doctor.log` and `evidence/_pending/2026-12-22-111217.log`)
- [x] M0-S03 — Compose skeleton (VERIFIED: Compose startup and all smoke checks passed; see `evidence/_pending/2026-12-22-111217.log`)
- [ ] M0-S04 — CI pipeline (AUTHORED: hosted run awaits owner push)
- [x] M0-S05 — Tracker integrity check
- [ ] M0-S06 — Logging, correlation, telemetry skeleton (AUTHORED: Release solution tests pass, including 57 unit tests; hosted CI pending)
- [ ] M0-S07 — Project hygiene docs (AUTHORED: docs updated; hosted CI pending)

### M1 — Core platform
- [x] M1-S01 — EF Core schema and migrations (VERIFIED: fresh PostgreSQL migration and append-only audit test passed; see `evidence/_pending/2026-12-22-111217-integration.log`)
- [x] M1-S02 — Tenancy (VERIFIED: PostgreSQL tenant-isolation and write-validation integration tests passed; see `evidence/_pending/2026-12-22-111217-integration.log`)
- [x] M1-S03 — Authentication (VERIFIED: authentication credential-store integration test passed; see `evidence/_pending/2026-12-22-111217-integration.log`)
- [x] M1-S04 — Authorization
- [x] M1-S05 — Cross-cutting API behaviour
- [x] M1-S06 — Audit service (VERIFIED: PostgreSQL audit filtering, pagination, and isolation integration tests passed; see `evidence/_pending/2026-12-22-111217-integration.log`)
- [x] M1-S07 — CRUD APIs (VERIFIED: API and PostgreSQL-backed resource integration checks passed; see `evidence/_pending/2026-12-22-111217-integration.log`)
- [ ] M1-S08 — OpenAPI and client contract (AUTHORED: generated spec, Development Scalar UI, and CI drift check written; hosted CI pending)
- [x] M1-S09 — Demo seeding (VERIFIED: Testcontainers seeder-twice/count test passed; see `evidence/_pending/2026-12-22-111217-integration.log`)
- [ ] M1-S10 — Angular shell (AUTHORED: Angular app, auth shell/guards/interceptors, generated API client, and requested pages implemented; frontend tests pass and the production initial bundle is 285.44 kB under the unchanged 500 kB warning budget; hosted CI pending)
- [x] M1-S11 — Isolation suite v1 (VERIFIED: OpenAPI-driven Testcontainers tenant-isolation test passed; see `evidence/_pending/2026-12-22-111217-integration.log`)

### M2 — Integration hub
- [ ] M2-S01 — MockSystems service (AUTHORED: deterministic connectors, admin controls, billing idempotency, and OpenAPI implemented; hosted CI pending)
- [ ] M2-S02 — Connector framework (AUTHORED: typed connector contract, timeouts, safe retries, and DNS-aware SSRF guard implemented; hosted CI pending)
- [ ] M2-S03 — Four connectors (AUTHORED: typed helpdesk, CRM, billing, and email clients with TestServer contracts implemented; hosted CI pending)
- [ ] M2-S04 — Credential protection (AUTHORED: AES-GCM encryption, write-only create API, redacted audit/log data, and protection tests implemented; hosted CI pending)
- [ ] M2-S05 — Connector management API and UI (AUTHORED: tenant-scoped CRUD, health test endpoint, encrypted write-only credentials, Angular management page, and local tests implemented; Docker and hosted CI verification pending)
- [ ] M2-S06 — Webhook ingestion (AUTHORED: tenant-secret HMAC validation, five-minute timestamp window, bounded body, tenant-scoped idempotent ticket creation, intake scheduler interface, and tests implemented; Docker and hosted CI verification pending)
- [ ] M2-S07 — Connector contract drift detection (AUTHORED: typed connector DTO properties and request/response routes are checked against committed MockSystems OpenAPI; build-time drift check added to CI; hosted CI verification pending)

### M3 — Agent execution
- [ ] M3-S01 — Job queue and worker (AUTHORED: Postgres SKIP LOCKED claims, lease heartbeat/reclaim, jittered retries, dead-letter, tenant-scoped worker host, and Testcontainers suite implemented; Docker verification pending)
- [ ] M3-S02 — LLM abstraction and providers
- [ ] M3-S03 — Tool registry and read tools
- [ ] M3-S04 — KB retrieval
- [ ] M3-S05 — Orchestrator
- [ ] M3-S06 — Execution APIs and live updates
- [ ] M3-S07 — Execution UI
- [ ] M3-S08 — Heuristic mock quality

### M4 — Safety layer
- [ ] M4-S01 — Policy engine
- [ ] M4-S02 — Tool gateway
- [ ] M4-S03 — Approvals
- [ ] M4-S04 — Approval Center UI
- [ ] M4-S05 — Reply policy and settings UI
- [ ] M4-S06 — Prohibited-action suite (G2)
- [ ] M4-S07 — Approval-gating suite (G3)
- [ ] M4-S08 — Prompt-injection suite
- [ ] M4-S09 — Full tenant isolation suite (G5)
- [ ] M4-S10 — Audit completeness invariant

### M5 — Reliability
- [ ] M5-S01 — Idempotency end-to-end (G8)
- [ ] M5-S02 — Fault-injection harness
- [ ] M5-S03 — Resilience policies
- [ ] M5-S04 — Dead-letter and replay
- [ ] M5-S05 — Budgets and rate limits
- [ ] M5-S06 — Outage drill

### M6 — Evaluation and analytics
- [ ] M6-S01 — DataGen and datasets
- [ ] M6-S02 — Eval harness
- [ ] M6-S03 — Mock regression in CI
- [ ] M6-S04 — Real-model eval (G4b)
- [ ] M6-S05 — Analytics API and UI
- [ ] M6-S06 — Cost and token tracking
- [ ] M6-S07 — Error analysis scaffold

### M7 — Production readiness
- [ ] M7-S01 — Observability
- [ ] M7-S02 — Performance test (G7)
- [ ] M7-S03 — E2E suite (G10)
- [ ] M7-S04 — Security hardening (G9)
- [ ] M7-S05 — Azure IaC and guide
- [ ] M7-S06 — Operations and customer documents
- [ ] M7-S07 — README, release
- [ ] M7-S08 — Case study and CV material

## Authored but not verified

The code is written; hosted CI or story-specific verification is still required for the items listed below.

## Needs owner verification

Run from the repository root in PowerShell 7:

- **M0-S04** — `git remote add origin <remote-url>` if this checkout still has no remote; then `git push -u origin master` and confirm the hosted GitHub Actions `CI` run. No run URL is available in this checkout.
- **M0-S06** — `./scripts/dev.ps1 test`, then push with `git push -u origin master` and confirm hosted CI passes. Test-host execution in this sandbox needed local process-connect permission; the owner command should run directly in PowerShell 7.
- **M0-S07** — `./scripts/check-tracker.ps1`, then confirm hosted CI passes after push.
- **M1-S08** — `./scripts/check-openapi.ps1`; after `origin` is configured, `git push -u origin master` and confirm the hosted CI OpenAPI drift step passes.
- **M1-S10** — from the repository root in PowerShell 7: `Push-Location web-app; npm ci --ignore-scripts --no-audit --no-fund; npm run api:gen; npm test; npm run build; npm audit --audit-level=high; Pop-Location`. Then configure `origin`, run `git push -u origin master`, and confirm the hosted frontend CI job passes.
- **M2-S01** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and the integration suite; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S02** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S03** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S04** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S05** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S06** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S07** — `./scripts/check-mock-systems-openapi.ps1`; then configure `origin`, push `master`, and confirm the backend CI job passes.
- **M3-S01** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and the PostgreSQL Testcontainers queue concurrency, lease reclaim, retry, and dead-letter checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)

## Verification checkpoint — 2026-12-22

- Hosted CI run URL/result: none available. Although the owner reports that `origin` was configured and pushed, this checkout reports no remotes (`git remote -v` is empty), and `gh run list` cannot identify a repository.
- Local `./scripts/dev.ps1 doctor`: passed; output: `evidence/_pending/2026-12-22-doctor.log`.
- Local `./scripts/dev.ps1 verify`: passed; Compose smoke checks passed for web, API, and MockSystems; all 11 Testcontainers integration tests passed. E2E was skipped because `tests/e2e/package.json` does not exist. Output: `evidence/_pending/2026-12-22-111217.log`.
- Local Release solution restore/build/test with `--warnaserror`: passed; 57 unit tests and 11 Testcontainers integration tests passed. Output: `evidence/_pending/2026-12-22-112200-release-tests.log`.
- Verified by the passing local commands: M0-S02, M0-S03, M1-S01, M1-S02, M1-S03, M1-S06, M1-S07, M1-S09, and M1-S11.
- 13 AUTHORED items remain without all required evidence (hosted CI or story-specific checks), exceeding the AUTOPILOT limit of 5. Stop before M3-S02 and print their exact commands.

Local verification attempt: `evidence/_pending/2026-12-09-084641.log` records that Docker CLI was unavailable in this environment.

## Blocked / needs the owner

- Restore the remote in this checkout before pushing; owner reports it is configured and pushed, but `git remote -v` is empty here — OQ-004
- Real LLM credentials/endpoint for the real-model eval (G4b) — OQ-002
- Azure subscription for IaC verification — OQ-003
- Confirm LLM gateway API/headers — OQ-001

## Next actions

1. Restore the `origin` remote in this checkout and record the GitHub Actions CI URL/result for all pending CI-dependent stories.
2. Run the exact story-specific commands listed under Needs owner verification and retain their output.
3. Promote AUTHORED stories only when all listed evidence is recorded.
4. Resume M3-S02 once 5 or fewer AUTHORED items remain unverified.

## Known issues

_None yet._
