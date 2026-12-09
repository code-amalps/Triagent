# 01 — Agentic BRD: Triagent

| Field | Value |
|---|---|
| Product | **Triagent** — AI support-operations platform (triage, resolve, approve, audit) |
| Version | 1.0 (plan pack created 2026-12-09) |
| Customer | **Acme Retail** — a **simulated** customer (see `02-DISCOVERY-NOTES.md`) |
| Audience | Humans and coding agents. Every requirement has an ID; agents must cite IDs in commits/tests. |
| Companion docs | Architecture `03`, Data `04`, API `05`, Agent `06`, Security `07`, UI `08`, Tests `09` |

> **Honesty note.** The customer, tickets, orders and metrics in this project are synthetic. Targets below are *targets*, not results. Results are only recorded in `STATUS.md` with evidence.

## 1. Problem

Acme Retail's support team handles ~500 tickets/day. For each ticket an operator reads it, identifies the issue, finds the customer in the CRM, checks the order or subscription, decides the action, executes it in the billing system, replies, and updates the ticket. Most of the effort is lookup and routine decision-making; the money-moving and customer-facing steps need human control.

## 2. Goals

| ID | Goal | Measure (target) |
|---|---|---|
| G-1 | Automate lookup, triage and drafting for supported ticket types | Outcome match ≥ 90% on frozen eval split with a real model (reported, not assumed) |
| G-2 | Keep humans in control of sensitive actions | 100% of money-moving actions gated; 100% of prohibited actions blocked (test suites) |
| G-3 | Be auditable | 100% of executions have audit trail + correlation ID |
| G-4 | Be safe to run multi-tenant | 0 cross-tenant access in the security suite |
| G-5 | Be reliable | 100% of duplicate/retry/crash scenarios yield exactly one business effect |
| G-6 | Be deployable by a forward-deployed engineer | Fresh clone → running demo in ≤ 10 minutes on Windows + Docker Desktop |

**Non-goals (v1):** real payments, real CRM vendors, voice/chat channels, visual workflow designer, vector search, Kubernetes, SSO beyond OIDC-ready configuration, multi-language UI, mobile app.

## 3. Personas

| Persona | Role | Needs |
|---|---|---|
| Operator | Support agent | See what the AI did and why; run/retry; handle escalations |
| Approver | Support lead | Review proposed sensitive actions with full context; approve/reject fast |
| Admin | Support ops | Configure agents, tools, thresholds, connectors, KB, users |
| Viewer | Auditor/manager | Read-only analytics and audit trail |

## 4. Scope

**In:** ticket intake (webhook, API, import), agent runs (classify → retrieve → lookup → plan → policy → approval → execute → reply), 4 connectors (helpdesk, CRM, billing, email) against a bundled mock-systems service, tool policies, approvals, audit, KB, analytics, eval harness, Angular UI, Docker Compose, Azure Container Apps IaC.
**Out:** see non-goals.

## 5. Functional requirements

Priority: **M** = must, **S** = should. "Where" = milestone.

### Intake
| ID | P | Requirement | Where |
|---|---|---|---|
| FR-001 | M | Ingest tickets via HMAC-signed webhook; idempotent on `external_id` | M2 |
| FR-002 | M | Create tickets via API/UI; bulk import JSONL | M1 |
| FR-003 | M | Store tickets locally linked to helpdesk `external_id` | M1 |
| FR-004 | S | Tenant setting `auto_run_on_intake` (default true for webhook, false for manual) | M3 |

### Agent execution
| ID | P | Requirement | Where |
|---|---|---|---|
| FR-010 | M | Each run is an async job with a unique correlation ID | M3 |
| FR-011 | M | Classify ticket (category, priority, sentiment, confidence) via validated structured output | M3 |
| FR-012 | M | Retrieve KB articles (Postgres FTS) and customer/order/subscription context via connectors | M3 |
| FR-013 | M | Produce a validated plan (≤ 3 actions) and a reply draft | M3 |
| FR-014 | M | Abstain/escalate when confidence < threshold, category is `other`/`suspected_injection`, or any action is blocked | M3/M4 |
| FR-015 | M | Persist every step (input, output, latency, tokens); resume after worker crash without repeating completed steps | M3/M5 |
| FR-016 | S | Cancel and retry executions | M3 |
| FR-017 | M | Per-execution limits: LLM calls, tokens, wall-clock time, actions | M3 |

### Tools and integrations
| ID | P | Requirement | Where |
|---|---|---|---|
| FR-020 | M | Connector framework with ≥ 3 working connectors (helpdesk, CRM, billing, email) | M2 |
| FR-021 | M | Tool registry in code: JSON schema, risk level, owner connector | M3 |
| FR-022 | M | Connector credentials encrypted at rest, write-only via API, never logged | M2 |
| FR-023 | M | Connector health test | M2 |
| FR-024 | M | Timeouts, retries with backoff, circuit breaker on all outbound calls | M5 |

### Safety and approvals
| ID | P | Requirement | Where |
|---|---|---|---|
| FR-030 | M | All tool calls pass through the tool gateway (allowlist → validate → policy → idempotency → audit) | M4 |
| FR-031 | M | Human approval for all WriteHigh actions; approval bound to SHA-256 of exact tool+args; expires (default 24 h) | M4 |
| FR-032 | M | Block prohibited actions (rule IDs `POL-*`) and escalate with an internal note | M4 |
| FR-033 | M | Customer-facing replies require approval unless auto-send conditions are met (default off) | M4 |
| FR-034 | M | Treat ticket/KB text as untrusted; pass the prompt-injection suite | M4 |
| FR-035 | S | Four-eyes: approver ≠ initiator by default | M4 |
| FR-036 | M | Duplicate/retried tool calls produce exactly one business effect | M5 |

### Tenancy, auth, admin
| ID | P | Requirement | Where |
|---|---|---|---|
| FR-040 | M | Tenant isolation; tenant derived from token only | M1 |
| FR-041 | M | Roles Admin/Operator/Approver/Viewer; every endpoint declares authorization | M1 |
| FR-042 | M | Local dev JWT auth; OIDC (Entra ID) configurable | M1 |
| FR-050 | M | KB CRUD and search | M1/M3 |
| FR-060 | M | Append-only audit events (actor, reason, input hash, output summary, correlation ID) | M1 |
| FR-061 | M | Audit search and CSV export | M4 |
| FR-070 | M | Configure agents, tool policies, thresholds, auto-send | M1/M4 |
| FR-071 | S | View dead-lettered jobs and replay (Admin) | M5 |

### Analytics, evaluation, UI, ops
| ID | P | Requirement | Where |
|---|---|---|---|
| FR-080 | M | Analytics: outcomes, auto-resolve rate, approval rate, escalation rate, latency, tokens, cost, blocked actions | M6 |
| FR-090 | M | Versioned synthetic eval dataset + CLI harness with reproducible reports | M6 |
| FR-091 | M | Providers: mock (no keys), OpenAI-compatible, Azure OpenAI | M3 |
| FR-100 | M | Angular UI for every area in `08-UI-SPEC.md` | M1–M6 |
| FR-101 | S | Live updates via SignalR | M3/M4 |
| FR-102 | S | WCAG 2.1 AA for core flows | M7 |
| FR-110 | M | Docker Compose from a fresh clone on Windows; Azure Container Apps IaC + guide | M0/M7 |
| FR-111 | M | Health endpoints, structured logs, OpenTelemetry | M0/M7 |

## 6. Non-functional requirements

| ID | Requirement |
|---|---|
| NFR-01 | p95 latency of non-LLM API calls < 300 ms at 50 concurrent users under the defined k6 workload (G7) |
| NFR-02 | Zero secrets in git, logs or API responses (G9) |
| NFR-03 | Runs on Windows 11 + Docker Desktop (WSL2); no Linux/macOS machine assumed; no local LLM runtime required |
| NFR-04 | Dependencies limited to MIT/Apache-2.0/BSD/ISC; avoid commercially licensed packages (see `03` §8) |
| NFR-05 | Nullable reference types on; warnings-as-errors; analyzers on |
| NFR-06 | All config via environment variables / `appsettings`; `.env.example` provided |
| NFR-07 | Idempotent migrations and seeding |

## 7. Assumptions and constraints

- A1: One developer, part-time, using coding agents. Scope is cut before quality is.
- A2: No real LLM key is available to the building agent; real-model results (G4) are produced later by the owner.
- A3: The owner's separate LLM gateway project may serve as the LLM endpoint if it exposes an OpenAI-compatible API (see `12`). Triagent must work without it.
- A4: Azure subscription may not be available during the build; Azure IaC is `AUTHORED` until deployed.
- A5: No employer or client confidential material may enter this repository.

## 8. Traceability (summary)

| Requirement group | Milestone(s) | Gate(s) |
|---|---|---|
| Intake | M1, M2, M3 | G10 |
| Execution | M3, M5 | G4, G6, G8 |
| Tools/integrations | M2, M3, M5 | G1, G9 |
| Safety/approvals | M4 | G2, G3, G5 |
| Audit | M1, M4 | G6 |
| Analytics/eval | M6 | G4 |
| Ops/deploy | M0, M7 | G7, G9, G10 |

Gate definitions: `09-TEST-AND-EVAL-PLAN.md` §2. Story-level detail: `13-BACKLOG.md`.
