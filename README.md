# Triagent

**An AI support-operations platform that triages tickets, proposes actions, and keeps humans in control of anything sensitive — with a full audit trail.**

ASP.NET Core · Angular · PostgreSQL · structured-output LLM agents · tool-level safety policy · human approvals · idempotent, resumable execution

> **Project status:** implementation is in progress. Local Compose and integration verification passed on 2026-12-22; hosted CI has no recorded run. See [`STATUS.md`](STATUS.md) for the live checklist. Do not treat an `AUTHORED` item as verified functionality.

## Verification status

As of 2026-12-24, **30/65 stories are done** and **26 are `VERIFIED`** by passing recorded local output: M0-S02, M0-S03, M0-S06, M0-S07, M1-S01, M1-S02, M1-S03, M1-S06, M1-S07, M1-S08, M1-S09, M1-S10, M1-S11, M2-S01, M2-S02, M2-S03, M2-S04, M2-S05, M2-S06, M2-S07, M3-S01, M3-S02, M3-S03, M3-S04, M3-S05, and M3-S06. M0-S01, M0-S05, M1-S04, and M1-S05 are ticked `[x]` as done. M3-S02 qualification: verified with mock and scripted providers; OpenAI-compatible and Azure clients not yet exercised against a real endpoint; redaction covers emails and phones only. **1 story remains `AUTHORED`:** M0-S04 has no hosted CI run result. M3-S09 (gated live-provider smoke test) is tracked as `NOT IMPLEMENTED` and was not executed; it must require explicit opt-in environment variables and a positive spend cap, refuse otherwise, and record spend in a local ledger. **0/10 release gates are verified.**

The doctor check and Compose smoke checks passed for web, API, and MockSystems. The latest Release solution build/test with warnings as errors passed 252 unit tests and 15 Testcontainers integration tests, including the M3-S02 provider, structured-output validation/repair, pricing, and PostgreSQL `llm_calls` capture/redaction/tenant-scope tests, the M3-S03 tool registry, executor, `/tools` endpoint, and PostgreSQL KB-search tests, the M3-S04 seeded-KB relevance, top-k, tenant-scope, and `/kb/search` endpoint tests, the M3-S05 orchestrator scenario, limit, default-agent snapshot, resume-from-each-step, cancellation/resume, LLM `MaxAttempts`, Worker job-handler, and DI validation tests, and the M3-S06 execution API role/filter/detail/run/cancel/retry tests, orchestrator prepare/event/cooperative-cancellation tests, SignalR hub/publisher/JWT-query/relay tests, durable intake scheduler tests, Webhook FR-004 auto-run tests, and PostgreSQL NOTIFY relay roundtrip test ([`evidence/2026-12-24/execution-api-tests.log`](evidence/2026-12-24/execution-api-tests.log); the prior M3-S05 run is in [`evidence/2026-12-23/orchestrator-tests.log`](evidence/2026-12-23/orchestrator-tests.log), the prior M3-S04 run is in [`evidence/2026-12-22/kb-tests.log`](evidence/2026-12-22/kb-tests.log), the prior M3-S03 run is in [`evidence/2026-12-22/tool-tests.log`](evidence/2026-12-22/tool-tests.log) and the prior M3-S02 run is in [`evidence/2026-12-22/llm-tests.log`](evidence/2026-12-22/llm-tests.log)); earlier checkpoint runs recorded `dev.ps1 verify` (Compose smoke + 11 integration tests) and `dev.ps1 test` (57 unit + 11 integration) under `evidence/2026-12-22/`. Tracker check, API OpenAPI drift check, MockSystems OpenAPI drift check, and the web-app npm block (`npm run api:gen`, `npm test`, `npm run build`, `npm audit --audit-level=high`; `npm ci` was verified earlier on the same lockfile) passed after regenerating the typed client for `GET /tools` and the typed `GET /kb/search` response, with 8 frontend tests, an initial production bundle of 285.44 kB under the unchanged 500 kB warning budget, and 0 audit vulnerabilities; current check outputs are in [`evidence/2026-12-22/kb-checks.log`](evidence/2026-12-22/kb-checks.log) (the prior M3-S03 outputs are in [`evidence/2026-12-22/tool-checks.log`](evidence/2026-12-22/tool-checks.log)). For M3-S05, the tracker check and both OpenAPI drift checks passed; no public API or frontend contract changed, so the web-app npm block was not rerun ([`evidence/2026-12-23/orchestrator-checks.log`](evidence/2026-12-23/orchestrator-checks.log)). For M3-S06, the tracker check and both OpenAPI drift checks passed; OpenAPI and the committed Angular typed client were regenerated for `POST /tickets/{id}/run`, `GET /executions`, `GET /executions/{id}`, `POST /executions/{id}/cancel`, and `POST /executions/{id}/retry`, and the web-app block (`npm run api:gen`, `npm test`, `npm run build`, `npm audit --audit-level=high`) passed with 8 frontend tests, an initial production bundle of 285.44 kB under the unchanged 500 kB warning budget, and 0 audit vulnerabilities ([`evidence/2026-12-24/execution-api-checks.log`](evidence/2026-12-24/execution-api-checks.log)). E2E is `NOT IMPLEMENTED`: M7-S03 and the UI/G10 plans require Playwright coverage, but no `tests/e2e/package.json` exists; CI does not reference E2E, and `dev.ps1 verify` reports this explicitly. Evidence logs are under dated folders: [`evidence/2026-12-22/doctor.log`](evidence/2026-12-22/doctor.log), [`evidence/2026-12-22/compose-verify-explicit-e2e.log`](evidence/2026-12-22/compose-verify-explicit-e2e.log), [`evidence/2026-12-22/integration-tests.log`](evidence/2026-12-22/integration-tests.log), [`evidence/2026-12-22/dev-test.log`](evidence/2026-12-22/dev-test.log), [`evidence/2026-12-22/release-tests.log`](evidence/2026-12-22/release-tests.log), [`evidence/2026-12-22/llm-tests.log`](evidence/2026-12-22/llm-tests.log), [`evidence/2026-12-22/tool-tests.log`](evidence/2026-12-22/tool-tests.log), [`evidence/2026-12-22/tool-checks.log`](evidence/2026-12-22/tool-checks.log), [`evidence/2026-12-22/kb-tests.log`](evidence/2026-12-22/kb-tests.log), [`evidence/2026-12-22/kb-checks.log`](evidence/2026-12-22/kb-checks.log), [`evidence/2026-12-22/check-tracker.log`](evidence/2026-12-22/check-tracker.log), [`evidence/2026-12-22/check-openapi.log`](evidence/2026-12-22/check-openapi.log), [`evidence/2026-12-22/check-mock-systems-openapi.log`](evidence/2026-12-22/check-mock-systems-openapi.log), and [`evidence/2026-12-22/frontend-checks.log`](evidence/2026-12-22/frontend-checks.log). They were moved out of `evidence/_pending/` and redacted for local usernames, hostnames, absolute paths, and secret-like values. The [`evidence/2026-12-09/`](evidence/2026-12-09/) logs are historical failures recorded before Docker Desktop was available. No hosted CI run URL/result is recorded because this checkout has no visible Git remote; push is pending (OQ-004).

## What it does (target)

A support team receives hundreds of tickets a day. For each one, Triagent:

1. **Classifies** the ticket and retrieves relevant knowledge-base articles.
2. **Looks up** the customer, orders and subscription in connected systems.
3. **Proposes** a bounded action plan (e.g., a refund) and drafts a reply.
4. **Checks policy** for every proposed action (ownership, caps, windows, velocity).
5. **Waits for human approval** for money-moving actions and, by default, customer-facing replies.
6. **Executes** approved actions exactly once (idempotent, crash-resumable).
7. **Audits** every step with a correlation ID.

The LLM *proposes*; deterministic code *disposes* ([ADR-0003](docs/adr/ADR-0003-bounded-plan-agent.md)).

## Honest scope notes

- The customer ("Acme Retail"), tickets, orders and metrics are **synthetic/simulated**.
- The built-in default model provider is a deterministic **mock** so the app runs with no keys. Mock results demonstrate pipeline and guardrail behaviour, **not model quality**. Real-model evaluation is run separately and reported with model, date and cost.
- Azure deployment files are `AUTHORED` until verified on a real subscription.
- The M3 orchestrator enforces fail-closed policy checks and approval gating, but the production tool executor still returns `NotEnabledYet` for WriteMedium/WriteHigh until the M4 tool gateway lands; the full approved refund/reply flow is proven with a fake executor in unit tests.
- Execution cancellation is cooperative between persisted steps: a step already in flight finishes or fails rather than being interrupted mid-write. Live execution and approval notifications are best-effort (PostgreSQL `NOTIFY` from the Worker to an API relay and SignalR tenant groups); persisted execution rows remain the source of truth.
- Known limitations are listed in [`docs/07-SECURITY-THREAT-MODEL.md`](docs/07-SECURITY-THREAT-MODEL.md) §6.

## Quickstart (Windows 11 + Docker Desktop) — **UNVERIFIED**

```powershell
git clone <this repo> ; cd triagent
Copy-Item .env.example .env
./scripts/dev.ps1 doctor
./scripts/dev.ps1 up
./scripts/dev.ps1 verify
# Web http://localhost:8080  ·  API docs http://localhost:5080/scalar (Development)
```

The Angular shell includes the dashboard, ticket list, knowledge base, agents, and users views. Data-backed views require the API and PostgreSQL services. The seeded demo login is available only in Development mode. Run `./scripts/dev.ps1 verify` after startup to record Docker-dependent checks under `evidence/<UTC-date>/` with local usernames, hostnames, absolute paths, and secret-like values redacted.

For frontend development without the web container, start the Compose API, then run `npm ci` and `npm start` from `web-app/`. The development server proxies `/api` to `http://localhost:5080`.

Demo logins (demo mode only): `operator@acme-retail.test`, `approver@acme-retail.test`, `admin@acme-retail.test`, `viewer@acme-retail.test` — password `Demo!12345` (**demo only**).

## Documentation

| Doc | Purpose |
|---|---|
| [`STATUS.md`](STATUS.md) | What is done / verified / next — single source of truth |
| [`PROGRESS_LOG.md`](PROGRESS_LOG.md) | Append-only session log |
| [`docs/00-MASTER_BUILD_PROMPT.md`](docs/00-MASTER_BUILD_PROMPT.md) | Instructions for the coding agent building this repo |
| [`docs/01-AGENTIC-BRD.md`](docs/01-AGENTIC-BRD.md) | Requirements (IDs, priorities, traceability) |
| [`docs/02-DISCOVERY-NOTES.md`](docs/02-DISCOVERY-NOTES.md) | Simulated customer discovery |
| [`docs/03-ARCHITECTURE.md`](docs/03-ARCHITECTURE.md) | Architecture, flows, stack |
| [`docs/04-DATA-MODEL.md`](docs/04-DATA-MODEL.md) | Tables and invariants |
| [`docs/05-API-CONTRACT.md`](docs/05-API-CONTRACT.md) | REST/SignalR surface |
| [`docs/06-AGENT-DESIGN.md`](docs/06-AGENT-DESIGN.md) | Pipeline, tools, policy rules, approvals |
| [`docs/07-SECURITY-THREAT-MODEL.md`](docs/07-SECURITY-THREAT-MODEL.md) | Threats, controls, tests |
| [`docs/08-UI-SPEC.md`](docs/08-UI-SPEC.md) | Angular screens and rules |
| [`docs/09-TEST-AND-EVAL-PLAN.md`](docs/09-TEST-AND-EVAL-PLAN.md) | Test layers, release gates G1–G10, eval method |
| [`docs/10-DEMO-DATA-SPEC.md`](docs/10-DEMO-DATA-SPEC.md) | Seed and eval data |
| [`docs/11-DEPLOYMENT-AND-RUNBOOK.md`](docs/11-DEPLOYMENT-AND-RUNBOOK.md) | Local, Azure, CI, observability, runbook |
| [`docs/12-LLM-GATEWAY-INTEGRATION.md`](docs/12-LLM-GATEWAY-INTEGRATION.md) | Using an external OpenAI-compatible gateway |
| [`docs/13-BACKLOG.md`](docs/13-BACKLOG.md) | Milestones M0–M7 and stories |
| [`docs/14-PILOT-AND-CASE-STUDY.md`](docs/14-PILOT-AND-CASE-STUDY.md) | Pilot plan, case-study outline, CV rules |
| [`docs/15-EVIDENCE-CHECKLIST.md`](docs/15-EVIDENCE-CHECKLIST.md) | Engagement evidence map |
| [`docs/MILESTONE_PROMPTS.md`](docs/MILESTONE_PROMPTS.md) | Resume, per-milestone and recovery prompts |
| [`docs/adr/`](docs/adr/README.md) | Architecture decision records |
| [`OPEN_QUESTIONS.md`](OPEN_QUESTIONS.md) · [`RISKS.md`](RISKS.md) | Open items and risks |

## Milestones

| M0 Foundations | M1 Core platform | M2 Integration hub | M3 Agent execution | M4 Safety layer | M5 Reliability | M6 Evaluation & analytics | M7 Production readiness |
|---|---|---|---|---|---|---|---|
| IN-PROGRESS | IN-PROGRESS | IN-PROGRESS | IN-PROGRESS | TODO | TODO | TODO | TODO |

## License

MIT (see ADR-0012; `LICENSE` is added in M0-S01).
