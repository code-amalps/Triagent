# 11 — Deployment and Runbook

## 1. Prerequisites (Windows 11)

Docker Desktop (WSL2 backend), .NET SDK 10.x (pinned by `global.json`), Node.js LTS compatible with the installed Angular CLI, Git, PowerShell 7+. Optional: GitHub CLI (`gh`). `scripts/dev.ps1 doctor` checks all of these and free ports. No local LLM runtime is needed.

## 2. Local run

```powershell
Copy-Item .env.example .env          # dev-only secrets; never commit .env
./scripts/dev.ps1 doctor
./scripts/dev.ps1 up                 # docker compose up --build -d, waits for health
./scripts/dev.ps1 seed               # idempotent demo data (also automatic in Development)
# Web:        http://localhost:8080
# API docs:   http://localhost:5080/scalar   (Development only)
# MockSystems http://localhost:5090
./scripts/dev.ps1 down               # stop; add -Volumes to wipe data
```

`dev.ps1` commands: `doctor`, `up`, `down`, `reset`, `seed`, `test`, `eval [-Provider mock]`, `e2e`, `perf`, `logs [-Service api]`, `status-check` (tracker integrity). Provide the same behaviours in CI via direct commands.

Ports: web 8080, api 5080, mock-systems 5090, postgres 5433 (host), Grafana 3000 + OTLP 4317/4318 (profile `observability`).

## 3. LLM configuration

Default `Llm__Provider=HeuristicMock` (no keys, deterministic keyword/template behaviour). `ScriptedMock` replays test-scripted responses in tests only. To use a real model set in `.env`:
`Llm__Provider=OpenAiCompatible`, `Llm__BaseUrl=...`, `Llm__ApiKey=...`, `Llm__Model=...` (or `AzureOpenAi` with `Llm__Endpoint`, `Llm__Deployment`, `Llm__ApiVersion` and `Llm__ApiKey`; set `Llm__UseEntraAuth=true` instead of a key only when an `IAzureAccessTokenProvider` is registered). For the owner's gateway see `12`.
Structured calls validate against the `classify`/`plan`/`compose` JSON schemas and retry once with the validation errors. Configure `Llm__Pricing__<model>__InputPerMillionUsd` / `OutputPerMillionUsd`; unknown models record `cost_usd=0` and log `pricing not configured`. `Llm__StorePrompts` defaults to `false` and is `true` in Development; stored prompt/response text is redacted and every call row still carries `prompt_redacted_hash` and `prompt_version`.
Transient LLM provider failures (5xx/408/429, timeouts, network errors) are retried up to `Llm__MaxRetries` (default 2, so at most 3 total attempts) with jittered exponential backoff starting at `Llm__RetryBaseDelayMs`; a per-provider circuit breaker opens after `Llm__CircuitBreakerFailureThreshold` (default 5) consecutive transient call failures, logs the open/half-open/closed transition, and skips calls for `Llm__CircuitBreakerBreakSeconds` (default 30) before admitting one half-open trial. An open circuit surfaces as `provider_unavailable`, so executions escalate with an internal note. Optional `Llm__FallbackProvider` is off by default; supported fallback providers are `HeuristicMock`, `OpenAiCompatible`, and `AzureOpenAi`. Configure fallback endpoints with `Llm__FallbackBaseUrl`, `Llm__FallbackApiKey`, `Llm__FallbackModel` (or `Llm__FallbackEndpoint`, `Llm__FallbackDeployment`, `Llm__FallbackApiVersion`, `Llm__FallbackUseEntraAuth`); the fallback is used only after transient primary failures, and non-transient errors or invalid output are not masked. Connector calls retry transient GET or idempotent requests up to 3 total attempts with jittered exponential backoff and a per-connector-kind circuit breaker configured by `Resilience__ConnectorCircuitBreakerFailureThreshold` (default 5), `Resilience__ConnectorCircuitBreakerBreakSeconds` (default 30), and `Resilience__ConnectorRetryBaseDelayMs` (default 100). **Fallback data flow:** enabling `Llm__FallbackProvider` sends the same prompt content as the primary provider — system prompt, ticket subject/body and other ticket-derived user payload fields, plus correlation/tenant/execution/purpose headers — to a second provider; confirm that provider's data-processing terms before enabling it. **Circuit breaker state is per process:** it is in-memory in each API/worker process, not shared across replicas, and resets on restart, so each replica opens and recovers independently. The worker renews its job lease every 30s while a job runs (2m lease) so worst-case LLM/connector retry budgets do not lose job ownership; `WorkerLeasePolicy` rejects configurations where the heartbeat cannot renew before lease expiry.

## 4. Azure (Container Apps) — status `AUTHORED` until deployed

Resources: Resource Group; Container Registry; Log Analytics workspace; Container Apps Environment; Container Apps (`api`, `worker`, `web`, optionally `mock-systems` for demos); PostgreSQL Flexible Server (private access preferred; firewall/AAD admin documented); Key Vault (secrets referenced by Container Apps); managed identity for ACR pull and Key Vault.
Deliver `deploy/azure/main.bicep` (+ parameter file template) and `deploy/azure/README.md` with: prerequisites, `az login`, resource-group creation, `az deployment group create ...`, image build/push (`az acr build`), migration step (one-shot job or `migrate` command), smoke test list, teardown. Do not claim the deployment works until it has been run on a real subscription and evidence (resource list + smoke test output) is stored in `evidence/`.

## 5. CI (GitHub Actions)

Jobs: backend build+test (Testcontainers), frontend build+unit tests, architecture tests, OpenAPI drift check, tracker check, eval mock regression, vulnerability scans (`dotnet list package --vulnerable --include-transitive`, `npm audit --omit=dev`), gitleaks, docker build, E2E (compose up + Playwright) on main. Cache NuGet/npm. Upload test results and eval reports as artifacts.

## 6. Observability

Traces: API → job enqueue → worker → LLM call / tool call, correlation id as baggage and span attribute. Metrics: `triagent_executions_total{outcome}`, `triagent_approvals_pending`, `triagent_llm_tokens_total{purpose,provider}`, `triagent_llm_latency_ms`, `triagent_tool_calls_total{tool,status}`, `triagent_policy_blocks_total{rule}`, `triagent_queue_depth`, `triagent_dead_letter_total`. Compose profile `observability` runs `grafana/otel-lgtm`; commit one provisioned dashboard with these panels.

## 7. Runbook

| Situation | Check | Action |
|---|---|---|
| App won't start | `dev.ps1 logs`, `/health/ready` | Verify Postgres healthy, migrations applied, `.env` present |
| Executions stuck `Running` | `/admin/jobs`, worker logs | Lock expiry reclaims jobs after `locked_until`; if worker down, restart worker |
| Jobs in DeadLetter | `/admin/jobs?status=DeadLetter` or the Admin **Jobs** page | Read `last_error` and attempt count; fix cause; `POST /admin/jobs/{id}/replay` or **Replay** in the jobs page (idempotency prevents duplicate effects; resumes the recorded execution, audited as `job.replayed`, bounded by `max_replays`, default 3) |
| Approvals expiring unseen | dashboard badge, `/approvals` | Notify approvers; adjust `approval_ttl_hours`; expired approvals escalate |
| LLM provider outage | circuit breaker open in logs/metrics | Executions escalate with note; switch provider config; retry affected executions |
| Connector outage | `/connectors` health, MockSystems faults | Retries/backoff then escalate; after recovery use `retry` on affected executions |
| Suspected bad action | Audit search by correlation id | Export CSV; check approval record and args hash; disable the tool in `/tools` |
| Token budget exhausted | 429 `budget_exceeded` | Raise `Limits__DailyTokenBudgetPerTenant` deliberately or wait for reset |
| Rotate secrets | — | Update env/Key Vault; connector credentials re-entered via API (re-encrypted); rotate `Jwt__SigningKey` (invalidates sessions) |
| Backup/restore | Postgres | `pg_dump`/restore (document exact commands and test restore once) |
| Upgrade | — | Pull, run migrations (`migrate`), rolling restart worker then api |

Escalation ownership and SLAs are placeholders for a real engagement; record real ones in the handover guide.
