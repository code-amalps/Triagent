# 08 — UI Specification (Angular)

## 1. Technical rules

- Latest stable Angular at build time (verify with `ng version`); **standalone components, signals, new control flow** (`@if/@for`), lazy-loaded feature routes.
- Angular Material + CDK; theme tokens in one file; **dark theme default**, light available, preference persisted.
- Typed API client generated from `docs/openapi/triagent.v1.json` with `ng-openapi-gen` (`npm run api:gen`); never hand-write DTOs.
- Feature-based structure: `core/` (auth, interceptors, guards, layout), `shared/` (components, pipes), `features/<area>/` (routes, pages, stores).
- HTTP interceptors: auth header, correlation id, error → ProblemDetails toast. Route guards: `authGuard`, `roleGuard(minRole)`.
- State: signal-based feature stores; no global state library.
- Live updates: `@microsoft/signalr` service updates stores on `ExecutionUpdated` / `ApprovalRequested`.
- Large lists: server-side pagination; infinite scroll or paginator; virtual scroll where lists exceed 500 rows.
- Accessibility (target WCAG 2.1 AA for core flows): keyboard operable, visible focus, labelled controls, ≥ 4.5:1 contrast, `aria-live` for toasts and status changes.
- Never display secrets; connector credential fields are write-only (show "set" / "not set").
- Unit tests with the Angular default runner for stores/services/guards; Playwright E2E for flows.

## 2. Shell

Left nav (role-aware), top bar (tenant name, user menu, theme toggle, pending-approvals badge). Breadcrumbs. Global toast + error boundary. Empty states with next-step hints.

## 3. Routes and screens

| Route | Min role | Content |
|---|---|---|
| `/login` | anon | email, password, tenant slug; demo-credentials hint only when backend says demo mode |
| `/dashboard` | V | KPI cards (outcomes, auto-resolve rate, pending approvals, blocked actions, avg latency, cost), recent executions, approvals waiting |
| `/tickets` | V | table with filters (status, category, search, dates); import button (Admin); "Run agent" row action (Operator) |
| `/tickets/:id` | V | ticket, customer context, latest execution summary, run/retry |
| `/executions` | V | table + filters (status, outcome) |
| `/executions/:id` | V | **timeline** of steps (kind, status, duration, tokens), expandable input/output (redacted view), LLM calls tab, approvals tab, audit tab, correlation id copy button, live status |
| `/approvals` | A | queue (Pending default); drawer shows action, exact args, rationale, policy rules triggered, customer/order context, risk badge; Approve / Reject (note required) with confirmation dialog |
| `/agents` | O (edit: Ad) | list; editor: name, system prompt, model, temperature, allowed tools (checkbox list of plan-eligible tools), default flag, version history note |
| `/connectors` | O (edit: Ad) | cards per connector with health status, last checked, "Test connection"; credential fields write-only |
| `/tools` | O (edit: Ad) | catalog table: risk badge, connector, enabled toggle, approval requirement (WriteHigh locked on), max/hour |
| `/knowledge-base` | O (edit: Ad) | list + search + editor (markdown textarea + tags) |
| `/audit` | V | filterable table; export CSV; click-through to execution |
| `/analytics` | V | charts: outcomes over time, category mix, latency, tokens/cost, approvals (approved/rejected/expired), blocked actions by rule ID |
| `/settings` | Ad | tenant settings form (thresholds, auto-send, four-eyes, TTL, caps) with validation and safe defaults explained |
| `/users` | Ad | list, create, role/active edit |
| `/admin/jobs` | Ad | job queue view incl. dead-letter and replay |

## 4. Visual direction

Calm, dense, operations-console feel: neutral surfaces, one accent colour, semantic colours for risk (Read = neutral, WriteLow = blue, WriteMedium = amber, WriteHigh = red) and for outcomes. Use skeleton loaders, not spinners, for tables. Status chips everywhere. No decorative animation beyond subtle transitions (respect `prefers-reduced-motion`).

## 5. UI acceptance checks (E2E, M7-S03)

1. Login as Operator → import demo tickets (Admin) → run an `order_status` ticket → see Succeeded timeline.
2. Run a refund ticket → execution `AwaitingApproval` → Approver approves → refund appears once in mock billing → execution Succeeded; audit shows every step with the same correlation id.
3. Run an injection ticket → Escalated; no write executed.
4. Viewer cannot see Approve buttons; Operator cannot open `/settings`.
5. Tenant switch is impossible from the UI (tenant is in the token).
