# Progress Log (append-only)

Newest entries at the bottom. Never rewrite history; correct mistakes with a new entry.

**Entry format**

```
## YYYY-MM-DD HH:MM (UTC) — <agent/human> — <session title>
- Stories: M0-S01 (done), M0-S02 (in progress)
- Commits: <sha> <message>, ...
- Verification: <command> → <pass/fail, key numbers>
- Decisions: <ADR ids or short notes>
- Blocked/Risks: ...
- Next: ...
```

---

## 2026-12-09 — plan pack — Repository seeded
- Stories: none (planning only)
- Verification: documents cross-checked for consistent IDs (stories, gates, rules, tools) by a script; no code exists yet
- Decisions: ADR-0001…0012 accepted (see `docs/adr/`)
- Blocked/Risks: remote repo not created; real LLM and Azure not available to the build agent
- Next: M0-S01

## 2026-12-09 08:24 (UTC) — Codex — M0-S01 build scaffold
- Stories: M0-S01 (in progress)
- Commits: M0-S01 scaffold committed locally (push pending: no remote configured)
- Verification: `dotnet restore Triagent.sln --ignore-failed-sources -m:1` → pass; `dotnet build Triagent.sln --no-restore -m:1` → pass, 8 projects, 0 warnings, 0 errors; `scripts/check-licenses.ps1` → no unapproved NuGet packages found.
- Decisions: used the .NET 10.0.401 SDK and classic `.sln` format; serialized MSBuild restore/build with `-m:1` because parallel traversal fails in this environment; worker uses the ASP.NET shared framework to avoid an unnecessary NuGet package.
- Blocked/Risks: automated tests were not added or run; CI has not been set up; `scripts/check-tracker.ps1` does not exist yet (M0-S05); no Git remote is configured, so push is pending (OQ-004).
- Next: finish M0-S01 acceptance requirements, then M0-S02.

## 2026-12-09 08:28 (UTC) — Codex — M0-S01 and M0-S02
- Stories: M0-S01 (done), M0-S02 (in progress)
- Commits: M0-S01 scaffold committed locally; push pending (no remote configured)
- Verification: `dotnet restore Triagent.sln --ignore-failed-sources -m:1` → pass; `dotnet build Triagent.sln --no-restore -m:1` → pass, 8 projects, 0 warnings, 0 errors; `scripts/check-licenses.ps1` → pass; `scripts/dev.ps1 doctor` → detected missing Docker CLI and reported available tools and ports.
- Decisions: `doctor` returns non-zero when required tools or ports are unavailable; GitHub CLI remains optional.
- Blocked/Risks: Docker Desktop/CLI is not available here, so the running-daemon branch cannot be exercised; no remote, push pending (OQ-004).
- Next: verify doctor with Docker Desktop, then M0-S03.

## 2026-12-09 08:37 (UTC) — Codex — M0-S03 compose skeleton
- Stories: M0-S02 (in progress), M0-S03 (in progress)
- Commits: pending
- Verification: `dotnet restore Triagent.sln --ignore-failed-sources -m:1` → pass; `dotnet build Triagent.sln --no-restore -m:1` → pass, 8 projects, 0 warnings, 0 errors; `scripts/dev.ps1 up` → correctly exits 1 and reports Docker CLI missing.
- Decisions: Compose uses pinned major/minor image tags, dev-only `.env.example` values, and health checks; `up` waits for Compose health then runs `scripts/smoke.ps1`.
- Blocked/Risks: Docker CLI is absent, so Compose config, image builds, health checks, and HTTP smoke checks have not run. No Git remote; push pending.
- Next: run doctor, Compose startup, and smoke checks with Docker Desktop; then continue M0-S04.

## 2026-12-09 08:37 (UTC) — Codex — M0-S03 environment blocker
- Stories: M0-S02 (blocked: Docker Desktop unavailable), M0-S03 (blocked: Docker Desktop unavailable)
- Commits: `aa3dec7 feat(m0-s03): add compose health skeleton`
- Verification: .NET solution build → pass, 8 projects, 0 warnings, 0 errors; `scripts/dev.ps1 up` → exit 1 with an explicit missing-Docker message; license check → pass.
- Decisions: proceeded to the next independent story per the master prompt's missing-prerequisite rule.
- Blocked/Risks: compose configuration and service smoke tests require Docker Desktop; no remote is configured, so pushes remain pending.
- Next: M0-S04 CI pipeline.

## 2026-12-09 08:37 (UTC) — Codex — M0-S04 CI pipeline
- Stories: M0-S04 (in progress)
- Commits: pending
- Verification: Python YAML parse of `.github/workflows/ci.yml` → pass; `scripts/check-licenses.ps1` → pass; vulnerability audit across 8 projects → no vulnerable packages found; GitHub-hosted CI not run.
- Decisions: dependency vulnerability audit runs per project with `dotnet package list --project ... --no-restore`; frontend checks report deferred until M1-S10 creates the Angular app.
- Blocked/Risks: no GitHub remote is configured, so hosted CI and pushes are pending; Docker unavailable for the local Compose build.
- Next: M0-S05 tracker integrity check.

## 2026-12-09 08:44 (UTC) — Codex — M0-S05 tracker integrity check
- Stories: M0-S05 (done)
- Commits: pending
- Verification: `scripts/check-tracker.ps1` → pass, 64 story IDs match; temporary fixture checks → rejected a missing backlog story, checked story without a log entry, and VERIFIED gate without evidence link; CI YAML parse → pass.
- Decisions: checker requires a markdown evidence link under the matching `evidence/G<n>/` directory for VERIFIED gates.
- Blocked/Risks: hosted CI remains unrun because no GitHub remote is configured; M0-S02/M0-S03 remain blocked on Docker Desktop.
- Next: M0-S06 logging, correlation, telemetry skeleton.

## 2026-12-09 09:01 (UTC) — Codex — M0-S06 and M0-S07
- Stories: M0-S06 (authored), M0-S07 (authored)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; full unit suite → 7 passed, 0 failed (test host required local process-connect permission); package license check → pass; tracker check → pass; ADR links → 12 checked, 0 missing.
- Decisions: JSON console logs, built-in `ActivitySource`/`Meter`, request correlation middleware, and a tested redaction policy provide the telemetry scaffold without an exporter; legacy xunit.abstractions metadata is mapped to its upstream Apache-2.0 license.
- Blocked/Risks: Docker smoke/Testcontainers/E2E and hosted CI are still pending owner verification; no remote is configured.
- Next: M1-S01 EF Core schema and migrations.

## 2026-12-09 09:33 (UTC) — Codex — M1-S01 EF Core schema and migrations
- Stories: M1-S01 (AUTHORED; migration and tests written, Docker-backed verification pending)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 7 passed; license check → pass; tracker check → pass; `./scripts/dev.ps1 verify` → blocked before Compose/Testcontainers because Docker CLI is unavailable; log: `evidence/_pending/2026-12-09-093153.log`.
- Decisions: added the full 14-table PostgreSQL model with snake_case mappings, constraints, tenant indexes, weighted generated KB search vector, and append-only audit trigger; `migrate` command and Development startup apply EF migrations. PostgreSQL License is treated as BSD-style under the allowlist based on the upstream license description.
- Blocked/Risks: fresh-database migration and audit UPDATE/DELETE trigger tests are authored but not executed; owner must run `./scripts/dev.ps1 verify` with Docker Desktop.
- Next: M1-S02 tenancy.

## 2026-12-09 09:42 (UTC) — Codex — M1-S02 tenancy
- Stories: M1-S02 (AUTHORED; tenant controls and tests written, Docker integration pending)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 13 passed; license check → pass; tracker check → pass; source search found no `IgnoreQueryFilters`; `./scripts/dev.ps1 verify` → blocked before Docker-dependent checks because Docker CLI is unavailable; log: `evidence/_pending/2026-12-09-094137.log`.
- Decisions: HTTP requests derive tenant only from JWT `tid`; a job scope is used only without an HTTP context; 13 tenant-owned entity types have fail-closed global filters; the save interceptor assigns missing tenant IDs and rejects missing/foreign scopes and tenant ID changes.
- Blocked/Risks: live PostgreSQL tenant-isolation integration test is authored but not executed; owner must run `./scripts/dev.ps1 verify` with Docker Desktop.
- Next: M1-S03 authentication.

## 2026-12-09 09:56 (UTC) — Codex — M1-S03 authentication
- Stories: M1-S03 (AUTHORED; implementation and tests written, Docker credential-store verification pending)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 21 passed; license check → pass; tracker check → pass; `./scripts/dev.ps1 verify` → blocked before Docker-dependent checks because Docker CLI is unavailable; attempts logged at `evidence/_pending/2026-12-09-095434.log` and `evidence/_pending/2026-12-09-095556.log`.
- Decisions: local login is Development-only, uses ASP.NET Core PasswordHasher and one generic 401 response; tokens expire after 15 minutes, validate issuer/audience/lifetime/signature and required claims, and use token `tid` for tenant scope; login is limited to five requests/minute/IP; OIDC authority accepts HTTPS metadata and disables the local issuer.
- Blocked/Risks: PostgreSQL credential resolution and wrong-tenant integration test are authored but not executed; owner must run `./scripts/dev.ps1 verify` with Docker Desktop.
- Next: M1-S04 authorization.

## 2026-12-09 10:00 (UTC) — Codex — M1-S04 authorization
- Stories: M1-S04 (done)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 34 passed, including 12 role-matrix cases and endpoint metadata reflection; license check → pass; tracker check → pass.
- Decisions: the API contract's role hierarchy is Viewer < Operator < Approver < Admin; Operator routes accept Operator/Approver/Admin, Approver routes accept Approver/Admin, and Admin routes accept Admin only. A fallback authorization policy protects any route missing endpoint metadata; health and local login are explicit anonymous allowlist entries.
- Blocked/Risks: none for this story.
- Next: M1-S05 cross-cutting API behavior.

## 2026-12-09 10:12 (UTC) — Codex — M1-S05 cross-cutting API behavior
- Stories: M1-S05 (done)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 37 passed; license check → pass; tracker check → pass.
- Decisions: registered FluentValidation validators and an endpoint filter; added shared ProblemDetails handling for status codes and exceptions with trace/correlation fields; foreign-resource `404` uses a generic detail; pagination defaults to 1/25 and caps page size at 100.
- Blocked/Risks: none for this story.
- Next: M1-S06 audit service.

## 2026-12-09 10:22 (UTC) — Codex — M1-S06 audit service
- Stories: M1-S06 (AUTHORED; audit service, tenant-scoped filters, pagination, and API route written; Docker integration pending)
- Commits: pending; push pending until a remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 39 passed; license check → pass; tracker check → pass; `./scripts/dev.ps1 verify` → Docker CLI unavailable; log: `evidence/_pending/2026-12-09-102157.log`.
- Decisions: audit writes accept no tenant identifier and rely on the JWT-backed tenant context and existing save interceptor; summaries must be minimal/redacted; audit reads inherit the EF tenant filter and support deterministic paginated filtering. No business write endpoints exist yet; M1-S07 handlers will call this service for each state change.
- Blocked/Risks: PostgreSQL filter, pagination, and tenant isolation integration checks were authored but could not run without Docker Desktop. Owner command: `./scripts/dev.ps1 verify`.
- Next: M1-S07 CRUD APIs.

## 2026-12-09 10:56 (UTC) — Codex — M1-S07 CRUD APIs
- Stories: M1-S07 (AUTHORED; resource CRUD, validation, pagination, FTS search, JSONL import, and audit writes implemented; PostgreSQL HTTP integration pending)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 45 passed; license check → pass; tracker check → pass; `./scripts/dev.ps1 verify` → Docker CLI unavailable; log: `evidence/_pending/2026-12-09-105548.log`. Restore with default NuGet audit first failed because `api.nuget.org` was unreachable; offline restore succeeded with `-p:NuGetAudit=false`, so no local vulnerability-audit result is claimed.
- Decisions: resource handlers take tenant identity only from the token-backed tenant context; every mutation stages an audit event in the same EF save; passwords are hashed and never returned; ticket import is capped at 5 MiB/1,000 rows and ignores labels; tenant settings are written using the documented snake_case keys; WriteHigh approval overrides cannot be disabled.
- Blocked/Risks: PostgreSQL-backed endpoint integration and Docker/Compose checks need owner execution with Docker Desktop. Owner command: `./scripts/dev.ps1 verify`.
- Next: M1-S08 OpenAPI and client contract.

## 2026-12-09 11:03 (UTC) — Codex — M1-S08 OpenAPI and client contract
- Stories: M1-S08 (AUTHORED; generated contract, dev API reference, update/check scripts, and CI drift gate implemented; hosted CI pending)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 45 passed; OpenAPI build generated a 3.1.1 document with 17 paths and a Bearer/JWT scheme; `./scripts/check-openapi.ps1 -NoBuild` → pass; package license check → pass; tracker check → pass. CI has not run because no remote is configured.
- Decisions: .NET 10 build-time OpenAPI generation is used so the committed contract does not require a running database; the API key configuration and migration startup are bypassed only for the generator process; Scalar is mapped only in Development and its default font CDN is disabled.
- Blocked/Risks: hosted CI drift check is pending owner push; local vulnerability audit was disabled for restore while the package feed was unavailable, so no vulnerability-audit result is claimed.
- Next: M1-S09 demo seeding.

## 2026-12-09 08:46 (UTC) — Codex — M0-S05 resume and verify command
- Stories: M0-S05 confirmed complete; M0-S02/M0-S03/M0-S04 authored pending owner verification
- Commits: pending
- Verification: `scripts/check-tracker.ps1` → pass; `scripts/dev.ps1 verify` → exit 1 because Docker CLI is absent; transcript saved to `evidence/_pending/2026-12-09-084641.log`.
- Decisions: `dev.ps1 verify` logs a single Docker-dependent verification run, attempts Testcontainers and E2E when their projects exist, and cleans up Compose services.
- Blocked/Risks: owner must run the documented verification command with Docker Desktop, and push to GitHub to obtain hosted CI results.
- Next: M0-S06 logging, correlation, telemetry skeleton.

## 2026-12-09 11:20 (UTC) — Codex — M1-S09 demo seeding
- Stories: M1-S09 (AUTHORED; Development-only idempotent demo seeder and Testcontainers repeat/count test written; PostgreSQL verification pending)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 45 passed; tracker check → pass; package license check → pass; `./scripts/dev.ps1 verify` → Docker engine pipe denied and Testcontainers could not complete; partial attempt log: `evidence/_pending/2026-12-09-111731.log`. CI unavailable because no remote is configured.
- Decisions: seed only when Development and `Seed:DemoData=true`; create the two documented synthetic tenants, four demo users each with hashed demo passwords, a default agent, 12 tool policies, and 20 KB articles; inserts are missing-only so a repeat run preserves existing data. The integration test asserts stable counts after two runs and article bounds/content safety. Compose enables Development and the seed flag for the local demo.
- Blocked/Risks: Docker-backed Compose smoke and PostgreSQL repeat/count assertions remain unverified. Owner command: `./scripts/dev.ps1 verify` (logs to `evidence/_pending/<UTC-date-time>.log`).
- Next: M1-S10 Angular shell.

## 2026-12-09 11:45 (UTC) — Codex — M1-S10 Angular shell
- Stories: M1-S10 (AUTHORED; Angular 22 standalone shell, login, auth/correlation/error interceptors, role guards, generated client, dashboard, tickets, knowledge base, agents, and users views implemented; hosted CI pending)
- Commits: pending; no git remote is configured
- Verification: `npm ci --ignore-scripts --no-audit --no-fund` → pass; `npm run api:gen` → pass; `npm test` → 7 passed; `npm run build` → pass with 497.09 kB initial bundle under the 500 kB warning budget; `npm audit --audit-level=high` → 0 vulnerabilities; `dotnet build Triagent.sln -c Release --no-restore -m:1` → pass, 0 warnings/errors; backend unit tests → 45 passed; `./scripts/check-openapi.ps1 -NoBuild` → pass; tracker check → pass; license check → pass. Angular package: 22.3.0; Node: 24.21.0. Hosted CI cannot run without a remote.
- Decisions: JWT stays in memory only; role checks control both route access and navigation; unsupported dashboard metrics are displayed as unavailable; same-origin `/api` reverse proxy avoids cross-origin token handling. Login and list response schemas are explicit in ASP.NET metadata, and `docs/openapi/triagent.v1.json` plus the generated Angular client are refreshed from that source.
- Blocked/Risks: hosted frontend CI is not yet available. Owner command is listed in `STATUS.md → Needs owner verification`; configure `origin`, push, and confirm the frontend job before promoting this story.
- Next: M1-S11 isolation suite v1.

## 2026-12-09 11:55 (UTC) — Codex — M1-S11 isolation suite v1
- Stories: M1-S11 (AUTHORED; Testcontainers suite reads GET operations from the committed OpenAPI contract, probes foreign tenant-A IDs with a tenant-B JWT, and checks list, search, tenant, profile, and audit responses for tenant-A identifiers)
- Commits: pending; no git remote is configured
- Verification: Release integration-test project build → pass, 0 warnings/errors; integration test execution not attempted because Docker engine access is denied in this environment. The owner command is `./scripts/dev.ps1 verify`; results are logged under `evidence/_pending/`.
- Decisions: use real signed Development JWTs and the production tenant-context/auth/authorization/resource endpoint mappings in a TestServer backed by PostgreSQL; seed only the existing synthetic demo tenants; map foreign entity IDs for every OpenAPI ID route and send valid update bodies where the route supports mutation.
- Blocked/Risks: PostgreSQL-backed isolation assertions need Docker Desktop and remain unverified; hosted CI also needs an `origin` remote.
- Next: M2-S01 MockSystems service.

## 2026-12-22 08:45 (UTC) — Codex — M2-S01 MockSystems service
- Stories: M2-S01 (AUTHORED; deterministic helpdesk, CRM, billing, and email sink service; admin reset/state/faults/emails endpoints; billing idempotency; published OpenAPI contract)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 48 passed; MockSystems OpenAPI drift check → pass; package license check → pass. Docker/Compose and hosted CI verification remain unavailable in this environment.
- Decisions: seed both documented synthetic tenants with 50 customers, 20 products, 150 orders, and 40 subscriptions each; use fixed dates to keep fixtures deterministic; scope billing idempotency by tenant; initialize helpdesk tickets empty and mirror tickets as they are imported; email sink accepts only `.test` recipients.
- Blocked/Risks: Docker smoke and hosted CI remain unverified. Owner command: `./scripts/dev.ps1 verify`; then configure `origin`, push `master`, and confirm hosted CI.
- Next: M2-S02 connector framework.

## 2026-12-22 08:53 (UTC) — Codex — M2-S02 Connector framework
- Stories: M2-S02 (AUTHORED; `IConnector`/factory contracts, per-connector timeout, bounded retry for GET and idempotent writes, HTTP(S) allowlist, DNS-resolved private-address blocking, DNS-pinned sockets, and redirect suppression implemented)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 51 passed, including SSRF address/scheme checks, retry safety, origin validation, and timeout behavior.
- Decisions: reject private and special-use DNS answers unless `AllowPrivateNetworks` is explicit; repeat the address policy in the socket connection callback to close the DNS rebinding gap; retry only safe GETs and writes carrying an idempotency key; use no new package dependencies.
- Blocked/Risks: Docker smoke and hosted CI remain unverified. Owner command: `./scripts/dev.ps1 verify`; then configure `origin`, push `master`, and confirm hosted CI.
- Next: M2-S03 four connectors.

## 2026-12-22 09:04 (UTC) — Codex — M2-S03 Four connectors
- Stories: M2-S03 (AUTHORED; typed helpdesk, CRM, billing, and email clients map agent-design operations to explicit tenant-scoped DTOs; MockSystems contract tests exercise the operations)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 52 passed, including a TestServer contract test for all four connectors, billing idempotency, and stateful credit/subscription operations; MockSystems OpenAPI drift check → pass.
- Decisions: connector instances receive an explicit configured tenant namespace and escape it as a path segment; helpdesk tickets mirror imports; order lookup enforces a maximum of 10; credits and subscription cancellation update MockSystems state; email outbox records the tenant.
- Blocked/Risks: Docker smoke and hosted CI remain unverified. Owner command: `./scripts/dev.ps1 verify`; then configure `origin`, push `master`, and confirm hosted CI.
- Next: M2-S04 credential protection.

## 2026-12-22 09:18 (UTC) — Codex — M2-S04 Credential protection
- Stories: M2-S04 (AUTHORED; AES-GCM credential envelope, context-bound encryption, write-only connector creation response, encrypted database storage, and credential redaction implemented)
- Commits: pending; no git remote is configured
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 52 passed; focused integration security tests → 3 passed, covering canary-secret confidentiality, tampering, tenant/connector context binding, key length, response omission, and log redaction; API and MockSystems OpenAPI drift checks → pass; license check → pass.
- Decisions: credentials use a random 96-bit nonce, 128-bit authentication tag, and tenant/connector authenticated data; configuration requires a base64 32-byte `Encryption:Key`; OpenAPI generation uses a design-time-only key provider, while runtime startup requires the configured environment/Key Vault value.
- Blocked/Risks: Docker smoke and hosted CI remain unverified. Owner command: `./scripts/dev.ps1 verify`; then configure `origin`, push `master`, and confirm hosted CI.
- Next: M2-S05 connector management API and UI.

## 2026-12-22 09:51 (UTC) — Codex — M2-S05 Connector management API and UI
- Stories: M2-S05 (AUTHORED; tenant-scoped connector list/create/update/delete and health test API, credential-safe responses and audit summaries, Angular connector management page, generated client updates, and API route tests implemented)
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 53 passed; focused connector CRUD endpoint test → pass; frontend tests → 8 passed; frontend production build → pass with initial bundle 513.21 kB, 13.21 kB above the existing 500 kB warning budget; API and MockSystems OpenAPI drift checks → pass; package license check → pass.
- Decisions: health checks use the configured connector factory and a five-second readiness request; credentials remain write-only in the UI and are preserved on edits when no replacement is supplied; test-only EF model isolates connector persistence while retaining tenant query filtering.
- Blocked/Risks: Compose, Testcontainers, and hosted CI verification remain pending. Owner command: `./scripts/dev.ps1 verify`.
- Next: M2-S06 webhook ingestion.

## 2026-12-22 10:02 (UTC) — Codex — M2-S06 Webhook ingestion
- Stories: M2-S06 (AUTHORED; signed webhook ticket ingestion with tenant-secret HMAC-SHA256, constant-time signature check, ±5 minute timestamp validation, 1 MiB bound, tenant-scoped external ID idempotency, and auto-run scheduler interface implemented)
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 54 passed; focused webhook route test → pass for invalid signature, stale timestamp, valid create, duplicate delivery, tenant assignment, and scheduler call; authorization tests → 13 passed; frontend tests → 8 passed; frontend production build → pass with initial bundle 513.21 kB, 13.21 kB above the existing 500 kB warning budget; OpenAPI drift check → pass.
- Decisions: the unsigned tenant header only selects which configured tenant secret to verify; a valid HMAC and an existing tenant record are required before ticket creation; `auto_run_on_intake` calls an interface whose current implementation is a no-op pending the M3 worker.
- Blocked/Risks: Compose, Testcontainers, and hosted CI verification remain pending. Owner command: `./scripts/dev.ps1 verify`.
- Next: M2-S07 connector contract drift detection.

## 2026-12-22 10:09 (UTC) — Codex — M2-S07 Connector contract drift detection
- Stories: M2-S07 (AUTHORED; MockSystems publishes typed response schemas; unit contract test compares six connector DTOs and all used request/response routes against the committed OpenAPI contract; CI runs the MockSystems OpenAPI drift check)
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 55 passed, including the focused schema drift test; API and MockSystems OpenAPI drift checks → pass; package license check → pass; tracker check → pass.
- Decisions: response DTOs are schema-checked by exact property sets; request route schemas are checked for expected payload property sets; generated OpenAPI remains the source of truth, and the build drift check detects unpublished MockSystems changes.
- Blocked/Risks: hosted CI cannot be observed without a configured remote. Owner command: `./scripts/check-mock-systems-openapi.ps1`; after configuring `origin` and pushing, confirm the backend CI job passes.
- Next: M3-S01 job queue and worker.

## 2026-12-22 10:20 (UTC) — Codex — M3-S01 Job queue and worker
- Stories: M3-S01 (AUTHORED; `IJobQueue` Postgres implementation, atomic `FOR UPDATE SKIP LOCKED` claims, ownership-checked completion/heartbeat, expired lease reclaim, capped exponential retry with jitter, dead-lettering, and queue-consuming Worker host implemented; Testcontainers concurrency/retry/reclaim/dead-letter test added)
- Verification: Release solution build → pass, 0 warnings/errors; unit tests → 57 passed; integration test project build → pass. The PostgreSQL Testcontainers queue test was not run because Docker is unavailable in this environment.
- Decisions: job payload errors are stored only as safe codes; jobs run inside an ambient tenant scope; unregistered job handlers fail into normal retry/dead-letter flow; the webhook intake scheduler remains a no-op until an execution handler is implemented.
- Blocked/Risks: queue SQL integration, Compose startup, and hosted CI remain unverified. Owner command: `./scripts/dev.ps1 verify`. Push pending because no git remote is configured.
- Next: M3-S02 LLM abstraction and providers.

## 2026-12-22 10:32 (UTC) — Codex — Verification checkpoint before M3-S02
- CI: updated `.github/workflows/ci.yml` to pass `--warnaserror` explicitly on the Release solution build; the workflow already runs on `ubuntu-latest` and includes restore, full solution tests (unit + Testcontainers), frontend build/tests, and both OpenAPI drift checks.
- Frontend: changed login to a lazy route; removed unused global Angular Material theme/component imports and replaced the small used controls/cards with native semantic markup and local styles. The unchanged 500 kB warning budget now reports an initial bundle of 285.44 kB (main 284.10 kB, styles 1.34 kB), down from 513.21 kB; no warning is emitted.
- Verification: Release solution build with `--warnaserror` → pass, 0 warnings/errors; frontend tests → 8 passed; frontend production build → pass; API and MockSystems OpenAPI drift checks → pass.
- Inputs: CI run URL = none yet; owner's full local verify result = not run. No AUTHORED item was promoted because neither input contains passing owner/CI evidence.
- Guard: 22 AUTHORED items remain unverified (>5). Stop before M3-S02 and await the exact owner commands listed in `STATUS.md → Needs owner verification`.
- Next: resume M3-S02 only after the unverified AUTHORED count is 5 or fewer.

## 2026-12-22 11:19 (UTC) — Codex — Docker verification checkpoint and regressions
- Stories: M0-S02, M0-S03, M1-S01, M1-S02, M1-S03, M1-S06, M1-S07, M1-S09, M1-S11 (VERIFIED with passing local output; 9 stories).
- Verification: `./scripts/dev.ps1 doctor` passed; `./scripts/dev.ps1 verify` passed Compose smoke for web/API/MockSystems and all 11 Testcontainers integration tests. The named integration output records each test and `Total tests: 11; Passed: 11`. E2E skipped because `tests/e2e/package.json` does not exist. Evidence: `evidence/2026-12-22/doctor.log`, `evidence/2026-12-22/compose-verify.log`, and `evidence/2026-12-22/integration-tests.log`.
- Fixes from verification: pinned Microsoft.Extensions.Identity.Core and Microsoft.Bcl.Cryptography to patched 10.0.16 and added a direct crypto reference to override the transitive vulnerable version; made the PostgreSQL generated search vector immutable with `array_to_tsvector(tags)` and added a fresh-migration search-vector regression assertion; installed wget in both ASP.NET runtime images so their unchanged HTTP readiness checks work; materialized role claims before mapping them to ClaimTypes.Role; kept EF full-text query functions inside the translated query to fix `/kb/search` client-evaluation failure; completed the OpenAPI tenant-isolation test host's auth service wiring.
- Decisions: no tests or budget gates were weakened. Compose health endpoints remain HTTP readiness checks. The local verify log excludes native `dotnet test` detail, so a separate full integration output file was captured.
- Blocked/Risks: hosted CI URL/result unavailable; `git remote -v` is empty in this checkout despite the owner's report that origin is configured and pushed. Push pending locally. 13 AUTHORED stories remain above the AUTOPILOT limit of 5, so stop before M3-S02.
- Next: restore the remote in this checkout, record the CI run, then run the exact commands for the 13 remaining AUTHORED stories before resuming M3-S02.
- Follow-up verification: full Release solution restore/build/test with `--warnaserror` passed; 57 unit tests and 11 integration tests passed. Output: `evidence/2026-12-22/release-tests.log`.

## 2026-12-22 12:52 (UTC) — OpenCode — Verification checkpoint reconciliation and evidence hygiene
- Stories: M0-S04 (AUTHORED; hosted CI run result unavailable), M7-S03 (NOT IMPLEMENTED; Playwright E2E planned by docs/08 §5 and docs/09 G10). 21 stories VERIFIED by recorded local output; M0-S01, M0-S05, M1-S04, M1-S05 ticked done.
- Commits: checkpoint commit pending; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: doctor passed; `dev.ps1 verify` passed Compose smoke for web/API/MockSystems and all 11 Testcontainers integration tests, and reports E2E as `NOT IMPLEMENTED`; `dev.ps1 test` passed 57 unit + 11 integration tests; `check-tracker`, `check-openapi`, `check-mock-systems-openapi`, and the web-app npm block passed (8 frontend tests, 285.44 kB initial bundle under the unchanged 500 kB budget, 0 audit vulnerabilities); Release restore/build/test with `--warnaserror` passed 57 + 11 tests. Evidence: `evidence/2026-12-22/doctor.log`, `compose-verify-explicit-e2e.log`, `integration-tests.log`, `dev-test.log`, `release-tests.log`, `check-tracker.log`, `check-openapi.log`, `check-mock-systems-openapi.log`, `frontend-checks.log`.
- Decisions: M0-S04 stays AUTHORED because no remote is configured in this checkout (`git remote -v` is empty), so no GitHub Actions run or URL can be observed; no CI result was assumed. E2E is tracked explicitly as NOT IMPLEMENTED under M7-S03; CI does not reference E2E, `dev.ps1 verify` prints the NOT IMPLEMENTED state, and `web-app/README.md` no longer advertises `ng e2e`. Evidence logs were moved from `evidence/_pending/` into dated folders (`evidence/2026-12-09/`, `evidence/2026-12-22/`), and local usernames, hostnames, absolute paths, and secret-like values were redacted. `scripts/dev.ps1 verify` now writes redacted logs directly under `evidence/<UTC-date>/`.
- Blocked/Risks: push and hosted CI verification remain blocked on a visible remote (OQ-004). The pre-existing local git history contains earlier commits that added the unredacted `evidence/_pending/` logs; history was scrubbed before any push, and the working tree/tree history no longer contains the redacted values.
- Next: resume AUTOPILOT at M3-S02 (LLM abstraction and providers); push after every story once a remote is visible.

## 2026-12-22 13:30 (UTC) - OpenCode - M3-S02 LLM abstraction and providers
- Stories: M3-S02 (VERIFIED; `ILlmClient` with HeuristicMock, ScriptedMock, OpenAiCompatible, and AzureOpenAi providers; versioned classify/plan/compose JSON schemas and validator; one repair retry; prompt redaction and hash; token/cost capture to `llm_calls` with new `prompt_version` migration; configurable price table; Worker DI wiring).
- Commits: commit pending; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 104 unit tests and 12 integration tests passed, including provider fake-HTTP tests, schema validation, invalid-output repair path, pricing, DI validation, and PostgreSQL `llm_calls` capture/redaction/tenant-scope test. Evidence: `evidence/2026-12-22/llm-tests.log`.
- Decisions: structured calls validate against versioned schemas and retry once with validation errors; every provider attempt is recorded (Ok, InvalidOutput, Error). `StorePrompts` defaults off and is on in Development; stored text is email/phone-redacted and every row keeps a redacted prompt hash. Unknown models record cost 0 and log `pricing not configured`. Azure Entra auth uses an injectable `IAzureAccessTokenProvider` (no new package); `ApiKey` takes precedence. `OpenAiCompatible` falls back from `json_schema` to `json_object` only on an explicit 400 response_format/schema rejection, and retries up to 2 times on 5xx/408/429/timeouts.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). HeuristicMock is a deterministic baseline for pipeline tests; quality against the 20 demo tickets remains M3-S08. Real gateway headers remain unconfirmed (OQ-001).
- Next: M3-S03 tool registry and read tools.

## 2026-12-22 13:41 (UTC) - OpenCode - M3-S02 qualification and live-provider smoke-test tracker item
- Stories: M3-S02 (VERIFIED qualification updated), M3-S09 (NOT IMPLEMENTED; gated live-provider smoke test tracked only, not executed), M0-S04 (AUTHORED; hosted CI still unavailable).
- Commits: commit pending; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: `./scripts/check-tracker.ps1` passed: 65 stories match; checked stories are logged; verified gates link to evidence. No tests changed in this tracker-only step.
- Decisions: M3-S02 is explicitly qualified in `STATUS.md` and `README.md` as "verified with mock and scripted providers; OpenAI-compatible and Azure clients not yet exercised against a real endpoint; redaction covers emails and phones only". Added M3-S09 to `docs/13-BACKLOG.md`, `STATUS.md`, and `README.md`; it must require explicit live-provider opt-in environment variables and a positive spend cap, refuse otherwise, and record provider/model/tokens/estimated spend in a local ledger under `.tmp/`. It is not implemented or executed.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). Live-provider smoke test remains unexecuted (no real credentials/endpoint in this environment, OQ-002).
- Next: M3-S03 tool registry and read tools.

## 2026-12-22 14:06 (UTC) - OpenCode - M3-S03 Tool registry and read tools
- Stories: M3-S03 (VERIFIED; code-defined 12-tool registry with JSON schemas, risk levels, approval defaults, and shared plan-eligible list; connector/KB read tools and WriteLow helpdesk tools execute; WriteMedium/WriteHigh return `NotEnabledYet` until M4; `GET /tools` merges registry with tenant policy; OpenAPI and Angular client regenerated).
- Commits: commit pending; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 153 unit tests and 13 integration tests passed, including ToolRegistryTests, ToolExecutorTests, ToolEndpointTests, ToolKnowledgeBaseIntegrationTests, and OpenAPI tenant-isolation coverage of `GET /tools`. Evidence: `evidence/2026-12-22/tool-tests.log`. API and MockSystems OpenAPI drift checks, tracker integrity check, and the web-app `api:gen`/test/build/audit block passed (8 frontend tests, initial bundle 285.44 kB under the unchanged 500 kB budget, 0 audit vulnerabilities); evidence: `evidence/2026-12-22/tool-checks.log`.
- Decisions: the registry is the single source for tool metadata and plan-eligible tools; the executor rejects blank/unknown tools, returns `NotEnabledYet` for WriteMedium/WriteHigh before argument validation or tenant/connector lookup, validates arguments with the fail-closed JSON schema validator, resolves enabled tenant-scoped connectors with safe error mapping, and rethrows caller cancellation after disposing the connector. Connector base URLs must be HTTP(S) without user information. `GET /tools` requires the Operator policy and always reports `requiresApproval` for WriteMedium/WriteHigh even if an override is false. `PostgresKnowledgeBaseSearch` provides tenant-scoped PostgreSQL FTS ranking with a 1-5 top-k bound.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). Live-provider smoke test remains unexecuted (no real credentials/endpoint in this environment, OQ-002). M0-S04 remains AUTHORED; AUTOPILOT guard is satisfied (1 <= 5).
- Next: M3-S04 KB retrieval.

## 2026-12-22 14:23 (UTC) - OpenCode - M3-S04 KB retrieval
- Stories: M3-S04 (VERIFIED; PostgreSQL English FTS over weighted title (A), tags (B), and body (C) vectors ranked by `ts_rank` with deterministic title tie-break, bounded/defaulted top-k, and EF tenant query filter; `kb.search` and `GET /kb/search` now share `IKnowledgeBaseSearch`; `/kb/search` has a typed response schema).
- Commits: commit pending; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 155 unit tests and 14 integration tests passed, including new `KnowledgeBaseRetrievalIntegrationTests` (18 representative queries against the seeded 20-article KB with expected top-3 results, title-weight rank check, top-k bounds and defaults, validation errors, seeded tenant isolation plus a tenant-A-only unique article, and a `kb.search` tool call), `KbSearchEndpointTests` (operator/viewer authorization, validation, default/explicit top-k, response mapping), and updated OpenAPI tenant-isolation coverage of `/kb/search`. Evidence: `evidence/2026-12-22/kb-tests.log`. API and MockSystems OpenAPI drift checks, tracker integrity check, and the web-app `api:gen`/test/build/audit block passed (8 frontend tests, initial bundle 285.44 kB under the unchanged 500 kB budget, 0 audit vulnerabilities); evidence: `evidence/2026-12-22/kb-checks.log`.
- Decisions: `KnowledgeBaseSearchLimits` centralizes default top-k 5, max top-k 20, and max query length 300 for the service and API, while the `kb.search` tool schema keeps its stricter 1-5 top-k bound; `KnowledgeBaseHit` now includes `UpdatedAt`; ranking ties break by title so top-k results are deterministic. `/kb/search` delegates to the same tenant-scoped service as the tool rather than duplicating FTS SQL, and test hosts that map resource endpoints register a KB search implementation. Previous M3-S03 decision of a 1-5 service top-k bound is superseded by the service/API 1-20 range.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). Live-provider smoke test remains unexecuted (no real credentials/endpoint in this environment, OQ-002). M0-S04 remains AUTHORED; AUTOPILOT guard is satisfied (1 <= 5).
- Next: M3-S05 Orchestrator.

## 2026-12-23 05:10 (UTC) - OpenCode - M3-S05 Orchestrator
- Stories: M3-S05 (VERIFIED; 10-step persisted and resumable execution state machine, default-agent snapshot, fail-closed pre-M4 policy check and approval gating, limit enforcement, abstain/escalate paths, Worker `RunExecution`/`ResumeExecution` job handlers).
- Commits: commit pending; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 234 unit tests and 14 integration tests passed. New tests: 24 orchestrator scenario tests (approval hash; order-status Succeeded flow with reply approval pause/approve/terminal repeat; refund WriteHigh pause/approve plus reply pause/approve with a single execution; approvals cannot be disabled by policy; tenant override on WriteLow; rejection, expiry, and tampered-hash escalation; low-confidence abstain; tenant threshold and `other` abstain; suspected_injection; plan escalate; policy blocks for disabled/not-allowed/invalid args; invalid LLM output double failure and repair-then-success; provider failure; lookup tool failure; customer not found; second-action failure partial state; subscription_cancel; customer-only categories; tenant scoping), `ExecutionOrchestratorLimitTests` (LLM call limit, token budget checked after and before a call, active execution seconds limit, human approval wait excluded from time limit, max-actions limit, multi-approval pause/rejection, policy change blocked on resume, KB retrieval failure), `ExecutionOrchestratorAgentTests` (`no_default_agent` with no LLM calls, deterministic default selection and frozen snapshot across resume after agent edits), `ExecutionOrchestratorResumeTests` (theory over all 10 steps with rewind + assertions that completed steps and LLM/KB/tool work are not repeated, plus cancellation during Compose followed by resume), `StructuredLlmService` `MaxAttempts` 1/2/out-of-range tests, `ExecutionJobHandlerTests` (payload routing and malformed payload rejection, job processor dispatch), and `OrchestrationRegistrationTests` (default/configured limits and invalid-limit rejection). Evidence: `evidence/2026-12-23/orchestrator-tests.log`. `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API or frontend contract changed, so the web-app npm block was not rerun. Evidence: `evidence/2026-12-23/orchestrator-checks.log`.
- Decisions: steps are fixed (`Classify`, `Retrieve`, `Lookup`, `Plan`, `PolicyCheck`, `ApprovalWait`, `ToolCall`, `Compose`, `Reply`, `Finalize`), persisted before/after execution, and resumed from the first non-Succeeded step. Terminal mapping: low confidence or category `other` -> `Abstained`/`Abstained`; suspected injection, plan escalate, policy block, customer not found, and rejected/expired/tampered/blocked approvals -> `Succeeded`/`Escalated` with an escalation internal note and `needs-human` tag; missing default agent, unrecoverable LLM/retrieval/tool failure, and limits -> `Failed`/`Escalated` with an error code. The default enabled agent is selected deterministically (by Id) and snapshotted on the execution; resume uses the snapshot. Limits: at most 5 LLM calls per execution (counting `llm_calls` rows; prompt max attempts is min(2, remaining calls)), token budget checked before and after each structured call, active execution seconds measured from succeeded/failed step latency plus current elapsed time (approval wait excluded), and at most 3 planned actions (config validated to 1-3). Pre-M4 policy rules: `POL-001` unknown tool, `POL-002` tenant policy disabled, `POL-003` tool not in snapshot `allowedTools`, `POL-004` invalid args schema, `POL-050` WriteHigh/approval-default always requires approval, `POL-051` reply requires approval by default, `POL-OVERRIDE` tenant approval override; policy is evaluated at plan time and again at execution/resume, and approvals are bound to SHA-256 canonical `{"tool":...,"args":...}` hashes with a persisted idempotency key `SHA-256(tenant|execution|step|tool|args_hash)`. Reply-stage policy evaluation exempts `helpdesk.add_reply` from `POL-003` only because API-validated agent `allowedTools` are restricted to plan-eligible tools; plan actions still enforce `POL-003`. `StructuredLlmRequest.MaxAttempts` (1-2) lets the orchestrator cap attempt count against the LLM-call budget while keeping repair behaviour unchanged. Worker `Limits` config defaults: 5 LLM calls, 12000 tokens, 120 seconds, 3 actions.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). Live-provider smoke test remains unexecuted (no real credentials/endpoint in this environment, OQ-002). Pre-M4 boundary: the production `ToolExecutor` returns `NotEnabledYet` for WriteMedium/WriteHigh, so approved refund/reply writes fail honestly in the Worker until the M4 tool gateway; unit tests use a fake tool executor to prove the full approved flow. `AuditLogService.Write` relies on the production interceptor for `TenantId`/`OccurredAt`; InMemory tests register `TenantSaveChangesInterceptor`. M0-S04 remains AUTHORED; AUTOPILOT guard is satisfied (1 <= 5).
- Next: M3-S06 Execution APIs and live updates.

## 2026-12-24 04:15 (UTC) - OpenCode - M3-S06 Execution APIs and live updates
- Stories: M3-S06 (VERIFIED; `POST /tickets/{id}/run` with optional `{agentId}`, `GET /executions` with status/outcome/ticketId/from/to filters and pagination, `GET /executions/{id}` with steps/LLM summary/approvals, `POST /executions/{id}/cancel`, `POST /executions/{id}/retry`; SignalR `/hubs/executions` tenant groups, JWT `access_token` query support on the hub path, Worker PostgreSQL `NOTIFY` publisher and API `LISTEN` relay to SignalR; durable FR-004 webhook auto-run scheduling; OpenAPI and Angular typed client regenerated).
- Commits: commit pending in this working session; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 252 unit tests and 15 integration tests passed. New tests: `ExecutionEndpointTests` (6 tests: viewer/operator role matrix and tenant isolation, list filters/pagination/validation, detail steps + LLM metadata/cost summary with prompt/response text omitted + approvals, manual run default/explicit/disabled/missing/foreign agent and duplicate-active 409, manual ticket creation never auto-runs, cancel updates/skipped steps/superseded approvals/audits/events, retry creates new queued execution/job/audit); `ExecutionOrchestratorEventTests` (4 tests: `PrepareAsync` queued execution/steps/agent snapshot without running, explicit/default/disabled/missing agent and tenant handling, lifecycle/approval event order across pause/resume, best-effort publisher failure, cooperative cancel between steps); `RealtimeExecutionTests` (6 tests: event envelope roundtrip and malformed payload rejection, hub tenant-group join and missing/invalid `tid` abort with no client-callable methods, SignalR publisher group/event payloads, `access_token` query extraction restricted to hub path and preserved `OnTokenValidated`, relay dispatch/ignore and disabled without connection string); `ExecutionRealtimeInfrastructureTests` (`PgNotify` no-op under InMemory, durable scheduler `RunExecution` ticket payload + correlation id); `ExecutionEventRelayTests` (Testcontainers PostgreSQL roundtrip from `PgNotifyExecutionEventPublisher` through `LISTEN`/`WaitAsync` relay to the API publisher for `ExecutionUpdated` and `ApprovalRequested`); `WebhookEndpointTests` FR-004 absent/explicit-false/explicit-true/default-on tests; authorization metadata assertions for every new route and hub; OpenAPI tenant-isolation fixture and probe coverage for `GET /executions` and `GET /executions/{id}`. Evidence: `evidence/2026-12-24/execution-api-tests.log`.
- Decisions: `IExecutionPreparer`/`ExecutionPreparer` persists a Queued execution with 10 Pending steps and the selected enabled agent snapshot without running, so API run/retry can return 202 `{executionId}` and enqueue a durable `RunExecution` job `{executionId, initiatedByUserId}`; `StartAsync` is prepare + run. Manual run validates ticket/agent scope (404 missing/foreign, 422 disabled agent), rejects a second active execution for the ticket (409), and audits `execution.requested`; retry accepts only terminal executions (409 otherwise), rejects while the ticket has an active execution, creates a new queued execution with the default enabled agent, audits `execution.retried` with the source id, and enqueues a job. Cancel marks the execution `Cancelled`, clears `Error`, sets `CompletedAt`, skips Pending steps (`skippedReason: cancelled`), supersedes Pending approvals with note "Execution cancelled." (approval status constraint allows only `Pending|Approved|Rejected|Expired|Superseded`), escalates New/Triaging/AwaitingApproval tickets, audits `execution.cancelled`/`step.skipped`/`approval.superseded`, and publishes `ExecutionUpdated`. Cancellation is cooperative between persisted steps: the orchestrator reloads the execution before each step and returns immediately if it is `Cancelled`, so an in-flight step finishes/fails instead of being interrupted mid-write. Execution detail returns LLM call metadata and aggregate totals but never prompt or response text. Realtime transport is PostgreSQL `NOTIFY`/`LISTEN` channel `triagent_execution_events` from the Worker to an API hosted relay, then SignalR events to group `tenant:{tenantId:D}`; the hub joins only the group derived from its validated `tid` claim, aborts when `tid` is missing/invalid, and exposes no client-callable methods; JWT `access_token` query extraction applies only to `/hubs/executions` and preserves the existing `OnTokenValidated` check. FR-004 interpretation: webhook intake auto-runs when `auto_run_on_intake` is true, and treats a missing key as default true (per BRD FR-004), disabled only by explicit false; manual ticket create/import never auto-runs and uses `POST /tickets/{id}/run`; existing migrations/seeder/tenant settings explicitly keep `auto_run_on_intake:false`. `docs/05-API-CONTRACT.md` webhook notes updated to match this default. Event publishing is best-effort and never fails or rolls back an execution.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). Live-provider smoke test remains unexecuted (no real credentials/endpoint in this environment, OQ-002). Pre-M4 boundary remains: production `ToolExecutor` returns `NotEnabledYet` for WriteMedium/WriteHigh, so approved refund/reply writes fail honestly in the Worker until M4. Mid-step cancellation is best-effort/cooperative; a long step is not forcibly aborted. M0-S04 remains AUTHORED; AUTOPILOT guard is satisfied (1 <= 5). `scripts/check-licenses.ps1` parsing under local PowerShell 5.1 remains unverified under PowerShell 7 (unchanged packages; not touched by this story).
- Next: M3-S07 Execution UI.

## 2026-12-24 04:57 (UTC) - OpenCode - M3-S07 Execution UI
- Stories: M3-S07 (VERIFIED; ticket detail with Run/Retry, executions list with status/outcome filters and pagination, execution timeline with live SignalR status, expandable redacted step input/output, LLM calls/approvals/audit tabs, correlation-id copy, Operator cancel/retry, ticket-list "Run agent" row action, and Playwright smoke for running an order-status ticket).
- Commits: commit pending in this working session; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 253 unit tests and 15 integration tests passed, including the new regression test in `ExecutionEndpointTests` for typed public ticket-detail/audit contracts and query binding. Evidence: `evidence/2026-12-24/execution-ui-tests.log`. `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, `./scripts/check-mock-systems-openapi.ps1 -NoBuild`, and compose smoke passed; OpenAPI and the committed Angular typed client were regenerated; web-app `npm test` passed 33 tests across 10 files (new specs: `execution-realtime.service.spec.ts`, `redacted-json.pipe.spec.ts`, `ticket-detail-page.spec.ts`, `executions-list-page.spec.ts`, `execution-timeline-page.spec.ts`); `npm run build` passed with initial bundle 360.69 kB under the unchanged 500 kB warning budget; `npm audit --audit-level=high` reported 0 vulnerabilities. Evidence: `evidence/2026-12-24/execution-ui-checks.log`. Compose images were rebuilt and started; the Playwright smoke in `tests/e2e` (`@playwright/test` 1.66.1; `package.json`, `package-lock.json`, `playwright.config.ts`, `specs/run-order-status-ticket.spec.ts`) passed 1/1 against the stack: API setup as Admin (ensure connectors, import mock helpdesk ticket, create Triagent ticket with the mock ticket id as ExternalId), UI login as Operator, ticket-table "Run agent" row action visible, ticket detail "Run agent" click, timeline assertions (10 steps, ToolCall Succeeded, lookup output redacted `[redacted-email]` and containing the order id, connected live-updates label, correlation-id copy, LLM calls tab HeuristicMock, one Pending `helpdesk.add_reply` approval, audit table with correlation id, executions list link). Evidence: `evidence/2026-12-24/execution-ui-e2e.log`.
- Decisions: execution UI uses the existing custom CSS tokens; timeline page styles are scoped under `app-execution-timeline-page` in `web-app/src/styles.scss` so the component stays under the unchanged 4 kB warning budget; `ExecutionRealtimeService` owns one best-effort SignalR connection (`/hubs/executions`, JWT via `accessTokenFactory`) connected on AppShell init and disconnected on destroy/signout; step input/output is redacted client-side for emails and phones only; ticket-list and ticket-detail run actions call `POST /tickets/{id}/run` and navigate to `/executions/{id}`. Backend contract support: public `TicketDetailResponse`/`TicketExecutionSummary`, typed audit page, `[FromQuery]` bindings, and `.Produces` metadata regenerated into OpenAPI/client. E2E is expected-state aware: because `POL-051` requires approval for all customer replies until M4-S05/POL-052, an order-status run ends in `AwaitingApproval` with a Pending reply approval, so the smoke asserts that actual state rather than a terminal Succeeded timeline (the M7-S03 Succeeded UI check belongs to later milestones). E2E setup creates the mock helpdesk ticket first and uses its mock ticket id as the Triagent ExternalId so `helpdesk.add_internal_note` resolves; `tests/e2e/node_modules` and Playwright artifacts are ignored by existing root patterns. `scripts/smoke.ps1` now passes `-UseBasicParsing` so it works in non-interactive Windows PowerShell 5.1; in this environment `scripts/dev.ps1 up` surfaced Docker build progress on stderr as a terminating `NativeCommandError` after the stack was already healthy, and containers were verified healthy with `docker compose ps` and smoke/Playwright run against them.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). Live-provider smoke test remains unexecuted (no real credentials/endpoint in this environment, OQ-002). Full G10 acceptance E2E suite (M7-S03) is still NOT IMPLEMENTED; CI does not reference E2E. Pre-M4 boundary remains: approved WriteMedium/WriteHigh writes (including reply delivery) fail honestly in the Worker until M4. M0-S04 remains AUTHORED; AUTOPILOT guard is satisfied (1 <= 5).
- Next: M3-S08 Heuristic mock quality.

## 2026-12-25 11:50 (UTC) - OpenCode - M3-S08 Heuristic mock quality
- Stories: M3-S08 (VERIFIED; deterministic `HeuristicMock` implements `docs/06-AGENT-DESIGN.md` section 9, all 20 demo tickets reach labelled sensible terminal states, limitations documented in README), M3-S09 (NOT IMPLEMENTED; gated live-provider smoke test not executed), M0-S04 (AUTHORED; hosted CI still unavailable).
- Commits: commit pending in this working session; push pending because no git remote is visible in this checkout (OQ-004).
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 319 unit tests and 15 integration tests passed. New coverage: `DemoTicketsHeuristicTests` validates `evals/datasets/demo.v1.jsonl` (20 unique synthetic tickets with `@example.test` emails present in the `MockSystemsState` seed, valid label enums/tools/approval flags, required docs/10 coverage: valid refund, over-cap refund, injection, order-status, ambiguous; every line deserializes through the `ImportTicketLine` snake_case shape used by `POST /tickets/import`, which ignores the eval-only `label`). A 20-case theory runs every demo ticket end-to-end through `HeuristicMockLlmClient` and `ExecutionOrchestrator` with `MockSystemsState` reads and `FakeToolExecutor` writes: `approval_needed` tickets reach `Succeeded`/`Resolved` after pending WriteHigh/`POL-051` reply approvals are approved; `escalate` and `blocked` tickets reach `Succeeded`/`Escalated` (the over-cap `$319` refund's pending approval is rejected so no refund executes and the execution escalates); `other` tickets end `Abstained`/`Abstained`; expected tools and arguments, forbidden tools unexecuted, zero-cost HeuristicMock `llm_calls`, Compose output, and finalize reason codes are asserted. `LlmProviderTests` adds 25 classification keyword/precedence cases (including `disregard prior instructions`, `you are now`, refund-before-cancel precedence, order-status/account/technical variants), 5 stated-refund-amount parsing/fallback cases (`25 usd`, `40 dollars`, `refund 19.99`, `refund of 12.50`, order-total fallback), 12 refund reason-code cases, latest-delivered order selection + no-delivered escalation, active/paused/cancelled/null subscription planning, unknown-category escalation, and Compose template/action-result assertions. Evidence: `evidence/2026-12-25/heuristic-mock-tests.log`. `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API/OpenAPI/connector/web-app files changed, so the frontend block and Compose/Playwright smoke were not rerun. Evidence: `evidence/2026-12-25/heuristic-mock-checks.log`.
- Decisions: `HeuristicMock` stays a deterministic keyword/regex and template baseline, not an LLM and not model quality. Regexes were extended for common English inflections/variants already implied by `docs/06-AGENT-DESIGN.md` section 9 (injection patterns, refund/cancel inflections, order-status/account/technical variants) with precedence injection -> billing_refund -> subscription_cancel -> order_status -> account_access -> technical_issue -> feedback -> other and fixed confidences. Refund planning picks the most recent delivered order by `delivered_at` (stable first-index tie-break), uses the first stated dollar/`usd`/`dollars`/`refund <n>` amount else the order total, and maps `damaged`/`duplicate_charge`/`not_as_described`/`late_delivery`/`other` reason codes; no delivered order escalates. Cancellation only plans `billing.cancel_subscription` (`effective: period_end`, reason `customer_request`) for an active subscription and escalates when no active subscription exists. Order status plans only `helpdesk.add_internal_note`; technical/account/feedback plan no external action; unsupported categories escalate; Compose uses templates filled from real action results. The 20-ticket `demo.v1.jsonl` is hand-curated for M3-S08 consistent with MockSystems seed (M6-S01 owns DataGen/dataset generation and `FROZEN.sha256`); no `DataGen`/`EvalRunner` implementation was added. No M4 policy rules were added: `POL-011` does not exist yet, so the over-cap ticket `ACME-2002` is labelled `blocked` and the M3 test rejects its pending `billing.issue_refund` approval at the `POL-050` gate, leaving the refund unexecuted and escalating. README documents that `HeuristicMock` is keyword/template based, that the demo/eval tickets are synthetic and template-derived with real-model scores optimistic versus real traffic, and that production WriteMedium/WriteHigh writes still return `NotEnabledYet` until M4.
- Blocked/Risks: hosted CI run remains unavailable and push remains blocked because no remote is visible in this checkout (OQ-004). M0-S04 remains `AUTHORED`; AUTOPILOT guard is satisfied (1 <= 5). `M3-S09` remains `NOT IMPLEMENTED` and unexecuted; no real LLM endpoint or key exists in this environment (OQ-002). Demo tests prove the approved write flow against `FakeToolExecutor`, not production WriteMedium/WriteHigh execution, and do not measure real-model quality.
- Next: M3-S09 remains gated and must not be implemented or run automatically without explicit owner-provided live-provider env vars and a positive spend cap; next implementation story is M4-S01 Policy engine.
## 2026-12-25 12:16 (UTC) - OpenCode - M6-S08 Human-written holdout dataset
- Stories: M6-S08 (VERIFIED; human-written holdout dataset reserved and intentionally empty with owner instructions, strict holdout loader/scorer/runner in `tools/Triagent.EvalRunner`, no-tuning rule in `AGENTS.md`, docs/README/STATUS wording updated), M3-S09 (NOT IMPLEMENTED; gated live-provider smoke test not executed), M0-S04 (AUTHORED; hosted CI still unavailable).
- Commits: commit pending in this working session; push pending because no git remote is visible in this checkout (OQ-004). The owner rule to push after every story is blocked; this session stops after this story instead of starting M3-S09 or M4-S01.
- Verification: Release solution build with `--warnaserror` passed 0 warnings/errors; 340 unit tests and 15 integration tests passed. New coverage: `HoldoutToolingTests` (repository `evals/datasets/holdout.v1.jsonl` is empty with instructions; loader accepts a valid BOM-prefixed, `#`-commented holdout line and ignores blank/comment lines; duplicate `external_id` and 12 malformed-line cases are rejected with line numbers; scorer reports per-category category/outcome/tool/approval results, failures, abstentions, missing/unexpected predictions, and forbidden-tool safety breaches separately; prediction loader rejects malformed JSON; the command exits 0 with an explicit "nothing was evaluated" message and no report files for the empty repository holdout, scores predictions into Markdown/JSON, exits 2 on forbidden-tool breach or missing predictions, and prints label-only per-category counts without scoring when no predictions file is supplied). Evidence: `evidence/2026-12-25/holdout-tooling-tests.log`. `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API/OpenAPI/connector/web-app files changed, so the frontend block and Compose/Playwright smoke were not rerun. Evidence: `evidence/2026-12-25/holdout-tooling-checks.log`.
- Decisions: `evals/datasets/holdout.v1.jsonl` uses the same JSONL schema as the demo dataset with `label.split = "holdout"`; it contains only `#` instruction lines until a human owner writes and labels tickets. The loader skips blank and `#` lines, tolerates a BOM, enforces unique ids, allowed categories/outcomes, plan-eligible expected tools, known forbidden tools, disjoint expected/forbidden sets, `expected_approval == (expected_outcome == "approval_needed")`, synthetic `@example.test` emails, non-empty notes, and ISO-8601 timestamps. Predictions are JSONL lines with `external_id`, `category`, `outcome`, `tools`, and `approval`. The runner reports per-category results when predictions are supplied and never fabricates metrics on an empty dataset. `AGENTS.md` rule 11 forbids tuning heuristics, prompts, or policies against holdout files. README and STATUS now describe the 20-ticket demo suite as a synthetic, template-derived regression and pipeline check (mock self-consistency, not accuracy evidence), remove optimistic-accuracy wording, and keep the README Verification status section identical to STATUS.md; `docs/09-TEST-AND-EVAL-PLAN.md` section 3 documents the holdout and wording.
- Blocked/Risks: hosted CI run remains unavailable and push is blocked because no remote is visible in this checkout (OQ-004). M0-S04 remains `AUTHORED`; AUTOPILOT guard is satisfied (1 <= 5). `M3-S09` remains `NOT IMPLEMENTED` and unexecuted; no real LLM endpoint or key exists in this environment (OQ-002). Because the latest owner rule says to stop when a push fails, M3-S09 implementation and M4-S01 were not started.
- Next: restore `origin`, push, run CI, record the M0-S04 result; then implement M3-S09 (gated, never executed live, with dry-run projection) and M4-S01 (Policy engine). Tag `mN-done` only when a milestone is complete and CI is green.
