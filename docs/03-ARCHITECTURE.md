# 03 — Architecture

## 1. Context and containers

```mermaid
flowchart LR
  U[Support users] --> WEB[Angular web app]
  WEB -->|REST + SignalR| API[Triagent.Api]
  HD[Helpdesk] -->|HMAC-signed webhook| API
  API --> DB[(PostgreSQL)]
  WK[Triagent.Worker] -->|claim jobs: SKIP LOCKED| DB
  WK --> LLMA[LLM provider adapter]
  LLMA --> EXT[Mock / OpenAI-compatible / Azure OpenAI / your LLM gateway]
  WK --> TG[Tool gateway + policy engine]
  TG --> CON[Connectors]
  CON --> MS[Triagent.MockSystems: helpdesk, CRM, billing, email]
  API --> OT[OpenTelemetry]
  WK --> OT
```

Style: **modular monolith** with a separate **worker host** from the same codebase (ADR-0001). No message broker, no Redis in v1 (ADR-0002).

## 2. Repository layout (target)

```
triagent/
  src/
    Triagent.Domain/          entities, enums, value objects, policy rule IDs (no dependencies)
    Triagent.Application/     use cases, orchestrator, tool registry, ports (interfaces), validators
    Triagent.Infrastructure/  EF Core/Npgsql, job queue, LLM providers, connectors, encryption, telemetry
    Triagent.Api/             ASP.NET Core host: endpoints, auth, SignalR hub, OpenAPI
    Triagent.Worker/          background host: job loop, orchestrator runner, approval expiry
    Triagent.MockSystems/     simulated helpdesk, CRM, billing, email sink (own tiny DB or in-memory + seed)
  tools/
    Triagent.DataGen/         seeded synthetic data + eval dataset generator
    Triagent.EvalRunner/      eval harness CLI
  tests/
    Triagent.UnitTests/
    Triagent.IntegrationTests/   Testcontainers Postgres; includes Security/ and Reliability/ suites
    Triagent.ArchitectureTests/  layering rules; IgnoreQueryFilters allowlist
    e2e/                         Playwright (TypeScript)
    perf/                        k6 script(s)
  web/triagent-web/           Angular app
  deploy/                     docker-compose.yml, compose overrides, azure/ (Bicep)
  evals/                      datasets/, reports/, ERROR_ANALYSIS.md
  evidence/                   gate evidence (command output, SHA, date)
  docs/  scripts/  .github/
```

Dependency rule: `Domain ← Application ← Infrastructure ← Api/Worker`. Application depends only on interfaces. Enforced by `Triagent.ArchitectureTests`.

## 3. Key runtime flow

```mermaid
sequenceDiagram
  participant H as Helpdesk
  participant A as API
  participant Q as Job queue (Postgres)
  participant W as Worker / Orchestrator
  participant L as LLM provider
  participant T as Tool gateway
  participant P as Approver (UI)
  H->>A: POST /webhooks/tickets (HMAC)
  A->>Q: create ticket + enqueue execution
  W->>Q: claim job
  W->>L: Classify (structured)
  W->>T: read tools (customer, orders, KB)
  W->>L: Plan (structured, untrusted-data framing)
  W->>T: policy check each proposed action
  alt needs approval
    W->>A: execution = AwaitingApproval (+ approval rows)
    P->>A: approve (bound to args hash)
    A->>Q: enqueue resume
    W->>T: re-validate, execute (idempotency key)
  end
  W->>L: Compose reply
  W->>T: reply (approval by default)
  W->>A: finalize outcome + audit
```

## 4. Components

| Component | Responsibility | Notes |
|---|---|---|
| Tenant context | Resolve tenant from JWT claim `tid`; set ambient tenant for requests and jobs | Never from request body/query |
| Auth | Dev JWT issuer + OIDC-ready validation | ADR-0007 |
| Audit service | Append-only events | DB trigger blocks UPDATE/DELETE |
| Job queue | `job_queue` table, `FOR UPDATE SKIP LOCKED`, lock expiry + heartbeat, backoff, dead-letter, bounded replay | `IJobQueue` allows a Service Bus adapter later |
| Orchestrator | Deterministic state machine over persisted steps; resumable | `06` |
| LLM adapter | `ILlmClient`; providers: HeuristicMock, ScriptedMock, OpenAiCompatible, AzureOpenAi | `12` |
| Tool registry | Code-defined tools: schema, risk, connector | `06` §4 |
| Tool gateway | Allowlist → validate → policy → idempotency → execute → audit | Only path to connectors |
| Policy engine | Rule IDs `POL-*`; tenant thresholds | `06` §5 |
| Connectors | `IConnector` per system; typed HTTP clients with resilience; SSRF guard | `06` §6 |
| KB search | Postgres FTS (`tsvector`) | ADR-0008 |
| Realtime | SignalR hub `/hubs/executions` | events `ExecutionUpdated`, `ApprovalRequested` |
| Telemetry | Serilog (JSON) + OpenTelemetry traces/metrics | correlation ID as baggage |

`PostgresJobQueue` claims due jobs atomically with `FOR UPDATE SKIP LOCKED`, stores an expiring worker lease, and increments the attempt count. A worker heartbeats long-running leases and can complete or fail only a still-owned lease. Failures use capped exponential backoff with jitter; exhausted jobs and max-attempt expired leases move to `DeadLetter`. A reclaimed expired lease increments attempts so concurrent workers cannot process the same unexpired claim. Admin endpoints `GET /admin/jobs` (status filter, pagination, includes dead-letter rows) and `POST /admin/jobs/{id}/replay` (only `DeadLetter`/`Failed`, bounded by `max_replays`, audited as `job.replayed`) back the Admin Jobs page; replays requeue the job, attach the original execution, and resume from persisted step outputs and deterministic idempotency keys so completed write actions and recorded LLM costs are never repeated.

## 5. Configuration (representative keys)

| Key | Purpose | Default |
|---|---|---|
| `ConnectionStrings__Triagent` | Postgres | compose value |
| `Jwt__SigningKey` / `Jwt__Issuer` | Dev token issuer | dev-only value in `.env.example` |
| `Encryption__Key` | AES-GCM key for connector credentials (base64, 32 bytes) | dev-only value in `.env.example` |
| `Llm__Provider` | `HeuristicMock` \| `ScriptedMock` \| `OpenAiCompatible` \| `AzureOpenAi` | `HeuristicMock` |
| `Llm__BaseUrl`, `Llm__ApiKey`, `Llm__Model` | OpenAI-compatible provider settings | empty |
| `Llm__Endpoint`, `Llm__Deployment`, `Llm__ApiVersion`, `Llm__UseEntraAuth` | Azure OpenAI provider settings | empty / `2024-10-21` / `false` |
| `Llm__UseJsonSchema` | Request `json_schema` structured outputs (falls back to `json_object` if rejected) | `true` |
| `Llm__MaxRetries`, `Llm__RetryBaseDelayMs`, `Llm__TimeoutSeconds` | Provider retry/backoff/timeout policy (retries only 5xx/408/429, timeouts and transient network errors; jittered exponential backoff) | 2 / 200 / 30 |
| `Llm__CircuitBreakerFailureThreshold`, `Llm__CircuitBreakerBreakSeconds` | Per-provider LLM circuit breaker: consecutive transient call failures before opening and cooldown before one half-open trial | 5 / 30 |
| `Llm__FallbackProvider`, `Llm__FallbackBaseUrl`, `Llm__FallbackApiKey`, `Llm__FallbackModel` | Optional fallback provider after transient primary failures (`HeuristicMock` \| `OpenAiCompatible` \| `AzureOpenAi`); Azure uses `Llm__FallbackEndpoint`, `Llm__FallbackDeployment`, `Llm__FallbackApiVersion`, `Llm__FallbackUseEntraAuth` | unset (fallback off) |
| `Llm__Pricing__<model>__InputPerMillionUsd`, `Llm__Pricing__<model>__OutputPerMillionUsd` | Cost table; unknown models record cost 0 and log `pricing not configured` | empty |
| `Llm__StorePrompts` | Store redacted prompts/responses in `llm_calls` | `true` Development, `false` otherwise |
| `Limits__MaxLlmCallsPerExecution` | Hard cap | 5 (3 normal + repairs) |
| `Limits__MaxTokensPerExecution` | Hard cap | 12000 |
| `Limits__MaxExecutionSeconds` | Wall-clock | 120 |
| `Limits__DailyTokenBudgetPerTenant` | Cost guard | 2,000,000 |
| `Seed__DemoData` | Seed demo tenants/users | `true` Development only |
| `Connectors__AllowPrivateNetworks` | SSRF guard bypass | `true` in compose, `false` otherwise |
| `Resilience__ConnectorCircuitBreakerFailureThreshold`, `Resilience__ConnectorCircuitBreakerBreakSeconds`, `Resilience__ConnectorRetryBaseDelayMs` | Per-connector-kind circuit breaker and jittered exponential retry backoff (connector calls cap at 3 total attempts) | 5 / 30 / 100 |

Resilience state is **per process**: circuit breaker state lives in memory in the API or worker process that created the client, is not shared across replicas, and resets on restart. The optional fallback provider (`Llm__FallbackProvider`, off by default) receives the **same request content** as the primary provider — system prompt, ticket-derived user payload (ticket subject/body, classification, customer/order fields, KB excerpts) and correlation/tenant/execution/purpose headers — so enabling it sends ticket content to a second provider; confirm its data-processing terms first. LLM provider HTTP retries record a single `llm_calls` row and cost per logical call.

All secrets come from environment/Key Vault, never from committed files.

## 6. Cross-cutting rules

- **Tenancy:** shared schema; every tenant-owned table has `tenant_id`; EF global query filter; SaveChanges interceptor sets/validates `tenant_id` (ADR-0006).
- **Errors:** RFC 7807 `ProblemDetails`; no stack traces outside Development.
- **Correlation:** `X-Correlation-Id` accepted/generated at the edge, propagated to jobs, LLM calls, connector calls, audit events, logs, traces.
- **Time:** UTC everywhere; `timestamptz`.
- **IDs:** UUID v7 where available (`Guid.CreateVersion7()`), else v4.
- **Cancellation tokens** on all async paths; no `.Result`/`.Wait()`.

## 7. Deployment topologies

1. **Local/demo:** `docker compose up --build` → postgres, mock-systems, api, worker, web.
2. **Local + observability:** add profile `observability` (Grafana LGTM all-in-one).
3. **Azure:** Container Apps (api, worker, web, mock-systems optional), PostgreSQL Flexible Server, Key Vault, ACR, Log Analytics. IaC in `deploy/azure/` (status `AUTHORED` until applied to a real subscription). See `11`.

## 8. Technology choices and licensing rules

| Area | Choice |
|---|---|
| Backend | .NET 10 LTS, ASP.NET Core, EF Core 10 + Npgsql, built-in OpenAPI (`Microsoft.AspNetCore.OpenApi`) + Scalar UI, SignalR, built-in rate limiting |
| Validation / mapping | FluentValidation; **Mapperly** or manual mapping |
| Resilience | In-repo dependency-free retry/backoff+jitter and circuit breaker (`Infrastructure/Resilience`); `Microsoft.Extensions.Http.Resilience` (Polly v8) remains planned, not yet adopted |
| Logging/telemetry | Serilog, OpenTelemetry .NET |
| Frontend | Angular (latest stable at build time), standalone components, signals, Angular Material, Chart.js via ng2-charts, `@microsoft/signalr`, `ng-openapi-gen` for the typed client |
| Tests | xUnit, **Shouldly**, NSubstitute, Testcontainers (PostgreSQL), Bogus, NetArchTest.Rules, Playwright, k6 (run via Docker) |
| Database | PostgreSQL 17+ (pin major in compose) |
| Containers | Docker Compose; Docker Desktop (WSL2) on Windows |
| CI | GitHub Actions (ubuntu runners) |

Licensing: allow MIT, Apache-2.0, BSD, ISC. **Avoid MediatR, AutoMapper, FluentAssertions** (commercial licensing) — use plain handler classes, Mapperly/manual mapping, Shouldly. Any exception requires an ADR. `scripts/check-licenses.ps1` (M0-S01) lists package licenses.
