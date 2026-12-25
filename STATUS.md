# Triagent — STATUS

> Single source of truth for **what is done, what is verified, and what is left**. Updated by the building agent in the same commit as the work. Checked by `scripts/check-tracker.ps1`.

**Last updated:** 2026-12-25 - M4-S01 Policy engine verified: deterministic `POL-001..POL-052` rules with tenant settings thresholds, fail-closed semantic checks, rule-ID audit events at plan, execution-time, approval-resume and reply stages, and per-rule boundary tests; 394 unit + 15 integration tests.
**Overall:** 35/66 stories done · 0/10 gates verified · **Current milestone:** M4
**Remote:** no remote is visible in this checkout (`git remote -v` is empty); push pending (OQ-004).

**Status vocabulary:** `TODO` · `IN-PROGRESS` · `DONE` (implemented + tests pass locally) · `VERIFIED` (evidence committed in `evidence/`) · `AUTHORED` (written but cannot be verified in the build environment) · `NOT IMPLEMENTED` (planned; implementation has not started) · `BLOCKED` (needs a human action; say which)

## Verification status

As of 2026-12-25, **35/66 stories are done** and **31 are `VERIFIED`** by passing recorded local output: M0-S02, M0-S03, M0-S06, M0-S07, M1-S01, M1-S02, M1-S03, M1-S06, M1-S07, M1-S08, M1-S09, M1-S10, M1-S11, M2-S01, M2-S02, M2-S03, M2-S04, M2-S05, M2-S06, M2-S07, M3-S01, M3-S02, M3-S03, M3-S04, M3-S05, M3-S06, M3-S07, M3-S08, M3-S09, M4-S01, and M6-S08. M0-S01, M0-S05, M1-S04, and M1-S05 are ticked `[x]` as done. M3-S02 qualification: verified with mock and scripted providers; OpenAI-compatible and Azure clients not yet exercised against a real endpoint; redaction covers emails and phones only. **1 story remains `AUTHORED`:** M0-S04 has no hosted CI run result. M3-S09 (gated live-provider smoke test) is implemented in `tools/Triagent.LiveSmoke` and verified with fake-provider unit tests only; no live provider call was executed, and it refuses without explicit opt-in environment variables, a positive spend cap, and pricing, prints a `--dry-run` projection, and records provider, model, tokens, and estimated spend in a local `.tmp/` ledger. M4-S01 (policy engine) implements rules `POL-001..POL-052` with tenant settings thresholds, decisions audited with rule IDs at plan, execution-time, approval-resume and reply stages, fail-closed semantic checks, and per-rule boundary tests; the M4-S05 policy settings UI and safe-default explanations remain `NOT IMPLEMENTED`. The 20-ticket demo suite (`evals/datasets/demo.v1.jsonl`) is a synthetic, template-derived regression and pipeline check; it is mock self-consistency, not accuracy evidence. The human-written holdout dataset (`evals/datasets/holdout.v1.jsonl`) is reserved for tickets written and labelled by a human owner, starts empty with instructions, and must never be tuned against. **0/10 release gates are verified.**

## How to run right now

**Local Compose and smoke verification passed on 2026-12-22.** Fresh-clone Quickstart verification for G10 remains open. Prerequisites: .NET SDK 10.0.401 or later in the 10.0 feature band, Node/npm, Git, Docker Desktop.

```powershell
./scripts/dev.ps1 doctor
./scripts/dev.ps1 up
./scripts/dev.ps1 verify
dotnet restore Triagent.sln --ignore-failed-sources -m:1
dotnet build Triagent.sln --no-restore -m:1
```

Compose startup, seeded demo, and the Testcontainers suite passed locally; see `evidence/2026-12-22/compose-verify-explicit-e2e.log`. The Playwright execution-UI smoke against the Compose stack passed on 2026-12-24; see `evidence/2026-12-24/execution-ui-e2e.log`. The timed fresh-clone G10 check remains unverified.

## Milestones

| Milestone | Title | Stories done | Status | Tag | Completed |
|---|---|---|---|---|---|
| M0 | Foundations | 6/7 | IN-PROGRESS | — | — |
| M1 | Core platform | 11/11 | IN-PROGRESS | — | — |
| M2 | Integration hub | 7/7 | IN-PROGRESS | — | — |
| M3 | Agent execution | 8/9 | IN-PROGRESS | - | - |
| M4 | Safety layer | 1/10 | IN-PROGRESS | - | - |
| M5 | Reliability | 0/6 | TODO | — | — |
| M6 | Evaluation and analytics | 1/8 | IN-PROGRESS | - | - |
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
- [x] M0-S02 — Dev script and doctor (VERIFIED: doctor and full verify passed; see `evidence/2026-12-22/doctor.log` and `evidence/2026-12-22/compose-verify.log`)
- [x] M0-S03 — Compose skeleton (VERIFIED: Compose startup and all smoke checks passed; see `evidence/2026-12-22/compose-verify.log`)
- [ ] M0-S04 — CI pipeline (AUTHORED: workflow is configured, but no hosted run URL/result is available in this checkout)
- [x] M0-S05 — Tracker integrity check
- [x] M0-S06 — Logging, correlation, telemetry skeleton (VERIFIED: `./scripts/dev.ps1 test` passed with 57 unit and 11 integration tests; see `evidence/2026-12-22/dev-test.log`)
- [x] M0-S07 — Project hygiene docs (VERIFIED: tracker check passed; see `evidence/2026-12-22/check-tracker.log`)

### M1 — Core platform
- [x] M1-S01 — EF Core schema and migrations (VERIFIED: fresh PostgreSQL migration and append-only audit test passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M1-S02 — Tenancy (VERIFIED: PostgreSQL tenant-isolation and write-validation integration tests passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M1-S03 — Authentication (VERIFIED: authentication credential-store integration test passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M1-S04 — Authorization
- [x] M1-S05 — Cross-cutting API behaviour
- [x] M1-S06 — Audit service (VERIFIED: PostgreSQL audit filtering, pagination, and isolation integration tests passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M1-S07 — CRUD APIs (VERIFIED: API and PostgreSQL-backed resource integration checks passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M1-S08 — OpenAPI and client contract (VERIFIED: API OpenAPI drift check passed; see `evidence/2026-12-22/check-openapi.log`)
- [x] M1-S09 — Demo seeding (VERIFIED: Testcontainers seeder-twice/count test passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M1-S10 — Angular shell (VERIFIED: generation, 8 frontend tests, production build at 285.44 kB, and npm audit passed; see `evidence/2026-12-22/frontend-checks.log`)
- [x] M1-S11 — Isolation suite v1 (VERIFIED: OpenAPI-driven Testcontainers tenant-isolation test passed; see `evidence/2026-12-22/integration-tests.log`)

### M2 — Integration hub
- [x] M2-S01 — MockSystems service (VERIFIED: Compose smoke and full local solution tests passed; see `evidence/2026-12-22/compose-verify-explicit-e2e.log` and `evidence/2026-12-22/dev-test.log`)
- [x] M2-S02 — Connector framework (VERIFIED: full local solution tests passed; see `evidence/2026-12-22/dev-test.log`)
- [x] M2-S03 — Four connectors (VERIFIED: full local solution tests passed; see `evidence/2026-12-22/dev-test.log`)
- [x] M2-S04 — Credential protection (VERIFIED: full local solution tests passed; see `evidence/2026-12-22/dev-test.log`)
- [x] M2-S05 — Connector management API and UI (VERIFIED: Compose smoke, backend integration, and frontend checks passed; see `evidence/2026-12-22/compose-verify-explicit-e2e.log` and `evidence/2026-12-22/frontend-checks.log`)
- [x] M2-S06 — Webhook ingestion (VERIFIED: full local solution tests and Compose verification passed; see `evidence/2026-12-22/dev-test.log` and `evidence/2026-12-22/compose-verify-explicit-e2e.log`)
- [x] M2-S07 — Connector contract drift detection (VERIFIED: MockSystems OpenAPI drift check passed; see `evidence/2026-12-22/check-mock-systems-openapi.log`)

### M3 — Agent execution
- [x] M3-S01 — Job queue and worker (VERIFIED: Testcontainers queue concurrency, retry, lease reclaim, and dead-letter test passed; see `evidence/2026-12-22/integration-tests.log`)
- [x] M3-S02 - LLM abstraction and providers (VERIFIED: verified with mock and scripted providers; OpenAI-compatible and Azure clients not yet exercised against a real endpoint; redaction covers emails and phones only. Provider fake-HTTP, structured-output validation and one repair retry, pricing, and DI tests plus PostgreSQL `llm_calls` capture/redaction/tenant-scope integration test passed; 104 unit + 12 integration; see `evidence/2026-12-22/llm-tests.log`)
- [x] M3-S03 — Tool registry and read tools (VERIFIED: code-defined 12-tool registry with JSON schemas, risk levels, approval defaults, and shared plan-eligible list; connector/KB read tools and WriteLow helpdesk tools execute with tenant-scoped connector lookup and safe error mapping; WriteMedium/WriteHigh return `NotEnabledYet` before validation or lookup; `GET /tools`, OpenAPI/client regeneration, unit and PostgreSQL KB-search integration tests passed; 153 unit + 13 integration; see `evidence/2026-12-22/tool-tests.log`)
- [x] M3-S04 — KB retrieval (VERIFIED: PostgreSQL English FTS uses weighted title/tags/body vectors ranked by `ts_rank` with a deterministic title tie-break; top-k is bounded and defaulted (tool default 5, max 5; service and API 1–20) and tenant scope is enforced by the EF query filter; the `kb.search` tool and `GET /kb/search` share `IKnowledgeBaseSearch`; seeded-KB relevance sanity tests, endpoint validation/role tests, and seeded top-k/tenant-isolation integration tests passed; 155 unit + 14 integration; see `evidence/2026-12-22/kb-tests.log`)
- [x] M3-S05 - Orchestrator (VERIFIED: state machine over the 10 persisted steps (`Classify`, `Retrieve`, `Lookup`, `Plan`, `PolicyCheck`, `ApprovalWait`, `ToolCall`, `Compose`, `Reply`, `Finalize`) with persisted inputs/outputs and idempotency keys; resumable from each step without repeating completed LLM/retrieval/tool steps; default enabled agent selected deterministically, snapshotted, and used across resume; limits enforced for 5 LLM calls/execution, token budget before and after calls, active execution seconds (human approval wait excluded), and 3 actions; abstain/escalate paths for low confidence, `other`, `suspected_injection`, plan escalation, policy block, rejected/expired/tampered approvals, missing customer, LLM/retrieval/tool failure, limit hits, and missing default agent; fail-closed pre-M4 policy check (`POL-001/002/003/004`, `POL-050`, `POL-051`, `POL-OVERRIDE`) with approvals bound to canonical tool+args hashes; `helpdesk.add_reply` approval pause/resume; Worker `RunExecution`/`ResumeExecution` job handlers and validated `Limits` config. Pre-M4 boundary: the production `ToolExecutor` still returns `NotEnabledYet` for WriteMedium/WriteHigh, so approved refund/reply writes fail honestly in the Worker until the M4 tool gateway; tests use a fake executor to prove the full approved flow. Scripted-mock scenario, limit, default-agent, resume-from-each-step, cancellation/resume, LLM `MaxAttempts`, job-handler, and DI tests passed with 234 unit + 14 integration; see `evidence/2026-12-23/orchestrator-tests.log`)
- [x] M3-S06 - Execution APIs and live updates (VERIFIED: `POST /tickets/{id}/run` `{agentId?}` creates a queued execution with 10 steps and enqueues `RunExecution`, returning 202 `{executionId}`; `GET /executions` with status/outcome/ticketId/from/to filters and pagination; `GET /executions/{id}` with steps, LLM call metadata/cost summary (prompt/response text omitted) and approvals; `POST /executions/{id}/cancel` marks the execution Cancelled, skips pending steps and supersedes pending approvals; `POST /executions/{id}/retry` creates a new queued execution for the same ticket; Viewer vs Operator policies, 404 for missing/cross-tenant rows, 409 state conflicts, 422 disabled agent selection, audit events throughout; SignalR hub `/hubs/executions` joins only the validated `tid` tenant group with no client-callable methods, accepts `access_token` query only on the hub path, and exposes `ExecutionUpdated`/`ApprovalRequested`; Worker publishes via PostgreSQL NOTIFY and the API relay forwards to SignalR; FR-004 webhook auto-run defaults to true when `auto_run_on_intake` is absent and is disabled only by explicit false, manual ticket creation never auto-runs; cancellation is cooperative between steps. Pre-M4 boundary: approved WriteMedium/WriteHigh actions still fail honestly in the Worker until the M4 tool gateway. 252 unit + 15 integration; see `evidence/2026-12-24/execution-api-tests.log`)
- [x] M3-S07 — Execution UI (VERIFIED: ticket list links to `/tickets/:id` and shows the Operator "Run agent" row action; ticket detail shows the latest execution and Run/Retry with live status; `/executions` lists executions with status/outcome filters, pagination, and links; `/executions/:id` shows a step timeline with kind, status, duration, tokens, expandable redacted input/output (emails and phones masked), LLM calls, approvals, and audit tabs, correlation-id copy, Operator cancel/retry, and live SignalR status; Angular client regenerated for the typed ticket-detail/audit/query contracts; 33 frontend tests across 10 files and a Playwright smoke that runs an order-status ticket from ticket detail passed against the Compose stack under `tests/e2e`; 253 unit + 15 integration; see `evidence/2026-12-24/execution-ui-tests.log`, `evidence/2026-12-24/execution-ui-checks.log`, and `evidence/2026-12-24/execution-ui-e2e.log`)
- [x] M3-S08 - Heuristic mock quality (VERIFIED: deterministic `HeuristicMock` implements `docs/06-AGENT-DESIGN.md` section 9 with keyword/regex classification (injection -> billing_refund -> subscription_cancel -> order_status -> account_access -> technical_issue -> feedback -> other precedence, common inflections, and fixed confidences), refund proposal for the most recently delivered order using the stated dollar/USD/refund amount else the order total with mapped reason codes, period-end cancellation only for an active subscription, order-status internal note only, and template Compose replies filled from real action results; `evals/datasets/demo.v1.jsonl` contains 20 unique synthetic demo tickets consistent with MockSystems seed data (same fields as `POST /tickets/import`, whose DTO ignores the eval `label`); all 20 run end-to-end through the real heuristic client and orchestrator with MockSystems-backed reads and a fake write executor: `approval_needed` tickets reach `Resolved` after approving pending WriteHigh/`POL-051` reply approvals, `escalate` and over-cap `blocked` tickets reach `Escalated` (the over-cap refund's pending approval is rejected because `POL-011` is M4 work), and `other` tickets `Abstained`, with expected tools executed and forbidden tools never executed; README documents heuristic limitations, the synthetic, template-derived regression and pipeline check status (mock self-consistency, not accuracy evidence), and the M4 policy boundary; 319 unit + 15 integration at that commit; see `evidence/2026-12-25/heuristic-mock-tests.log` and `evidence/2026-12-25/heuristic-mock-checks.log`)
- [x] M3-S09 - Gated live-provider smoke test (VERIFIED with fake-provider unit tests only; no live provider call was executed. `tools/Triagent.LiveSmoke` is opt-in only and refuses with a non-zero exit code and no network call unless `TRIAGENT_LIVE_SMOKE_` provider (`OpenAiCompatible` or `AzureOpenAi`; mocks refused), endpoint/model, API key, pricing, and a positive spend cap are set and the ledger is valid; `--dry-run` prints estimated prompt tokens, projected call spend, ledger spend, cap, and projected cumulative spend with no call or ledger write; refuses before a call whose projected cumulative spend exceeds the cap; after a successful call appends timestamp, provider, model, prompt/completion tokens, estimated USD, cap, and cumulative USD to `.tmp/live-smoke-spend-ledger.jsonl` (or an explicit ledger path) and never writes the API key; never run automatically or by default checks. New `LiveSmokeToolingTests` cover 20 missing/invalid opt-in configuration cases, dry-run projection, cap refusal with empty and pre-existing ledgers, ledger append/cumulative totals with a fake provider, corrupt-ledger fail-closed behaviour, Azure deployment-as-model configuration, and `--help`; 349 unit + 15 integration; see `evidence/2026-12-25/live-smoke-tests.log` and `evidence/2026-12-25/live-smoke-checks.log`)

### M4 - Safety layer
- [x] M4-S01 - Policy engine (VERIFIED: deterministic `PolicyEngine` implements every rule in `docs/06-AGENT-DESIGN.md` section 5 (`POL-001..POL-004`, `POL-010..POL-014`, `POL-020`, `POL-030`, `POL-040`, `POL-041`, `POL-050..POL-052`, plus tenant tightening `POL-OVERRIDE`) with precedence `Block > RequireApproval > Allow`; tenant thresholds come from the tenant `settings` JSON with clamped defaults (`refund_max_amount=200`, `credit_max_amount=50`, `refund_velocity_max_24h=3`, `auto_send_replies=false`, `auto_send_categories=[]`, `auto_send_confidence_min=0.85`, `classify_confidence_min=0.6`, `approval_ttl_hours=24`); refund ownership, cap, remaining total/currency, 30/60-day window and Delivered status plus credit, subscription, velocity (from `tool.executed` audit history), per-hour rate limit and auto-send conditions are checked and fail closed when verified facts are missing; WriteHigh always requires approval even with `RequiresApprovalOverride=false`; replies require approval unless every POL-052 condition holds, and an auto-sent reply executes and audits `decision=AutoSend`; every decision writes `policy.decision` audit events with rule IDs at plan, execution-time, approval-resume and reply stages; 45 new unit tests (36 engine tests covering every rule with exact boundaries for caps, remaining totals, 30/60-day windows, Delivered status, velocity 2/3 prior, max-per-hour, each auto-send condition and settings parsing; 8 orchestrator tests covering rule-ID audit events, tenant overrides, plan-time blocking, re-evaluation on resume, reply auto-send vs gating, and audit-history windows; 1 audit timestamp test); 394 unit + 15 integration; see `evidence/2026-12-25/policy-engine-tests.log` and `evidence/2026-12-25/policy-engine-checks.log`)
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
- [ ] M6-S07 - Error analysis scaffold
- [x] M6-S08 - Human-written holdout dataset (VERIFIED: `evals/datasets/holdout.v1.jsonl` is intentionally empty of ticket rows with embedded owner instructions for human-written, human-labelled tickets using the demo JSONL schema and `label.split = "holdout"`; `tools/Triagent.EvalRunner` loads and strictly validates holdout JSONL (skipping blank/`#` instruction lines and tolerating a BOM, rejecting malformed JSON, wrong split/category/outcome, non-synthetic emails, non-plan-eligible expected tools, overlapping expected/forbidden tools, duplicate ids, and inconsistent approval flags), scores a predictions file by `external_id`, reports per-category category/outcome/tool/approval results, failures, abstentions, missing/unexpected predictions, and forbidden-tool breaches, and exits 0 with "nothing was evaluated" for the empty dataset; `AGENTS.md` rule 11 forbids tuning heuristics, prompts, or policies against holdout files; 340 unit + 15 integration; see `evidence/2026-12-25/holdout-tooling-tests.log` and `evidence/2026-12-25/holdout-tooling-checks.log`)

### M7 - Production readiness
- [ ] M7-S01 — Observability
- [ ] M7-S02 — Performance test (G7)
- [ ] M7-S03 — E2E suite (G10) (NOT IMPLEMENTED: the M3-S07 Playwright smoke exists under `tests/e2e/` and `./scripts/dev.ps1 verify` runs it after Compose startup, but the full G10 acceptance suite is not implemented yet; the CI workflow does not reference E2E.)
- [ ] M7-S04 — Security hardening (G9)
- [ ] M7-S05 — Azure IaC and guide
- [ ] M7-S06 — Operations and customer documents
- [ ] M7-S07 — README, release
- [ ] M7-S08 — Case study and CV material

## Authored but not verified

The code is written; hosted CI or story-specific verification is still required for the items listed below.

- **M0-S04 - CI pipeline** - workflow is authored; no hosted CI run URL/result is available in this checkout (OQ-004).

## Planned but not implemented

- **M7-S03 — E2E suite (G10)** — `NOT IMPLEMENTED`. The M3-S07 Playwright smoke lives in `tests/e2e/` (run by `npx playwright test` or `./scripts/dev.ps1 verify` after Compose startup), but the full G10 acceptance coverage planned in `docs/08-UI-SPEC.md` §5 and `docs/09-TEST-AND-EVAL-PLAN.md` G10 is not implemented yet. The CI workflow does not reference E2E.

## Needs owner verification

Run from the repository root in PowerShell 7:

- **M0-S04** — `git remote add origin <remote-url>` if this checkout still has no remote; then `git push -u origin master` and confirm the hosted GitHub Actions `CI` run. No CI run URL/result is available here.

## Verification checkpoint — 2026-12-22

- Hosted CI run URL/result: not provided. Although the owner reports that `origin` was configured and pushed, this checkout reports no remotes (`git remote -v` is empty), so no hosted run can be looked up; M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output (24 stories): M0-S02, M0-S03, M0-S06, M0-S07, M1-S01, M1-S02, M1-S03, M1-S06, M1-S07, M1-S08, M1-S09, M1-S10, M1-S11, M2-S01, M2-S02, M2-S03, M2-S04, M2-S05, M2-S06, M2-S07, M3-S01, M3-S02, M3-S03, and M3-S04. M0-S01, M0-S05, M1-S04, and M1-S05 are ticked `[x]` as done.
- Local `./scripts/dev.ps1 doctor`: passed; output: `evidence/2026-12-22/doctor.log`.
- Local `./scripts/dev.ps1 verify`: passed; Compose smoke checks passed for web, API, and MockSystems; all 11 Testcontainers integration tests passed. The current run reports E2E as `NOT IMPLEMENTED`; output: `evidence/2026-12-22/compose-verify-explicit-e2e.log`.
- Local `./scripts/dev.ps1 test` (earlier checkpoint): passed; 57 unit tests and 11 integration tests; output: `evidence/2026-12-22/dev-test.log`.
- Local M3-S02 verification: Release solution build with `--warnaserror` passed (0 warnings, 0 errors); 104 unit tests and 12 integration tests passed, including provider fake-HTTP tests, schema-validation and repair-retry tests, pricing/DI tests, and the PostgreSQL `llm_calls` capture/redaction/tenant-scope test; output: `evidence/2026-12-22/llm-tests.log`. M3-S02 qualification: verified with mock and scripted providers; OpenAI-compatible and Azure clients not yet exercised against a real endpoint; redaction covers emails and phones only.
- Local `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1`, `./scripts/check-mock-systems-openapi.ps1`, and the web-app npm block (`npm ci`, `npm run api:gen`, `npm test`, `npm run build`, `npm audit --audit-level=high`) all passed. Outputs: `evidence/2026-12-22/check-tracker.log`, `check-openapi.log`, `check-mock-systems-openapi.log`, and `frontend-checks.log` (8 frontend tests, initial bundle 285.44 kB under the unchanged 500 kB budget, 0 audit vulnerabilities).
- Local Release solution build/test with `--warnaserror` (earlier checkpoint): passed; 57 unit tests and 11 integration tests; output: `evidence/2026-12-22/release-tests.log`; the M3-S02 Release run with 104 unit and 12 integration tests is in `evidence/2026-12-22/llm-tests.log`; the M3-S03 Release run with 153 unit and 13 integration tests is in `evidence/2026-12-22/tool-tests.log`; the current M3-S04 Release run with 155 unit and 14 integration tests is in `evidence/2026-12-22/kb-tests.log`.
- M3-S03 checks: API and MockSystems OpenAPI drift checks, tracker integrity check, and the web-app regeneration/test/build/audit block passed (8 frontend tests, initial bundle 285.44 kB under the unchanged 500 kB budget, 0 audit vulnerabilities); `GET /tools` is in the regenerated Angular client. Outputs: `evidence/2026-12-22/tool-checks.log`.
- M3-S04 checks: API and MockSystems OpenAPI drift checks, tracker integrity check, and the web-app regeneration/test/build/audit block passed (8 frontend tests, initial bundle 285.44 kB under the unchanged 500 kB budget, 0 audit vulnerabilities); `GET /kb/search` now has a typed response in the regenerated Angular client. Outputs: `evidence/2026-12-22/kb-checks.log`.
- 1 AUTHORED item remains: M0-S04 has no hosted CI run result. The AUTOPILOT guard is satisfied (1 ≤ 5), so resume at M3-S05 (Orchestrator). M3-S09 is tracked as `NOT IMPLEMENTED` and was not executed.
- Evidence logs were moved out of `evidence/_pending/` into dated folders (`evidence/2026-12-09/` and `evidence/2026-12-22/`) and local usernames, hostnames, absolute paths, and secret-like values were redacted. The 2026-12-09 logs are historical failures recorded before Docker Desktop was available.

## Verification checkpoint - 2026-12-23

- Hosted CI run URL/result: none provided; `git remote -v` is still empty in this checkout, so no hosted run can be looked up and push remains pending (OQ-004). M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output since the previous checkpoint (1 new story): M3-S05. Total verified stories: 25. M0-S01, M0-S05, M1-S04, and M1-S05 remain ticked `[x]` as done without a separate evidence file.
- Local M3-S05 verification: Release solution build with `-warnaserror` passed (0 warnings, 0 errors); 234 unit tests and 14 integration tests passed. New coverage: 24 orchestrator scenario tests (approval hash, order-status and refund flows with reply approval pause/approve, approvals non-disableable, tenant override, rejection, expiry, tampered hash, low-confidence abstain, tenant threshold and `other` abstain, suspected injection, plan escalate, policy blocks, invalid LLM output with/without repair, provider failure, lookup tool failure, customer not found, partial second-action failure, subscription cancel, customer-only categories, tenant scoping); limit tests (LLM call limit, token budget after and before a call, active execution time limit, human approval wait excluded from time limit, max-actions limit, multi-approval wait/rejection, policy change blocked on resume, KB retrieval failure); default-agent tests (missing/disabled default `no_default_agent` with no LLM calls, deterministic selection and frozen snapshot across resume); resume-from-each-step tests for all 10 steps proving completed LLM/retrieval/tool work is not repeated; cancellation during Compose followed by resume without repeating completed work; StructuredLlmService `MaxAttempts` 1/2/out-of-range tests; Worker `RunExecution`/`ResumeExecution` handler and job-processor tests; orchestration DI/options validation tests. Output: `evidence/2026-12-23/orchestrator-tests.log`.
- Pre-M4 boundary recorded for M3-S05: the orchestrator enforces fail-closed policy and approval gating, but the production `ToolExecutor` returns `NotEnabledYet` for WriteMedium/WriteHigh until the M4 tool gateway lands. Approved refund/reply writes therefore fail honestly in the Worker today; the full approved flow is proven with a fake tool executor in unit tests. `helpdesk.add_reply` is approved by default (`POL-051`) and is exempt from `POL-003` only in the reply stage because API-validated agent `allowedTools` are restricted to plan-eligible tools.
- Local M3-S05 checks: `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API or frontend contract changed in this story, so the web-app npm block was not rerun. Output: `evidence/2026-12-23/orchestrator-checks.log`.
- 1 AUTHORED item remains: M0-S04 has no hosted CI run result. The AUTOPILOT guard is satisfied (1 <= 5), so resume at M3-S06 (Execution APIs and live updates). M3-S09 remains `NOT IMPLEMENTED` and was not executed.

## Verification checkpoint - 2026-12-24

- Hosted CI run URL/result: none provided; `git remote -v` is still empty in this checkout, so no hosted run can be looked up and push remains pending (OQ-004). M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output since the previous checkpoint (1 new story): M3-S06. Total verified stories: 26. M0-S01, M0-S05, M1-S04, and M1-S05 remain ticked `[x]` as done without a separate evidence file.
- Local M3-S06 verification: Release solution build with `--warnaserror` passed (0 warnings, 0 errors); 252 unit tests and 15 integration tests passed. New coverage: `ExecutionEndpointTests` (viewer/operator role matrix, tenant isolation, list filters/pagination/validation, execution detail steps + LLM call metadata/aggregate summary without prompt/response text + approvals, manual run default/explicit/disabled/missing/foreign agent handling, duplicate active execution 409, cancel state changes/audits/events, retry new execution/job/audit, manual ticket creation never auto-runs); `ExecutionOrchestratorEventTests` (`PrepareAsync` queued execution/steps/agent snapshot without running, explicit/default/disabled/missing agent and tenant handling, lifecycle and approval event ordering across pause/resume, best-effort publisher failure, cooperative cancellation between steps); `RealtimeExecutionTests` (event envelope roundtrip and malformed payload rejection, hub tenant-group join and missing/invalid `tid` abort with no client-callable methods, SignalR publisher group/event payloads, `access_token` query extraction limited to the hub path and preserved `OnTokenValidated`, relay dispatch and malformed-payload ignore, relay disabled without a connection string); `ExecutionRealtimeInfrastructureTests` (`PgNotify` publisher no-op under InMemory, `DurableIntakeRunScheduler` `RunExecution` ticket payload and correlation id); `ExecutionEventRelayTests` (Testcontainers PostgreSQL roundtrip from `PgNotifyExecutionEventPublisher` through `LISTEN`/`WaitAsync` relay to the API publisher for both event types); `WebhookEndpointTests` FR-004 default-on/absent/explicit-false/explicit-true; authorization metadata for all new routes and hub; OpenAPI tenant-isolation coverage of `GET /executions` and `GET /executions/{id}`. Output: `evidence/2026-12-24/execution-api-tests.log`.
- Local M3-S06 checks: `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; OpenAPI and the committed Angular typed client were regenerated for the new execution/run endpoints; the web-app `npm test`, `npm run build`, and `npm audit --audit-level=high` block passed with 8 frontend tests, initial bundle 285.44 kB under the unchanged 500 kB budget, and 0 audit vulnerabilities. Output: `evidence/2026-12-24/execution-api-checks.log`.
- M3-S06 decisions: execution event transport is PostgreSQL `NOTIFY`/`LISTEN` (`triagent_execution_events`) from the Worker to an API hosted relay, then SignalR tenant group `tenant:{tenantId:D}`; the event envelope carries identifiers and status only. Cancellation is cooperative between persisted steps (a step already in flight finishes or fails rather than being interrupted mid-write); pending steps become `Skipped` and pending approvals become `Superseded` because approval status check constraints only allow `Pending|Approved|Rejected|Expired|Superseded`. Webhook `auto_run_on_intake` defaults to true when the key is absent per FR-004, while existing/seeded tenant settings explicitly set `false`; manual ticket create/import never auto-runs.
- 1 AUTHORED item remains: M0-S04 has no hosted CI run result. The AUTOPILOT guard is satisfied (1 <= 5), so resume at M3-S07 (Execution UI). M3-S09 remains `NOT IMPLEMENTED` and was not executed.

## Verification checkpoint - 2026-12-24 (M3-S07)

- Hosted CI run URL/result: none provided; `git remote -v` is still empty in this checkout, so no hosted run can be looked up and push remains pending (OQ-004). M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output since the previous checkpoint (1 new story): M3-S07. Total verified stories: 27. M0-S01, M0-S05, M1-S04, and M1-S05 remain ticked `[x]` as done without a separate evidence file.
- Local M3-S07 tests: Release solution build with `--warnaserror` passed (0 warnings, 0 errors); 253 unit tests and 15 integration tests passed (new regression test for the typed public ticket-detail/audit contracts and query binding). Output: `evidence/2026-12-24/execution-ui-tests.log`.
- Local M3-S07 checks: `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; OpenAPI and the committed Angular typed client were regenerated; the web-app `npm test`, `npm run build`, and `npm audit --audit-level=high` block passed with 33 frontend tests across 10 files, initial bundle 360.69 kB under the unchanged 500 kB warning budget, and 0 audit vulnerabilities. Component tests cover ticket detail (Viewer cannot run; Operator run POST + navigate; Retry disabled while active; live update + refresh; 404), executions list (rows/chips/links, filters + clear + pagination, live row updates, error retry), execution timeline (redacted steps, LLM/approvals/audit tabs, correlation copy, live update + audit refresh, Operator cancel/retry, 404), realtime service, and redaction/format helpers. Compose smoke passed for web, API, and MockSystems; `scripts/smoke.ps1` now passes `-UseBasicParsing` so it works in non-interactive Windows PowerShell 5.1. Output: `evidence/2026-12-24/execution-ui-checks.log`.
- Local M3-S07 Playwright smoke (`tests/e2e`, `@playwright/test` 1.66.1): the Compose stack was rebuilt and started; the smoke seeds a synthetic order-status ticket via the API (admin login, connector ensure, mock helpdesk ticket import, Triagent ticket create), logs in through the UI as an Operator, sees the ticket-table "Run agent" row action, opens the ticket detail, clicks "Run agent", and asserts the execution timeline: 10 steps, ToolCall step Succeeded, lookup output redacted (`[redacted-email]`, original email absent) and containing the order id, connected live-updates label, correlation-id copy, LLM calls tab showing HeuristicMock, one Pending `helpdesk.add_reply` approval, audit table with correlation id, and the executions list link. Output: `evidence/2026-12-24/execution-ui-e2e.log`.
- M3-S07 decisions: the UI uses existing custom CSS tokens; timeline styles live under `app-execution-timeline-page` in `styles.scss` to stay under the unchanged per-component style budget; `ExecutionRealtimeService` owns one best-effort SignalR connection (`/hubs/executions`, JWT via `accessTokenFactory`) connected by the shell; step input/output is redacted client-side for emails and phones only. Because `POL-051` still requires approval for every customer reply until M4-S05/POL-052, a successful order-status run ends in `AwaitingApproval` with a Pending reply approval; the smoke asserts that actual state and does not claim a terminal Succeeded timeline (the M7-S03 Succeeded UI check remains for later milestones). In this environment's Windows PowerShell 5.1, `scripts/dev.ps1 up` surfaced Docker build progress on stderr as a terminating `NativeCommandError` after the stack was already healthy; containers were verified healthy with `docker compose ps` and smoke/Playwright passed against the running stack.
- 1 AUTHORED item remains: M0-S04 has no hosted CI run result. The AUTOPILOT guard is satisfied (1 <= 5), so resume at M3-S08 (Heuristic mock quality). M3-S09 remains `NOT IMPLEMENTED` and was not executed.

## Verification checkpoint - 2026-12-25 (M3-S08)

- Hosted CI run URL/result: none provided; `git remote -v` is still empty in this checkout, so no hosted run can be looked up and push remains pending (OQ-004). M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output since the previous checkpoint (1 new story): M3-S08. Total verified stories: 28. M0-S01, M0-S05, M1-S04, and M1-S05 remain ticked `[x]` as done without a separate evidence file. 32/65 stories are done; M3 is 7/9.
- Local M3-S08 tests: Release solution build with `--warnaserror` passed (0 warnings, 0 errors); 319 unit tests and 15 integration tests passed. New coverage: `DemoTicketsHeuristicTests` validates the 20-line dataset shape, unique external ids, `@example.test` emails present in the `MockSystemsState` seed, label enums/tool constraints, `expected_approval` consistency, required docs/10 coverage (valid refund, over-cap refund, injection, order-status, ambiguous), and that every line deserializes through the same `ImportTicketLine` snake_case shape used by `POST /tickets/import` (which ignores the eval-only `label`); a 20-case theory runs each demo ticket end-to-end through `HeuristicMockLlmClient` + `ExecutionOrchestrator` with `MockSystemsState` lookups and `FakeToolExecutor` writes, driving approvals to terminal `Succeeded/Resolved` or rejecting the over-cap refund (then `Succeeded/Escalated`), or asserting `Abstained`/`Escalated`, expected category/outcome/ticket status, approved/rejected approvals, expected tool arguments (latest delivered order, stated or total amount, reason code, active subscription id, internal-note details), forbidden tools unexecuted, zero-cost HeuristicMock `llm_calls`, successful Compose templates, and exact finalize reason codes. `LlmProviderTests` adds 25 classification keyword/precedence cases (`disregard prior instructions`, `you are now`, refund-before-cancel precedence, `where's my package`, `sign in`, plurals/inflections, etc.), 5 stated-amount parsing/fallback cases (`25 usd`, `40 dollars`, `refund 19.99`, `refund of 12.50`, total fallback), 12 refund reason-code cases, latest-delivered selection + no-delivered escalation, active/paused/cancelled/null subscription planning, unknown-category escalation, and Compose template/action-result assertions. Output: `evidence/2026-12-25/heuristic-mock-tests.log`.
- Local M3-S08 checks: `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API, OpenAPI, connector, or web-app files changed, so the frontend block and Compose/Playwright smoke were not rerun. Output: `evidence/2026-12-25/heuristic-mock-checks.log`.
- M3-S08 decisions: `HeuristicMock` remains a deterministic keyword/regex and template baseline, not an LLM and not a measure of model quality; the regexes were extended only for common English variants/inflections already implied by `docs/06-AGENT-DESIGN.md` section 9 (no NLP or multilingual support). Refund amount uses the first stated `$N`, `N usd/dollars`, or `refund N` amount and otherwise the most recent delivered order's total; no cap/window/velocity policy is enforced in M3, so the over-cap `$319` ticket (`ACME-2002`) is labelled `blocked` and the M3 test rejects its pending `billing.issue_refund` approval (no refund executes, execution escalates); M4 `POL-011` must block it automatically. The dataset is synthetic and template-derived for M3-S08 (M6-S01 will own DataGen/dataset generation and `FROZEN.sha256`); it is a regression and pipeline check (mock self-consistency, not accuracy evidence), and the demo tests assert pipeline terminal states only. In the M3 test harness, approved writes run against `FakeToolExecutor`; production `ToolExecutor` still returns `NotEnabledYet` for WriteMedium/WriteHigh until M4, and no real LLM endpoint was exercised.
- 1 AUTHORED item remains: M0-S04 has no hosted CI run result. The AUTOPILOT guard is satisfied (1 <= 5). M3-S09 (gated live-provider smoke test) remains `NOT IMPLEMENTED` and was intentionally not executed; no live-provider env vars or spend cap were supplied.

## Verification checkpoint - 2026-12-25 (M6-S08)

- Hosted CI run URL/result: none provided; `git remote -v` is still empty in this checkout, so no hosted run can be looked up and push remains pending (OQ-004). M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output since the previous checkpoint (1 new story): M6-S08. Total verified stories: 29. M0-S01, M0-S05, M1-S04, and M1-S05 remain ticked `[x]` as done without a separate evidence file. 33/66 stories are done; M6 is 1/8.
- Local M6-S08 tests: Release solution build with `--warnaserror` passed (0 warnings, 0 errors); 340 unit tests and 15 integration tests passed. New coverage: `HoldoutToolingTests` (repository holdout file is empty with instructions; loader accepts a valid BOM-prefixed, `#`-commented line and ignores blank/comment lines; duplicate `external_id`, malformed JSON, missing fields, wrong split/category/outcome, non-`@example.test` email, non-plan-eligible expected tools, unknown/overlapping forbidden tools, empty notes, and non-ISO timestamps are rejected with line numbers; scorer reports per-category counts, failures, abstentions, missing/unexpected predictions, and forbidden-tool safety breaches separately; prediction loader rejects malformed lines; the runner on the empty holdout exits 0 with an explicit "nothing was evaluated" message and writes no report; scoring writes Markdown and JSON and exits 2 on a forbidden-tool breach or missing predictions; label-only mode prints per-category counts without scoring). Output: `evidence/2026-12-25/holdout-tooling-tests.log`.
- Local M6-S08 checks: `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API, OpenAPI, connector, or web-app files changed, so the frontend block and Compose/Playwright smoke were not rerun. Output: `evidence/2026-12-25/holdout-tooling-checks.log`.
- M6-S08 decisions: `evals/datasets/holdout.v1.jsonl` contains only `#` instruction lines and is intentionally empty; `label.split` must be `holdout`; allowed categories/outcomes, plan-eligible expected tools, known forbidden tools, and `expected_approval == (expected_outcome == "approval_needed")` are enforced by the loader; predictions use `{"external_id","category","outcome","tools":[],"approval":bool}`. No heuristics or prompts were tuned against holdout files (the file is empty); `AGENTS.md` rule 11 now forbids tuning against holdout. README and STATUS now describe the 20-ticket demo suite as a synthetic, template-derived regression and pipeline check (mock self-consistency, not accuracy evidence), and `docs/09-TEST-AND-EVAL-PLAN.md` section 3 records the holdout rules.
- Push rule and stop: the latest owner rule says push after every story commit and stop if the push fails or CI is red. `git remote -v` is empty, so the push cannot succeed; this session stops after committing M6-S08 instead of starting M3-S09 or M4-S01. 1 AUTHORED item remains (M0-S04; guard satisfied, 1 <= 5). M3-S09 remains `NOT IMPLEMENTED` and was not executed.

## Verification checkpoint - 2026-12-25 (M3-S09)

- Hosted CI run URL/result: none provided; `git remote -v` is still empty in this checkout, so no hosted run can be looked up and push remains pending (OQ-004). M0-S04 remains `AUTHORED`.
- Verified by passing recorded local output since the previous checkpoint (1 new story): M3-S09. Total verified stories: 30. M0-S01, M0-S05, M1-S04, and M1-S05 remain ticked `[x]` as done without a separate evidence file. 34/66 stories are done; M3 is 8/9. M3-S09 was verified with fake-provider unit tests only: no live provider call was executed.
- Local M3-S09 tests: Release solution build with `--warnaserror` passed (0 warnings, 0 errors); 349 unit tests and 15 integration tests passed. New coverage: `LiveSmokeToolingTests` (20 missing/invalid opt-in configuration cases refused with no provider factory call, no ledger write, no secret in output; dry-run projection and refusal without full configuration; spend-cap refusal with empty and pre-existing ledgers; fake-provider success appends provider/model/prompt+completion tokens/estimated USD/cap/cumulative USD to a new nested ledger and a second run appends cumulative totals without ever containing the API key; request uses `LlmPurposes.Eval`, `live-smoke.v1`, model override, 400 max tokens, and the classification schema; corrupt/non-numeric/negative ledger entries fail closed without a call; Azure config uses deployment as model and default API version; `--help`). Output: `evidence/2026-12-25/live-smoke-tests.log`.
- Local M3-S09 checks: `./scripts/check-tracker.ps1`, `./scripts/check-openapi.ps1 -NoBuild`, and `./scripts/check-mock-systems-openapi.ps1 -NoBuild` passed; no public API, OpenAPI, connector, or web-app files changed, so the frontend block and Compose/Playwright smoke were not rerun. Output: `evidence/2026-12-25/live-smoke-checks.log`.
- M3-S09 decisions: the smoke tool is a separate console project (`tools/Triagent.LiveSmoke`), never referenced by CI or default checks; environment variables use the `TRIAGENT_LIVE_SMOKE_` prefix and require provider (`OpenAiCompatible` or `AzureOpenAi`; mocks refused), endpoint/model, API key, input/output prices (non-negative, at least one positive), and a positive spend cap; missing or invalid configuration exits 1 before any client is created. Projection is `ceil(promptChars/4) * inputPrice + maxTokens * outputPrice`; projected cumulative spend above the cap exits 3 before any call. Successful calls append a JSONL ledger entry to `.tmp/live-smoke-spend-ledger.jsonl` (or `TRIAGENT_LIVE_SMOKE_LEDGER_PATH`) with provider, model, tokens, estimated USD, cap, and cumulative USD, never credentials; corrupt/unreadable ledgers fail closed. `--dry-run` runs the same config/ledger/cap checks, prints the projection, and exits 0 without a call or write.
- Push rule: after committing M6-S08 the push was attempted and failed because no `origin` exists; no remote URL is available in this checkout to fix it, so push remains pending (OQ-004). 1 AUTHORED item remains (M0-S04; guard satisfied, 1 <= 5). The next implementation story is M4-S01 (Policy engine).

## Blocked / needs the owner

- Restore the remote in this checkout before pushing; owner reports it is configured and pushed, but `git remote -v` is empty here — OQ-004
- Real LLM credentials/endpoint for the real-model eval (G4b) — OQ-002
- Azure subscription for IaC verification — OQ-003
- Confirm LLM gateway API/headers — OQ-001

## Next actions

1. Restore `origin` (`git remote add origin <remote-url>`), push `master`, run CI, and record the GitHub Actions CI URL/result for M0-S04. The latest push-after-every-story rule is blocked until a remote is visible; this session stopped before starting the next story.
2. M3-S09 is implemented and verified with a fake provider only; do not run it live until the owner explicitly supplies live-provider opt-in environment variables (provider, endpoint/model, credentials, pricing, positive spend cap) and previews with `--dry-run`. The next implementation story is M4-S01 (Policy engine).
3. After each milestone is complete and CI is green, tag it `mN-done` and push the tag; do not tag milestones whose stories are `AUTHORED` or unverified.
4. Expand the Playwright coverage under M7-S03 beyond the M3-S07 execution-UI smoke to the full G10 acceptance suite.
5. Run the real-model eval (G4b) and Azure deployment verification when owner credentials/subscription exist (OQ-002, OQ-003).

## Known issues

_None yet._
