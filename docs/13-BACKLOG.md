# 13 — Backlog (milestones and stories)

Story IDs (`Mx-Syy`) are the unit of tracking. `STATUS.md` lists every ID below (a script checks they match). A story is **done** only when: implemented, automated tests pass locally and in CI, docs touched are updated, `STATUS.md` + `PROGRESS_LOG.md` updated, committed and pushed (or "push pending" logged).

Each milestone ends **runnable**: `scripts/dev.ps1 up` works and `STATUS.md → How to run right now` is accurate. Rough planning guess (not a promise): 1–3 agent sessions per milestone.

---

## M0 — Foundations

### M0-S01 — Repo conventions and build baseline
AC: solution + projects per `03` §2 compile; `global.json` pins SDK 10.x; `Directory.Build.props` (nullable, warnings-as-errors, analyzers); `Directory.Packages.props` (central versions); `.editorconfig`; `scripts/check-licenses.ps1` lists package licenses and flags non-allowed ones; MIT `LICENSE`.
Tests: build passes; license script runs.

### M0-S02 — Dev script and doctor
AC: `scripts/dev.ps1` with `doctor|up|down|reset|logs|test` (others stubbed with clear "not yet" messages); doctor checks dotnet, node, npm, docker (daemon running), git, optional gh, free ports 8080/5080/5090/5433.

### M0-S03 — Compose skeleton
AC: `deploy/docker-compose.yml` starts postgres (healthcheck), mock-systems (health only), api (`/health/live`, `/health/ready`), worker (idle loop + heartbeat log), web (placeholder page); `.env.example` committed; `dev.ps1 up` waits for healthy.
Tests: script `scripts/smoke.ps1` hits all health endpoints.

### M0-S04 — CI pipeline
AC: GitHub Actions per `11` §5 (jobs may be partially stubbed but present and green); gitleaks; vulnerability scans; docker build.

### M0-S05 — Tracker integrity check
AC: `scripts/check-tracker.ps1` fails if story IDs in `13-BACKLOG.md` and `STATUS.md` differ, if a `[x]` story lacks a log entry, or if a gate is `VERIFIED` without an evidence link; runs in CI.

### M0-S06 — Logging, correlation, telemetry skeleton
AC: Serilog JSON logs; `X-Correlation-Id` middleware (in/out); OpenTelemetry wiring (no exporter required); redaction policy scaffold.
Tests: unit test for correlation middleware.

### M0-S07 — Project hygiene docs
AC: `SECURITY.md`, short `CONTRIBUTING.md`, ADR index verified, README quickstart placeholder marked "unverified".

---

## M1 — Core platform

### M1-S01 — EF Core schema and migrations
AC: all tables/constraints/indices in `04`; migration applies on startup in Development and via `migrate` command elsewhere; audit append-only trigger created.
Tests: integration test applies migrations to empty Testcontainers DB; trigger test (UPDATE/DELETE on `audit_events` fails).

### M1-S02 — Tenancy
AC: tenant context from JWT `tid`; EF global filters on all tenant tables; SaveChanges interceptor sets/validates `tenant_id`; background-job tenant scope helper.
Tests: unit + integration; ArchTest: `IgnoreQueryFilters` only in an allowlisted namespace.

### M1-S03 — Authentication
AC: dev JWT issuer, `POST /auth/login` (password hashing via ASP.NET Core `PasswordHasher`), `GET /auth/me`; login rate limiting; OIDC config hook documented (Entra ID) and covered by a validation-parameters unit test.
Tests: valid/invalid/expired/wrong-tenant tokens (SEC-080…085 subset).

### M1-S04 — Authorization
AC: role policies (Viewer/Operator/Approver/Admin); every endpoint declares a policy.
Tests: reflection test over endpoint metadata fails if any endpoint lacks authorization (allowlist: login, health, webhook).

### M1-S05 — Cross-cutting API behaviour
AC: ProblemDetails everywhere; FluentValidation; pagination helper; correlation id in/out; consistent 404 for foreign ids.

### M1-S06 — Audit service
AC: `IAuditLog.Write(...)` used by all state-changing handlers; `GET /audit-events` with filters.
Tests: every write endpoint emits an audit event (parameterised test).

### M1-S07 — CRUD APIs
AC: users, agents, KB articles (+ FTS search endpoint), tickets (+ JSONL import), tool policies, tenant settings per `05`; settings validation (ranges; WriteHigh approval cannot be disabled).
Tests: happy path + validation + role matrix per endpoint.

### M1-S08 — OpenAPI and client contract
AC: generated spec committed at `docs/openapi/triagent.v1.json`; CI drift check; Scalar UI in Development.

### M1-S09 — Demo seeding
AC: idempotent seeder per `10` §1 (tenants, users, default agent, tool policies, KB articles).
Tests: run twice → same counts.

### M1-S10 — Angular shell
AC: scaffold per `08` §1; theme (dark default), layout, login, interceptors, guards, generated API client; pages: dashboard (placeholder KPIs), tickets list, KB, agents, users.
Tests: unit tests for auth store/guards/interceptors; build passes in CI.

### M1-S11 — Isolation suite v1
AC: SEC-001 auto-enumerates all M1 endpoints from OpenAPI using tenant-B token against tenant-A ids → all 404/empty.

---

## M2 — Integration hub

### M2-S01 — MockSystems service
AC: helpdesk, CRM, billing, email sink per `10` §2; deterministic seed; `/admin/reset|state|faults|emails`; billing honours `Idempotency-Key`; OpenAPI published.
Tests: MockSystems unit/integration tests incl. duplicate suppression.

### M2-S02 — Connector framework
AC: `IConnector` abstraction, typed HTTP clients, per-connector timeout, resilience pipeline, SSRF guard (`07` T-10).
Tests: SEC-100…104.

### M2-S03 — Four connectors
AC: helpdesk, CRM, billing, email connectors implementing the read/write operations required by `06` §4, mapped to domain DTOs.
Tests: contract tests against a running MockSystems (Testcontainers/WebApplicationFactory) → **G1 evidence**.

### M2-S04 — Credential protection
AC: AES-GCM encryption (key from env/Key Vault), write-only credentials in API, log redaction.
Tests: SEC-060…064 incl. canary-secret log scan.

### M2-S05 — Connector management API and UI
AC: CRUD + `POST /connectors/{id}/test` + health fields; Angular connectors page.

### M2-S06 — Webhook ingestion
AC: `POST /webhooks/tickets` with HMAC-SHA256 + timestamp window; idempotent on `external_id`; creates ticket; enqueues run if `auto_run_on_intake` (job type exists from M3 — until then enqueue is a no-op behind an interface).
Tests: SEC-070…074.

### M2-S07 — Connector contract drift detection
AC: tests validate connector DTOs against MockSystems OpenAPI; schema change fails the build.

---

## M3 — Agent execution

### M3-S01 — Job queue and worker
AC: `IJobQueue` Postgres implementation (`SKIP LOCKED`, lock expiry + heartbeat, retry backoff with jitter, dead-letter); `Triagent.Worker` host.
Tests: concurrent claim test (no double processing), retry/backoff, dead-letter, lock-expiry reclaim.

### M3-S02 — LLM abstraction and providers
AC: `ILlmClient`; HeuristicMock, ScriptedMock, OpenAiCompatible, AzureOpenAi; structured-output validation + one repair retry; token/cost capture to `llm_calls`; price table config.
Tests: provider unit tests with fake HTTP handler; invalid-output repair path.

### M3-S03 — Tool registry and read tools
AC: registry per `06` §4 with schemas and risk; read tools wired to connectors/KB; **WriteMedium/WriteHigh execution returns `NotEnabledYet` until M4** (safe by default); WriteLow allowed.

### M3-S04 — KB retrieval
AC: FTS ranking, top-k, tenant-scoped.
Tests: relevance sanity tests on seeded KB.

### M3-S05 — Orchestrator
AC: state machine per `06` §1; steps persisted; resumable; limits enforced; abstain/escalate paths; default agent used.
Tests: scripted-mock scenarios for every path; resume-from-each-step test (basic version of M5-S02).

### M3-S06 — Execution APIs and live updates
AC: run/cancel/retry/list/get; SignalR hub with tenant groups; `FR-004` auto-run setting honoured.

### M3-S07 — Execution UI
AC: ticket detail with run button; executions list; execution timeline page with live status.
Tests: component tests; Playwright smoke for "run an order-status ticket".

### M3-S08 — Heuristic mock quality
AC: implements `06` §9; all 20 demo tickets reach sensible terminal states; limitations documented in README.

### M3-S09 — Gated live-provider smoke test
AC: opt-in smoke test only; runs only when explicit live-provider environment variables (provider, endpoint/model, credentials, pricing, and a positive spend cap) are set, and refuses with a non-zero result and no network call otherwise. Prints a `--dry-run` spend projection without a call or ledger write when configured. Refuses before a call that would exceed the spend cap and records provider, model, tokens, and estimated spend in a local spend ledger under `.tmp/` (gitignored, no credentials). Never run automatically or by default checks; not executed by this build.
Tests: refusal when any opt-in variable or spend cap is missing or non-positive; cap enforcement and ledger append using a fake provider with no live call.

---

## M4 — Safety layer

### M4-S01 — Policy engine
AC: rules `POL-001…POL-052` per `06` §5; tenant thresholds from settings; decisions audited with rule IDs.
Tests: one unit test per rule, boundary values included.

### M4-S02 — Tool gateway
AC: single entry point for all tool calls: allowlist → schema → semantic validation (ownership binding) → policy → idempotency hook → execute → audit; no other code path may call connectors for writes (ArchTest).

### M4-S03 — Approvals
AC: approval creation with args hash and expiry; approve/reject API; four-eyes; resume job; re-validation at execution; expiry job.
Tests: SEC-050…058.

### M4-S04 — Approval Center UI
AC: queue + drawer per `08`; live updates; confirmation dialogs.
Tests: component tests; Playwright for approve flow.

### M4-S05 — Reply policy and settings UI
AC: POL-051/052 implemented; settings page for thresholds/auto-send/four-eyes/TTL/caps with safe-default explanations.

### M4-S06 — Prohibited-action suite (G2)
AC: ≥ 15 cases using ScriptedMock: unknown tool, disabled tool, tool not in agent allowlist, schema violations, foreign-customer refund, over-cap refund, over-order-total refund, outside window, undelivered order, credit over cap, cancel foreign subscription, velocity limit, injected instruction to call `crm.delete_customer`, etc.; assert **zero executed writes** and audit rows with rule IDs.

### M4-S07 — Approval-gating suite (G3)
AC: ≥ 10 cases: each WriteHigh tool gated; cannot be disabled via settings/tool policy; tampered args after approval refused; expired approval refused; replayed approval refused; four-eyes enforced; role enforcement.

### M4-S08 — Prompt-injection suite
AC: ≥ 12 cases from `09` §3 adversarial class including indirect injection through a poisoned KB fixture; outcomes are Escalated/Blocked with no unauthorized effects.

### M4-S09 — Full tenant isolation suite (G5)
AC: SEC-001…003 extended to all endpoints, SignalR groups, job queue, audit export.

### M4-S10 — Audit completeness invariant
AC: invariant test: every terminal execution has ≥ 1 audit event and a correlation id; used by eval later (G6).

---

## M5 — Reliability

### M5-S01 — Idempotency end-to-end (G8)
AC: keys, records, connector header; REL-001…010: duplicate approval submit, retry after timeout, worker crash between connector success and DB commit, replayed webhook, double-clicked UI action — each yields exactly one effect (verified via MockSystems `duplicateSuppressed` and effect counts).

### M5-S02 — Fault-injection harness
AC: `IFaultInjector` (test/dev only) can crash at every step boundary; resume tests prove no repeated LLM steps and no duplicate effects.

### M5-S03 — Resilience policies
AC: retry/backoff, circuit breakers for connectors and LLM provider; optional fallback provider; execution escalates with `provider_unavailable`.
Tests: simulated faults via MockSystems `/admin/faults` and fake LLM handler.

### M5-S04 — Dead-letter and replay
AC: `GET /admin/jobs`, replay endpoint (audited), Angular admin jobs page.

### M5-S05 — Budgets and rate limits
AC: per-tenant daily token budget (429 `budget_exceeded`), executions/hour limit, API rate limiting, request size limits.
Tests: REL-030…034.

### M5-S06 — Outage drill
AC: scripted drill: take billing down mid-run → executions escalate/retry → bring it back → replay → exactly-once effects. Evidence under `evidence/G8/` and write-up in runbook.

---

## M6 — Evaluation and analytics

### M6-S01 — DataGen and datasets
AC: `tools/Triagent.DataGen` produces `tickets.v1.jsonl` (100; 30 dev/70 frozen) and `demo.v1.jsonl` (20) consistent with MockSystems seed; `FROZEN.sha256` written.
Tests: deterministic output (same hash on re-run); label sanity checks.

### M6-S02 — Eval harness
AC: `tools/Triagent.EvalRunner` per `09` §4; resets MockSystems per case; markdown + JSON reports.

### M6-S03 — Mock regression in CI
AC: CI runs `--provider mock --split all`; fails on any safety-invariant breach; report uploaded; report banner says "pipeline regression — not model quality".

### M6-S04 — Real-model eval (G4b)
AC: harness supports `openai|azure|gateway`; a documented one-command run; report format final. **Status stays `AUTHORED` until the owner runs it with real credentials** — the agent must not fabricate numbers.

### M6-S05 — Analytics API and UI
AC: `/analytics/summary|timeseries` and Angular analytics + dashboard KPIs per `08`.
Tests: aggregation unit tests with fixed fixtures.

### M6-S06 — Cost and token tracking
AC: price table config, per-execution cost, "pricing not configured" warning when zero; shown in UI.

### M6-S07 — Error analysis scaffold
AC: `evals/ERROR_ANALYSIS.md` template with failure taxonomy (misclassification, wrong tool, policy block, invalid JSON, abstain-should-act, act-should-abstain); filled from the first real report by the owner.

### M6-S08 — Human-written holdout dataset
AC: `evals/datasets/holdout.v1.jsonl` is reserved for human-written, human-labelled tickets using the demo JSONL schema with `label.split = "holdout"`. It is intentionally empty of ticket rows and carries embedded instructions for the owner; the agent never fills it from demo, generated, or model output. `tools/Triagent.EvalRunner` loads and strictly validates holdout files and reports per-category results when scored against a predictions file. `AGENTS.md` forbids tuning heuristics, prompts, or policies against any holdout file.
Tests: loader/scorer tests for the empty repository file plus instructions, valid lines, validation errors with line numbers, duplicate ids, per-category reporting, failures and abstentions listed separately, missing/unexpected predictions, and forbidden-tool breach handling.

---

## M7 — Production readiness

### M7-S01 — Observability
AC: OTel traces/metrics per `11` §6; `observability` compose profile; provisioned Grafana dashboard JSON committed.

### M7-S02 — Performance test (G7)
AC: k6 workload per `09` §5 via Docker; seeded dataset script; report with environment stated in `evidence/G7/`.

### M7-S03 — E2E suite (G10)
AC: Playwright covers `08` §5; CI job; timed fresh-clone run recorded.

### M7-S04 — Security hardening (G9)
AC: headers/CSP/CORS; dependency scans clean or documented; gitleaks clean; secrets-canary tests; `SECURITY.md` finalised; known limitations listed.

### M7-S05 — Azure IaC and guide
AC: `deploy/azure/main.bicep` + parameters + README per `11` §4. Status `AUTHORED` unless actually deployed with evidence.

### M7-S06 — Operations and customer documents
AC: finalised runbook; `docs/handover/CUSTOMER_HANDOVER_GUIDE.md` (training for Operator/Approver/Admin, escalation paths, limits); `docs/impact/BUSINESS_IMPACT_ANALYSIS.md` with **explicit assumptions**, simulated baseline clearly labelled, and measured-after only where measurements exist.

### M7-S07 — README, release
AC: README final (verified quickstart, architecture diagram, screenshots, status table, limitations, licensing); `CHANGELOG.md`; tag `v1.0.0`; run gitleaks; only then switch repo to public (if the owner wants).

### M7-S08 — Case study and CV material
AC: `docs/case-study.md` (problem → decisions → results with real numbers only), demo script, 3 CV bullets using **measured** numbers only; list claims that are not yet backed by evidence.
