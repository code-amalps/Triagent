# 02 - Architecture

## Logical view

```mermaid
flowchart LR
    App[Client apps / agents<br/>OpenAI SDK, base URL = gateway] --> GW

    subgraph GW[TokenGate API - ASP.NET Core]
      Auth[Auth + tenant resolve] --> Budget[Budget check]
      Budget --> Norm[Normalize + trim]
      Norm --> Cache{Cache lookup<br/>exact then semantic}
      Cache -- hit --> Resp[Build response + headers]
      Cache -- miss --> Route[Router + policy]
      Route --> Prov[Provider adapters<br/>Azure OpenAI / OpenAI-compat / Mock]
      Prov --> Resp
      Resp --> Meter[Usage + cost meter]
      Meter --> Q[(Channel / queue)]
    end

    Prov --> LLM[(LLM providers)]
    Cache <--> Redis[(Redis)]
    Q --> Writer[Async writer]
    Writer --> DB[(SQL: SQLite dev / SQL Server prod)]
    DB --> Eval[Eval worker<br/>LLM-as-judge]
    Eval --> LLM
    DB --> Admin[Admin API]
    Admin --> UI[Angular dashboard]
```

## Request pipeline (order matters)

1. **Auth**: `Authorization: Bearer tg_...` -> hash lookup -> tenant, team, app defaults, budget id.
2. **Parse**: read body into a typed `ChatRequest` (keep unknown fields for passthrough).
3. **Budget gate**: if hard limit exceeded return 429 `budget_exceeded`. Soft threshold only raises an alert.
4. **Normalize**: canonicalize message whitespace, sort tool definitions, resolve model alias (`tg-auto`, `tg-cheap`, `tg-premium`).
5. **Trim (optional, per policy)**: cap history, dedupe repeated context blocks, cap `max_tokens`.
6. **Cache lookup**: exact key, then semantic (if enabled and eligible).
7. **Route**: pick deployment by policy; wrap call in retry, timeout, circuit breaker; fallback chain on 429/5xx/timeout.
8. **Respond**: stream SSE through (or replay cached stream); add `x-tg-*` headers.
9. **Meter**: tokens from provider `usage` (streaming: request `stream_options.include_usage`; fallback to tokenizer estimate flagged `estimated=true`), cost = tokens x price at request time.
10. **Persist async**: push a `RequestRecord` to an in-process `Channel<T>`; background writer batches to DB. Never block the response on DB writes.

## Caching design

**Exact cache**
- Key = SHA-256 of canonical JSON of: tenant id, resolved model deployment *family*, messages, temperature, top_p, tools, tool_choice, response_format, seed. (Exclude `user`, `stream`.)
- Eligibility: temperature <= `Cache:MaxTemperature` (default 0.2), no `n>1`, not `x-tg-cache: bypass`, finish_reason not `content_filter`/`length` (configurable).
- Store: Redis string with JSON of final assistant message + usage + model + created. TTL default 24h. Streaming requests are cached after completion and replayed as SSE chunks.
- **Tenant isolation is mandatory**: tenant id is part of the key and of the Redis key prefix.

**Semantic cache (P8)**
- Embed the last user message plus a hash of the system prompt and tool set (these must match exactly; only the user turn is fuzzy).
- Vector search in Redis Stack (RediSearch HNSW) with cosine similarity; fallback to in-memory brute force when Redis Stack is unavailable (<= 10k entries).
- Threshold configurable (start at 0.95), per-route override. Log similarity score on every hit so false-positive rate can be audited.
- Guardrails: skip semantic cache when conversation has more than N turns, contains numbers/IDs that differ (optional heuristic), or route policy marks it unsafe.

## Routing design

Config (JSON, hot-reloadable, also editable via admin API):

```json
{
  "aliases": {
    "tg-cheap":   { "chain": ["azure-mini", "mock-small"] },
    "tg-premium": { "chain": ["azure-large", "azure-mini"] },
    "tg-auto":    { "policy": "auto-v1" }
  },
  "policies": {
    "auto-v1": {
      "rules": [
        { "when": { "tag": "extraction" }, "use": "tg-cheap" },
        { "when": { "promptTokensLt": 800, "hasTools": false }, "use": "tg-cheap" },
        { "when": { "tag": "reasoning" }, "use": "tg-premium" }
      ],
      "default": "tg-premium"
    }
  },
  "deployments": {
    "azure-mini":  { "provider": "azure-openai", "deployment": "gpt-mini", "price": { "inPer1M": 0.0, "outPer1M": 0.0 } },
    "azure-large": { "provider": "azure-openai", "deployment": "gpt-large", "price": { "inPer1M": 0.0, "outPer1M": 0.0 } },
    "mock-small":  { "provider": "mock", "price": { "inPer1M": 0.15, "outPer1M": 0.60 } }
  }
}
```
Prices are placeholders: fill from the provider's current price page when you configure; store them in the DB `Pricing` table with effective dates so historical cost stays correct.

- Experiments: a route can split traffic (`{"variantA": 50, "variantB": 50}`) with a sticky hash on `x-tg-user` or request id; the variant is stored on the record so evaluation can compare.
- Fallback: on 429/5xx/timeout try next deployment in chain; record `fallback_from`. Circuit breaker (Polly) opens after N failures for a cool-down.

## Evaluation design

- Background `EvalWorker` samples N% of logged requests (default 5%, configurable per tenant).
- Judge prompt scores 1-5 on correctness and helpfulness; if request carried context (RAG), also groundedness. Output strict JSON; invalid JSON retried once then marked `judge_error`.
- Judge model should be stronger than or at least different from the routed model. Judge calls go through the gateway's own provider layer, flagged `internal=true` so they appear separately in cost reports and never inflate "savings".
- User feedback: `POST /v1/feedback { request_id, rating: up|down, comment? }`.
- Comparison view: for an experiment id or time window, show mean judged score, thumbs ratio, cost per 1k requests, p50/p95 latency per variant with confidence intervals.

## Observability
- OpenTelemetry traces (request span with attributes: tenant, model, cache, route reason), metrics (requests, cache hit ratio, tokens, cost, latency histograms), Serilog structured logs. Export to console and OTLP (Application Insights in Azure).

## Failure behavior
- Redis down: bypass cache, continue (fail open), emit warning metric.
- DB down: buffer in channel up to a cap, then drop oldest with a counter; never fail the user request.
- All providers down: return 502/503 in OpenAI error format.
- Budget store unavailable: fail open for soft limits, fail closed only if configured.
