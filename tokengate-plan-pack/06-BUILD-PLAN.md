# 06 - Build Plan

Effort assumes ~8-10 focused hours per week. Each phase = one branch, one PR (even solo), one tag. A phase is **done** only when every acceptance item is true and tests pass.

Rough total: MVP (P0-P6) about 5-6 weeks; full (P0-P10) about 9-11 weeks.

---

## P0 - Foundations (1-2 days)
Tasks
- Create repo, MIT license, `.editorconfig`, `Directory.Build.props` (nullable, analyzers, warnings as errors)
- Solution and projects per `03-TECH-STACK-AND-REPO.md`
- `docker-compose.yml`: redis (Redis Stack image), optional sqlserver profile
- GitHub Actions: restore, build, test on ubuntu-latest and windows-latest
- `scripts/dev-up.ps1`, `dev-down.ps1`
- `docs/DECISIONS.md` seeded
Acceptance
- `dotnet build` and `dotnet test` pass locally and in CI
- `docker compose up redis` works
- `GET /healthz` returns 200

## P1 - Core proxy (4-5 days)
Tasks
- Typed models for chat request/response, SSE chunk, usage
- `IProvider` + `MockProvider` (deterministic: echo or canned answers, configurable latency, token counts, error injection, supports streaming)
- `OpenAICompatProvider` (base URL + key) and `AzureOpenAIProvider` (endpoint, deployment, api-version)
- Auth: API key hashing, lookup (seeded in DB or config for now), tenant context
- `POST /v1/chat/completions` non-streaming and streaming passthrough, header propagation, OpenAI-format errors
- `GET /v1/models`
- Sample client in `samples/` using the official OpenAI SDK with base URL swapped
Acceptance
- Sample client works against Mock with streaming and non-streaming
- Contract tests compare response shape to recorded OpenAI fixtures
- Invalid key returns 401 in OpenAI envelope
- Streaming time-to-first-byte overhead from gateway under 10 ms against Mock (record the measurement)

## P2 - Usage, pricing, persistence (3-4 days)
Tasks
- EF Core DbContext, migrations (SQLite default, SQL Server option)
- `Pricing` table with effective dating; `IPricingService`
- Usage extraction: provider usage -> record; streaming uses `include_usage`; tokenizer fallback with `TokensEstimated=true`
- Async writer: `Channel<RequestRecord>` + batching `BackgroundService`
- Admin API: `/usage/summary`, `/timeseries`, `/breakdown`, `/requests`, `/requests/{id}`, keys CRUD, pricing
- `scripts/seed.ps1` to create demo tenant, keys, prices
Acceptance
- 1,000 Mock requests produce 1,000 rows with correct token and cost math (unit-tested against hand-computed cases)
- DB outage test: requests still succeed, drop counter increments
- Admin summary endpoint matches a direct SQL aggregate in a test

## P3 - Exact cache (3 days)
Tasks
- `ICacheStore` with Memory and Redis implementations
- Canonical key builder (see architecture), tenant-prefixed
- Eligibility rules, TTL, `x-tg-cache` bypass/refresh, replay for streaming
- Record `CacheStatus`, `TokensSaved`, `CostAvoidedUsd`
- `/cache/stats`, `/cache/purge`
Acceptance
- Identical request twice: second returns `HIT-EXACT`, zero provider calls (asserted via Mock call counter), cost 0
- Two tenants with identical prompts never share entries (test)
- Redis stopped mid-run: gateway keeps serving (fail open)
- Property test: key is stable under JSON field reordering and whitespace differences

## P4 - Routing, fallback, resilience (4 days)
Tasks
- Config model, validation, hot reload, version history in `ConfigVersions`
- Aliases, policies, rule engine (tag, prompt token threshold, has tools, header)
- Fallback chain with Polly (timeout, retry with jitter, circuit breaker)
- Experiment splitting with sticky hashing
- `x-tg-route-reason`, `FallbackFrom` recorded
- `/routing` GET/PUT
Acceptance
- Rule tests cover each condition and precedence
- Mock error injection (429, 500, timeout) triggers fallback and is recorded
- Circuit opens after N failures and recovers after cool-down (time-faked test)
- 50/50 experiment split lands within 45-55% over 2,000 requests

## P5 - Budgets and alerts (2-3 days)
Tasks
- Budget model (tenant/team/app, monthly USD, soft %, hard flag)
- Spend accumulator (Redis counters with DB reconciliation) and month rollover
- 429 `budget_exceeded` on hard limit; alert record at soft threshold and at 100%
- Alert dispatcher interface with console + webhook sinks
- `/budgets`, `/alerts`
Acceptance
- Crossing 80% fires exactly one alert; crossing 100% with hard limit returns 429 with OpenAI-format error
- Counters survive gateway restart (reconcile from DB)
- Concurrency test: 200 parallel requests do not overshoot hard limit by more than one in-flight request per instance (document the bound)

## P6 - Angular dashboard (6-7 days)
Pages
1. Overview: spend, tokens, requests, cache hit ratio, estimated savings, top teams/apps; time range picker
2. Spend breakdown: by team, app, feature, model (bar + table, drill down)
3. Cache and routing: hit ratio over time, route distribution, fallbacks
4. Requests explorer: filters, detail drawer (redacted prompt/response, route, cache, cost, eval scores)
5. Budgets and alerts: CRUD, progress bars, alert list
6. Settings: keys, pricing, routing JSON editor with validation, logging and sampling
Tasks
- Standalone components, signals, typed API client generated from OpenAPI (Swashbuckle or built-in OpenAPI)
- Charts with `ng2-charts`; light and dark theme; responsive
- nginx container; compose service
Acceptance
- With seeded Mock traffic, every page renders real data
- Lighthouse accessibility score 90+ on Overview
- Component tests for filters and charts' data mapping
- Screenshot set saved to `docs/img/` for README

**MVP milestone: tag `v0.1.0`.**

## P7 - Logging, redaction, evaluation (6 days)
Tasks
- `IRedactor`: regex + checksum-based detectors (emails, phones, card numbers via Luhn, API key patterns, JWTs, IBAN); configurable custom patterns
- Payload logging per key flag and global sampling; retention job deleting expired payloads
- Eval worker: sampling, judge prompt (versioned rubric), strict JSON parsing, retry once, `judge_error`
- Feedback endpoint
- `/evals/compare` with mean, standard deviation, 95% CI (bootstrap), cost per 1k, latency percentiles
- Dashboard: Evaluations page (variant comparison, score distribution, worst examples)
Acceptance
- Redaction test corpus (at least 50 cases incl. false-positive traps) with documented precision and recall
- Judge flagged `Internal=true` and excluded from savings
- Seeded A/B experiment shows a visible, explainable difference in the compare view
- Retention job deletes expired payloads (test)

## P8 - Semantic cache, trimming, token policies (6 days)
Tasks
- `IEmbedder` (provider embeddings; Mock deterministic embedder for tests)
- `ISemanticIndex`: Redis Stack HNSW and in-memory fallback
- Semantic eligibility rules and per-route thresholds; log similarity on hits
- Trimming policies: history window, dedupe identical context blocks, system-prompt prefix stabilization, `max_tokens` caps per route
- Provider prompt-cache awareness: record `CachedPromptTokens` from usage and price them with `CachedInPer1MUsd`
- Offline threshold-tuning tool: sweep thresholds over a labeled paraphrase set, output precision/recall of "safe to reuse"
Acceptance
- Labeled set of at least 200 pairs (similar-and-same-answer, similar-but-different-answer) with a precision/recall curve and chosen threshold documented
- False reuse rate at chosen threshold reported honestly
- Every trimming policy has a toggle and a measured quality delta (feeds benchmark)

## P9 - Benchmark harness and report (5 days)
See `07-BENCHMARK-PLAN.md`.
Acceptance
- One command (`./scripts/bench.ps1`) reproduces the Mock-based run and writes CSV + markdown report
- Real-model run executed under a hard spend cap; raw CSV committed
- `docs/benchmark/REPORT.md` with tables, charts, CIs, limitations
- README results table copied from the report, nothing else

## P10 - Hardening, deployment, docs (5 days)
Tasks
- Load test (k6 or NBomber): throughput, p95 overhead, memory; record in docs
- Rate limiting per key; request size limits; timeouts; graceful shutdown
- Dockerfiles optimized; image scanning in CI
- Bicep: Container Apps, Azure SQL, Redis, Key Vault, App Insights; `deploy.ps1`
- Docs: README, architecture, configuration reference, runbook, limitations, security notes
- 3-minute demo video script and screenshots
- Tag `v1.0.0`
Acceptance
- Fresh clone to running demo in under 10 minutes following README only
- Deployed demo (can be torn down after screenshots) or a documented dry-run
- Security checklist in `09-SECURITY-AND-PRIVACY.md` fully ticked

## P11 - Optional: Engram joint benchmark (3-4 days)
See `11-ENGRAM-INTEGRATION.md`.
