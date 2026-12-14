# Architecture

TokenGate is an OpenAI-compatible gateway in front of one or more LLM providers. Client SDKs
change only the base URL and key; the gateway owns caching, routing, budgets, metering and
evaluation.

## Logical view

```mermaid
flowchart LR
    Client[Apps, agents and SDKs] --> API

    subgraph API[TokenGate API - ASP.NET Core]
        Auth[Authenticate and resolve tenant] --> Limits[Size, rate and timeout limits]
        Limits --> Budget[Budget gate]
        Budget --> Trim[Normalize and trim]
        Trim --> Cache{Exact cache<br/>then semantic cache}
        Cache -- hit --> Respond[Build response + x-tg headers]
        Cache -- miss --> Route[Resolve alias, policy and fallback chain]
        Route --> Provider[Provider adapters]
        Provider --> Respond
        Respond --> Meter[Usage and cost meter]
        Meter --> Queue[Bounded channel]
    end

    Cache <--> Redis[(Redis / memory)]
    Provider --> LLM[(LLM providers)]
    Queue --> Writer[Async batch writer]
    Writer --> DB[(SQLite dev / SQL Server prod)]
    DB --> Eval[Evaluation worker]
    Eval --> LLM
    DB --> Admin[Admin API]
    Admin --> UI[Angular dashboard]
```

| Component | Project | Responsibility |
|---|---|---|
| Core | `src/TokenGate.Core` | Models, routing engine, pricing, budgets, cache keys, trimming and token policy. No ASP.NET, EF Core or Redis references. |
| API | `src/TokenGate.Api` | OpenAI-compatible endpoints, auth, limits, provider execution, admin API, health. |
| Providers | `src/TokenGate.Providers` | Mock, OpenAI-compatible and Azure OpenAI adapters plus the provider registry. |
| Cache | `src/TokenGate.Cache` | Exact and semantic caches over memory or Redis; fail-open wrappers. |
| Persistence | `src/TokenGate.Persistence` | EF Core context, SQLite/SQL Server, async request writer, admin queries. |
| Workers | `src/TokenGate.Workers` | Evaluation worker and redaction helpers. |
| Evaluation | `src/TokenGate.Evaluation` | Redaction, LLM-as-judge and semantic tuning logic. |
| Benchmark | `src/TokenGate.Benchmark` | Seeded workloads, six-condition harness, report and capped real probe. |
| LoadTest | `src/TokenGate.LoadTest` | Dependency-free HTTP load generator used by `scripts/loadtest.ps1`. |
| Dashboard | `web/tokengate-ui` | Angular UI for spend, cache, routing, budgets, requests, logs and evaluation. |

## Request pipeline (order matters)

1. **Limits** — the request body size ceiling and the per-key token bucket are checked before
   the model pipeline. Rejections use the OpenAI error envelope and standard rate-limit headers.
2. **Auth** — a `tg_...` key is hashed and looked up. The resolved principal carries tenant,
   team, app, budget id, logging consent and role. Admin and viewer keys may read `/admin`;
   gateway keys may not.
3. **Budget gate** — a hard budget limit returns `429 budget_exceeded`; the soft threshold only
   raises an alert.
4. **Normalize and trim** — aliases are resolved after trimming so the reduced prompt is what
   gets billed and cached. Trimming can cap history, deduplicate context blocks, stabilize the
   system prompt and cap `max_tokens` per route.
5. **Cache lookup** — exact cache first, then semantic cache when the request is eligible.
   Cache keys always include the tenant id. A hit returns the stored answer with `x-tg-cache:
   hit` and a zero cost record.
6. **Route** — the routing engine resolves direct deployments, aliases, policies, experiments
   and fallback chains. Provider calls run through retry, timeout and circuit-breaker policy.
7. **Respond** — non-streaming and SSE streaming share the same path; streaming replays cached
   answers and passes provider deltas through.
8. **Meter** — tokens come from provider `usage` where available and are flagged `estimated`
   when a tokenizer estimate is used. Cost is computed at request time from the configured
   price table.
9. **Persist asynchronously** — a `RequestRecord` is pushed into a bounded channel. A background
   writer batches inserts; a full queue or failing database drops telemetry rather than slowing
   the response.

## Caching

### Exact cache

- Key = SHA-256 over tenant id, resolved deployment family, normalized messages, temperature,
  top-p, tools, tool choice, response format and seed. `user` and `stream` are excluded.
- Eligible only at or below `Cache:MaxTemperature` (default `0.2`), for `n` = 1, and when the
  caller did not send `x-tg-cache: bypass`.
- Redis string with a JSON payload; TTL default 24 hours. Memory provider is the default for
  development and tests.
- Streaming responses are stored after completion and replayed as SSE chunks.

### Semantic cache

- Embeds the final user message plus a hash of the system prompt and tool set. Only the user
  turn is fuzzy; system prompts and tools must match exactly.
- Redis Stack (RediSearch HNSW) when available; otherwise an in-memory brute-force index capped
  at `Cache:SemanticMaxEntries`.
- Per-route thresholds (`Cache:SemanticThresholds`), a numeric guard, tool/response-format
  exclusions and a turn limit reduce false reuse. Similarity and hit decisions are logged on the
  request row.
- The labelled tuning corpus and results are in `docs/benchmark/semantic-tuning.md`.

## Routing

Routing configuration is file-based and hot-reloadable, and can be replaced through
`PUT /admin/v1/routing` with validation and version history.

```json
{
  "aliases": {
    "tg-cheap":   { "chain": ["mini"] },
    "tg-premium": { "chain": ["large", "mini"] },
    "tg-auto":    { "policy": "auto-v1" }
  },
  "policies": {
    "auto-v1": {
      "rules": [
        { "when": { "tag": "extraction" }, "use": "tg-cheap" },
        { "when": { "promptTokensLt": 800, "hasTools": false }, "use": "tg-cheap" }
      ],
      "default": "tg-premium"
    }
  },
  "deployments": {
    "mini":  { "provider": "openai", "baseUrl": "https://api.openai.com/v1", "model": "gpt-4.1-mini", "price": { "inPer1M": 0.4, "outPer1M": 1.6 } },
    "large": { "provider": "openai", "baseUrl": "https://api.openai.com/v1", "model": "gpt-4.1",      "price": { "inPer1M": 2.0, "outPer1M": 8.0 } }
  }
}
```

Every deployment URL is checked against `Providers:AllowedHosts` at startup and on admin
updates. Non-HTTPS endpoints are accepted only for loopback development.

## Data and failure behaviour

| Store | Used for | When unavailable |
|---|---|---|
| Redis | Exact cache, semantic index, spend counters | Cache and counters fail open; requests continue. |
| SQLite / SQL Server | Request rows, keys, budgets, payload logs, routing history, audit log | Drafts are retried and then dropped; responses are not blocked. |
| Bounded channel | Telemetry hand-off | Drops records and increments `Dropped`; the response is unaffected. |
| Provider | Completion | Retry then fall back through the chain; if every candidate fails, return an OpenAI-format error. |

`/readyz` reports database connectivity, cache provider and writer counters. `/healthz` is a
cheap liveness probe. `GET /admin/v1/system/health` is the sanitized operator view: database
latency, cache and semantic counters, metering counters, routing version and process uptime. It
never returns key material or connection strings. The SLOs, dashboard panels and dependency
degradation behaviour are documented in [SLO.md](SLO.md), [DASHBOARDS.md](DASHBOARDS.md) and
[DEGRADATION.md](DEGRADATION.md).

## Multiple replicas

The gateway is stateless apart from its stores and can run as several replicas behind one service:

- **Routing config**: an admin update is persisted to `ConfigVersions` before it is applied.
  Each replica polls the newest version (`Cluster:ConfigSyncSeconds`, default 5 s) and applies it,
  so an update reaches every replica without a restart. Invalid or malformed versions are
  skipped; the last good config stays live.
- **Exact cache**: shared through Redis, so any replica can serve a hit created by another.
- **Semantic cache**: shared only when the backend is Redis Stack. Plain Redis and the memory
  provider give each replica its own index.
- **Spend and budgets**: `Budgets:Store=Redis` keeps counters shared. The memory store is
  per replica and is only suitable for a single instance.
- **Metering**: each replica has its own bounded queue and writer. Inserts are idempotent by
  request ULID; a duplicate primary key is dropped individually while the rest of the batch is
  written.
- **Rate limiting**: the token bucket is process-local, so N replicas allow roughly N times the
  configured rate. Use an external limiter for hard global quotas.

The Helm chart in `deploy/helm/tokengate` encodes these defaults (2 API replicas, Redis-backed
cache and spend, config sync, probes, HPA, PDB, non-root). See its README for the single-node
kind smoke test and the multi-node caveats.

## Trust boundaries

- Gateway keys are stored hashed; the plaintext is shown once at creation.
- Admin keys are separate from gateway keys; viewer keys are read-only.
- Provider credentials live in environment variables or Key Vault, never in the database or
  logs.
- The dashboard talks to the same-origin `/admin` and `/v1` paths through nginx; it never holds
  provider keys.
