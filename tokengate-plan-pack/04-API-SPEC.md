# 04 - API Specification

Base URL: `http://localhost:8080` (dev). All JSON. Errors use the OpenAI error envelope:

```json
{ "error": { "message": "...", "type": "invalid_request_error|authentication_error|rate_limit_error|server_error", "code": "budget_exceeded" } }
```

## Public API (OpenAI-compatible)

### POST /v1/chat/completions
Accepts the OpenAI chat completions request. Supported fields: `model`, `messages`, `temperature`, `top_p`, `max_tokens`/`max_completion_tokens`, `stream`, `stream_options`, `tools`, `tool_choice`, `response_format`, `seed`, `stop`, `n` (only 1 cached), `user`. Unknown fields are forwarded untouched.

`model` may be a virtual alias: `tg-auto`, `tg-cheap`, `tg-premium`, or a configured deployment name.

Request headers (all optional except Authorization):

| Header | Meaning |
|---|---|
| `Authorization: Bearer tg_...` | Gateway key (required) |
| `x-tg-app` | App name for attribution (defaults to key's app) |
| `x-tg-feature` | Feature name inside the app |
| `x-tg-user` | End-user id; stored only as salted hash |
| `x-tg-tags` | Comma list, used by routing rules (e.g. `extraction`) |
| `x-tg-cache` | `bypass` or `refresh` |
| `x-tg-route-policy` | Override policy name (admin keys only) |
| `x-tg-experiment` | Experiment id for A/B comparison |

Response headers:

| Header | Meaning |
|---|---|
| `x-tg-request-id` | ULID, use with feedback and logs |
| `x-tg-cache` | `HIT-EXACT`, `HIT-SEMANTIC`, `MISS`, `BYPASS` |
| `x-tg-similarity` | Present on semantic hits |
| `x-tg-model-used` | Deployment that served the answer |
| `x-tg-route-reason` | e.g. `rule:promptTokensLt`, `fallback:429` |
| `x-tg-cost-usd` | Estimated cost of this call (0 on cache hit) |
| `x-tg-tokens-saved` | Tokens avoided (cache hits, trimming) |
| `x-tg-latency-ms` | Gateway-observed total latency |

Streaming: standard SSE `data: {...}` chunks ending with `data: [DONE]`. Cached answers are replayed as SSE with realistic chunking.

### POST /v1/embeddings
Passthrough to the configured embedding deployment with usage metering (P8).

### GET /v1/models
Lists virtual aliases and enabled deployments.

### POST /v1/feedback
```json
{ "request_id": "01J...", "rating": "up", "comment": "optional" }
```

### GET /healthz and /readyz
Liveness and readiness (checks DB, Redis, at least one provider).

## Admin API (admin key, prefix `/admin/v1`)

| Method and path | Purpose |
|---|---|
| GET `/usage/summary?from&to&tenant` | Totals: requests, tokens in/out, cost, cache hit ratio, savings |
| GET `/usage/timeseries?from&to&bucket=hour\|day&metric=cost\|tokens\|requests` | Chart data |
| GET `/usage/breakdown?by=team\|app\|feature\|model\|tenant&from&to` | Grouped totals |
| GET `/requests?filter...&cursor` | Paged request explorer |
| GET `/requests/{id}` | Detail incl. redacted prompt/response, route, cache, eval scores |
| GET/POST/PATCH/DELETE `/keys` | Manage gateway keys (secret shown once) |
| GET/POST/PATCH `/budgets` | Budgets per tenant/team/app: monthly USD, soft %, hard on/off |
| GET `/alerts` | Fired alerts (budget threshold, error spike, cache anomaly) |
| GET/PUT `/routing` | View or replace routing config (validated, versioned) |
| GET/POST `/pricing` | Price table with effective dates |
| GET `/cache/stats` | Hit ratio, entries, memory, savings |
| POST `/cache/purge` | By tenant, tag or all |
| GET `/evals/runs`, POST `/evals/runs` | List or start an evaluation run |
| GET `/evals/compare?experiment=&from&to` | Variant comparison with CIs |
| GET `/settings`, PATCH `/settings` | Logging, sampling, retention, thresholds |

Admin responses are cursor-paginated where lists can grow. All timestamps UTC ISO-8601. Money in USD with 6 decimals.

## Auth model
- Gateway keys: `tg_live_<random>`; stored as SHA-256 hash with prefix for display. Each key maps to tenant, team, default app, and flags (`allow_log`, `admin`).
- Admin UI uses an admin key in dev; production option: Entra ID (OIDC) later (out of scope for MVP).
