# Triagent — STATUS

> Single source of truth for **what is done, what is verified, and what is left**. Updated by the building agent in the same commit as the work. Checked by `scripts/check-tracker.ps1`.

**Last updated:** 2026-12-22 — verification checkpoint: CI build uses warnings-as-errors; frontend initial bundle is 285.44 kB; owner verification results pending.
**Overall:** 4/64 stories done · 0/10 gates verified · **Current milestone:** M3
**Remote:** not yet pushed (see `OPEN_QUESTIONS.md` OQ-004)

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
| M0 | Foundations | 2/7 | IN-PROGRESS | — | — |
| M1 | Core platform | 2/11 | IN-PROGRESS | — | — |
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
- [ ] M0-S02 — Dev script and doctor (AUTHORED: Docker Desktop unavailable here)
- [ ] M0-S03 — Compose skeleton (AUTHORED: Compose and smoke checks await owner verification)
- [ ] M0-S04 — CI pipeline (AUTHORED: hosted run awaits owner push)
- [x] M0-S05 — Tracker integrity check
- [ ] M0-S06 — Logging, correlation, telemetry skeleton (AUTHORED: Release build and 7 unit tests pass; hosted CI pending)
- [ ] M0-S07 — Project hygiene docs (AUTHORED: docs updated; hosted CI pending)

### M1 — Core platform
- [ ] M1-S01 — EF Core schema and migrations (AUTHORED: migration/test code written; Docker verification pending)
- [ ] M1-S02 — Tenancy (AUTHORED: tenant context, filters, write validation, and tests written; Docker integration pending)
- [ ] M1-S03 — Authentication (AUTHORED: local JWT/OIDC validation and tests written; Docker credential-store test pending)
- [x] M1-S04 — Authorization
- [x] M1-S05 — Cross-cutting API behaviour
- [ ] M1-S06 — Audit service (AUTHORED: tenant-scoped service, filters, pagination, and tests written; Docker integration pending)
- [ ] M1-S07 — CRUD APIs (AUTHORED: tenant/user/agent/KB/ticket/tool-policy routes and tests written; Docker integration pending)
- [ ] M1-S08 — OpenAPI and client contract (AUTHORED: generated spec, Development Scalar UI, and CI drift check written; hosted CI pending)
- [ ] M1-S09 — Demo seeding (AUTHORED: development-only idempotent seeder and Testcontainers repeat/count test written; Docker verification pending)
- [ ] M1-S10 — Angular shell (AUTHORED: Angular app, auth shell/guards/interceptors, generated API client, and requested pages implemented; frontend tests pass and the production initial bundle is 285.44 kB under the unchanged 500 kB warning budget; hosted CI pending)
- [ ] M1-S11 — Isolation suite v1 (AUTHORED: OpenAPI-driven JWT tenant-isolation test covers all GET paths and ID-based reads/writes; Testcontainers verification pending)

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

The code is written; these stories are not marked done until required verification passes.

## Needs owner verification

Run from the repository root in PowerShell 7:

- **M0-S02** — `./scripts/dev.ps1 doctor; ./scripts/dev.ps1 verify` (requires Docker Desktop running; check that the doctor passes and the verify log reports successful Compose, smoke, integration, and available E2E checks).
- **M0-S03** — `./scripts/dev.ps1 verify` (requires Docker Desktop; output is saved to `evidence/_pending/<UTC-date-time>.log`).
- **M0-S04** — `git push -u origin master`, then confirm the GitHub Actions `CI` workflow passes. Configure `origin` first if needed.
- **M0-S06** — `./scripts/dev.ps1 test`, then push with `git push -u origin master` and confirm hosted CI passes. Test-host execution in this sandbox needed local process-connect permission; the owner command should run directly in PowerShell 7.
- **M0-S07** — `./scripts/check-tracker.ps1`, then confirm hosted CI passes after push.
- **M1-S01** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and the Testcontainers migration/append-only audit tests, and logs to `evidence/_pending/<UTC-date-time>.log`).
- **M1-S02** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this also runs the Testcontainers tenant-isolation test, and logs to `evidence/_pending/<UTC-date-time>.log`).
- **M1-S03** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this also runs the Testcontainers credential-store test, and logs to `evidence/_pending/<UTC-date-time>.log`).
- **M1-S06** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Testcontainers audit filtering, pagination, and tenant-isolation checks, and logs to `evidence/_pending/<UTC-date-time>.log`).
- **M1-S07** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs the PostgreSQL-backed ticket create + same-tenant audit test and logs to `evidence/_pending/<UTC-date-time>.log`).
- **M1-S08** — `./scripts/check-openapi.ps1`; after `origin` is configured, `git push -u origin master` and confirm the hosted CI OpenAPI drift step passes.
- **M1-S09** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and the Testcontainers seeder-twice/count test, and logs to `evidence/_pending/<UTC-date-time>.log`).
- **M1-S10** — from the repository root in PowerShell 7: `Push-Location web-app; npm ci --ignore-scripts --no-audit --no-fund; npm run api:gen; npm test; npm run build; npm audit --audit-level=high; Pop-Location`. Then configure `origin`, run `git push -u origin master`, and confirm the hosted frontend CI job passes.
- **M1-S11** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs the Testcontainers PostgreSQL isolation suite, which reads every GET route from OpenAPI and probes tenant-A IDs with a tenant-B JWT; output goes to `evidence/_pending/<UTC-date-time>.log`).
- **M2-S01** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and the integration suite; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S02** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S03** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S04** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S05** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S06** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and integration checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)
- **M2-S07** — `./scripts/check-mock-systems-openapi.ps1`; then configure `origin`, push `master`, and confirm the backend CI job passes.
- **M3-S01** — `./scripts/dev.ps1 verify` (requires Docker Desktop; this runs Compose smoke and the PostgreSQL Testcontainers queue concurrency, lease reclaim, retry, and dead-letter checks; output goes to `evidence/_pending/<UTC-date-time>.log`. Then configure `origin`, push `master`, and confirm hosted CI passes.)

## Verification checkpoint — 2026-12-22

- CI run URL: none yet. The `ubuntu-latest` workflow restores, builds Release with `--warnaserror`, checks both OpenAPI documents, runs the full solution test suite (unit and Testcontainers integration projects), and builds/tests the frontend.
- Owner's full local verify result: not run; no passing verify log was supplied.
- Local results observed here: Release solution build with `--warnaserror` passed with 0 warnings/errors; API and MockSystems OpenAPI drift checks passed; frontend tests passed (8 tests); frontend production build passed with a 285.44 kB initial bundle (main 284.10 kB, styles 1.34 kB) and no budget warning. The 500 kB warning budget is unchanged. Login and authenticated feature routes use lazy loading.
- No AUTHORED items were promoted because there is no recorded passing full verify log or hosted CI run.
- 22 AUTHORED items remain unverified, which exceeds the AUTOPILOT limit of 5. Stop before M3-S02 until owner verification reduces the count to 5 or fewer.

Local verification attempt: `evidence/_pending/2026-12-09-084641.log` records that Docker CLI was unavailable in this environment.

## Blocked / needs the owner

- Create the GitHub repo and push (`scripts/bootstrap-repo.ps1`) — OQ-004
- Real LLM credentials/endpoint for the real-model eval (G4b) — OQ-002
- Azure subscription for IaC verification — OQ-003
- Confirm LLM gateway API/headers — OQ-001

## Next actions

1. Run `./scripts/dev.ps1 doctor` for M0-S02, then `./scripts/dev.ps1 verify` for Docker-dependent AUTHORED items.
2. Configure `origin`, push `master`, and confirm the GitHub Actions CI workflow passes.
3. Run the story-specific non-Docker commands in Needs owner verification (including `./scripts/check-mock-systems-openapi.ps1`).
4. Review recorded owner outputs and promote only items with passing evidence.
5. Resume M3-S02 once 5 or fewer AUTHORED items remain unverified.

## Known issues

_None yet._
