# Architecture decisions

Decisions made while building TokenGate. One short entry per decision, ADR style.

## D001 - Keep the working name TokenGate

No final name was supplied, so the plan's default is used. Product name, key prefix (`tg_`)
and header prefix (`x-tg-`) live in `ProductInfo` / `TokenGateHeaders` so a rename is a
small, mechanical change.

## D002 - Target .NET 10 and pin Microsoft.Extensions packages to 10.0.x

The machine has .NET SDK 10.0.401. Packages from the Microsoft.Extensions family are pinned
to 10.0.1 to stay on the same runtime band as ASP.NET Core. Microsoft.AspNetCore.Mvc.Testing
11.x only supports net11.0, so tests use 10.0.1. StackExchange.Redis 3.5.0 pulls
`Microsoft.Extensions.DependencyInjection.Abstractions` 10.0.13, so `TokenGate.Cache` references
that version explicitly; the rest of the solution stays on 10.0.1.

## D003 - Docker is optional for development

Docker Desktop is not installed on this machine. The gateway therefore defaults to the
in-memory cache and SQLite. Redis and SQL Server are opt-in through configuration and the
compose file. This matches the plan's fail-open and local-development requirements.

## D004 - NuGet audit warnings do not break the local build

`TreatWarningsAsErrors` is enabled, but `NU1901`-`NU1904` are excluded from the error set.
CI runs `dotnet list package --vulnerable --include-transitive` and fails on findings, which
keeps the security gate while avoiding a broken local loop for transitive advisories outside
our control.

## D005 - Auth bootstrap uses development defaults

Until the seed script and key store exist, development uses keys from `Auth` configuration.
Production must supply keys through environment variables. Seeded keys are hashed in the
database and never stored in plain text.

## D006 - SQLite stores money as scaled integers and timestamps as UTC ticks

SQLite has no decimal type and EF Core cannot translate `decimal` aggregation or
`DateTimeOffset` ordering. Money columns are stored as scaled `long` values (8 decimals for
cost, 6 for prices) and timestamps as UTC ticks. The application model still uses `decimal`
and `DateTimeOffset`; conversions live in `TokenGateDbContext`. SQL Server uses native
`decimal(18,8)` / `decimal(18,6)` and `datetimeoffset`.

## D007 - SQLite migrations are the source of truth; SQL Server schema uses EnsureCreated

`dotnet ef migrations` is configured for SQLite, the default development provider. A
provider-specific SQL Server migration set can be added when SQL Server is exercised in CI.
Until then SQL Server startup uses `EnsureCreatedAsync` so the option remains usable.

## D008 - Pricing lookups are cached and fail open

`EfPricingCatalog` caches deployment prices for 30 seconds and returns the last known rows
when the database is unavailable. The chat path then falls back to the static deployment
price from routing configuration, so a price-store outage never fails a request.

## D009 - Metering writes are non-blocking and may drop

Requests enqueue `RequestRecord` values into a bounded channel. A background service writes
batches in a fresh scope. A full queue or a failing database drops records and increments
`MeteringStats.Dropped` / `MeteringStats.Failed`; request handling is never blocked.

## D010 - Demo seeding is an idempotent admin endpoint

`POST /admin/v1/seed` creates the demo tenant, team, configured bootstrap keys and prices from
routing configuration. `scripts/seed.ps1` calls it. Re-running the seed does not duplicate
keys or prices.

## D011 - Exact-cache keys are canonical, tenant-scoped and version-prefixed

The key is `tg:cache:{tenantId}:{sha256}` over canonical JSON containing the tenant, resolved
deployment, messages, temperature, top_p, tools, tool_choice, response_format and seed.
Object keys are sorted, tool definitions are sorted, and message text whitespace is collapsed,
so field order and formatting cannot fragment the cache. `user` and `stream` are deliberately
excluded. `ProductInfo.CacheKeyPrefix` keeps the prefix renameable with the rest of the product.
The stability test uses 200 seeded randomized JSON layouts rather than adding FsCheck as a
dependency; it covers field order, whitespace, tool order and message whitespace.

## D012 - Missing temperature means the provider default and is not cacheable

OpenAI's default temperature is 1.0. Treating an absent `temperature` as 0 would silently cache
non-deterministic requests, so eligibility uses the provider default. Clients that want exact
caching send `temperature <= Cache:MaxTemperature` (default 0.2). Tests and the demo seed use
`temperature: 0` explicitly.

## D013 - Only complete answers are cached

Entries are written only for HTTP 200 responses whose `finish_reason` is in
`Cache:CacheableFinishReasons` (default `stop`, `tool_calls`). `length` and `content_filter`
responses are never replayed, matching the security plan's poisoned-cache guidance.

## D014 - Cache failures fail open with a bounded wait

`ChatCache` wraps every store call in `Cache:OperationTimeoutMs` (default 250 ms). A timeout or
backend exception increments `Errors` and behaves like a miss. The Redis store connects lazily,
uses `AbortOnConnectFail=false`, and backs off for five seconds after a failed connect, so a
stopped Redis never blocks or fails a chat request. Docker is not installed on this machine, so
the automated integration test points at an unreachable Redis endpoint and asserts requests
still succeed; the facade unit test also flips a healthy store into failure after a warm hit.

## D015 - Cache admin endpoints live under `/admin/v1/cache`

`GET /admin/v1/cache/stats` returns process counters (hits, misses, bypasses, stores, errors,
savings) plus store entries and approximate bytes. `POST /admin/v1/cache/purge` removes all
entries or one tenant's entries via `?tenant=`. Both require an admin key; tenant keys cannot
reach them through the existing `/admin` authentication rule.

## D016 - Resilience is a small in-core layer instead of Polly

Provider calls need per-deployment timeouts, jittered retries, a circuit breaker and fallback
across the route's candidates. Polly is not in the local NuGet cache and would add a dependency
to `TokenGate.Core`; the gateway already owns the call loop. A small `TokenGate.Core.Resilience`
layer keeps Core dependency-free and takes an injectable `TimeProvider`, so the circuit-breaker
cool-down is tested deterministically instead of with real waits.

## D017 - Only transient failures fall back

Fallback walks the ordered candidates for 408, 429, 5xx, connection errors and timeouts.
A non-transient provider error (for example a 400 from upstream) is returned immediately rather
than retried on another model, because repeating a malformed request usually wastes spend and
can hide a client bug. Retries are per deployment and respect `Routing:Resilience:RetryCount`;
429 skips further retries on that deployment and moves to the next candidate. Streaming falls
back only before the first chunk is written; after bytes reach the client the error is surfaced.

## D018 - Routing configuration is versioned and hot reloadable

`RoutingConfigStore` serves the live configuration. File changes hot-reload through
`IOptionsMonitor<RoutingOptions>` and bump the in-memory version. `PUT /admin/v1/routing`
normalizes dictionary comparers, validates targets, cycles and experiment weights, persists the
JSON in `ConfigVersions`, then applies it and returns the new version. An invalid configuration
is rejected without changing the live version. `GET /admin/v1/routing/versions` lists history and
`GET /admin/v1/routing/versions/{version}` returns the stored JSON.

## D019 - Experiments use sticky hashing over a stable key

Variant selection is `SHA256(stickyKey) mod totalWeight`, walking variants in ordinal name order.
The sticky key is the configured header (default `x-tg-user`), then the request's `user` field,
then `model + last user text`, then `anonymous`, so a user keeps the same variant without a
cookie. A 50/50 split is tested at 2,000 synthetic users and must stay within 45-55%.

## D020 - Budgets are tenant/team/app scoped monthly limits

A `BudgetDefinition` always names a tenant and narrows to a team and/or app; `AppliesTo`
matches every budget whose scope is a prefix of the request's identity. The most specific scope
an admin can create is `app:`, then `team:`, then the whole tenant. `MonthlyUsd` is a `decimal`,
stored as a scaled `long` (8 decimal places) on SQLite and as a native `decimal` on SQL Server.
The billing period label is the UTC month (`yyyy-MM`); there is no timezone-local period. Soft
thresholds default to `Budgets:DefaultSoftPercent` (80) and may be 1-100.

## D021 - Hard limits use reservations taken before the provider call

A hard-limit budget must never be overshot by concurrent requests. `BudgetService` takes an
atomic reservation on every applicable hard budget before calling the provider, using the primary
deployment's price and `Budgets:DefaultMaxOutputTokens` (default 512) as a conservative cost
estimate, then reconciles the reservation to the actual cost after the response. The spend store
applies the reservation under a single atomic operation (in-memory gate or a Redis Lua script),
so with 200 parallel requests exactly the affordable subset succeeds. A fallback to a pricier
deployment can overshoot a reservation by at most that one request's price delta. Soft-limit
budgets are never reserved; they only raise alerts.

## D022 - The budget gate runs after the cache lookup

Budget enforcement happens after an exact-cache lookup and only on a miss. A cache hit costs
nothing, so replaying it must not be blocked by an exhausted budget. The gate also runs before
the provider call, so a request that is going to be denied never reaches the upstream.

## D023 - Alerts are deduplicated per budget, period and threshold

Each fired alert is persisted and deduplicated by a unique `(BudgetId, Period,
ThresholdPercent)` index, so a soft threshold fires once per month even across restarts. Crossing
100% fires the `100` threshold alert. Alerts fan out to a console sink and, when
`Budgets:WebhookUrl` is set, a webhook POST with a bounded `Budgets:WebhookTimeoutMs` (2 s);
delivery failures are recorded on the alert row but never fail the chat request.

## D024 - Spend fails open and reconciles from persisted requests

Spend counters are process-local in-memory by default, or Redis via `Budgets:Store=Redis`. On
the first request for a budget period the counter is initialized by reconciling persisted
`Requests` rows for that period, so a restart rebuilds spend instead of resetting it to zero;
a process-wide `SpendInitializationCache` serializes that one-time reconciliation. The budget
catalog is cached for 10 s and invalidated immediately on an admin upsert. When the spend store
is unavailable the gate fails open unless `Budgets:FailClosed` is true, which only rejects hard
limits. Budget and alert admin endpoints live under `/admin/v1/budgets` and `/admin/v1/alerts`.

## D025 - The P6 dashboard is an admin console keyed by the admin key

The Angular app is a local operations console, not a multi-user product surface. It sends the
admin key as a bearer token and stores it in this browser's `localStorage`; the development key
is prefilled so a fresh clone can render data without a login flow. Changing the key reloads the
console so every page refetches. Real login, OIDC/Entra ID, viewer roles, tenant/team CRUD, key
one-time reveal policy, audit logging and a first-run wizard are P6b, per
`15-NAME-AND-FULL-RELEASE-ADDENDUM.md`. The bundle contains only the well-known development
default (`tg_admin_dev_only_change_me`, the same value as `appsettings.json`) so a fresh clone
renders data; any real key is typed in at runtime, kept in `localStorage` and never shipped in the
bundle. Production deployments must change both the API and dashboard defaults.

## D026 - The dashboard client is strongly typed and OpenAPI publication is deferred to P7b

P6 ships a hand-written typed client (`core/api.models.ts` + `core/api.service.ts`) that mirrors
the admin routes exactly. The build plan names OpenAPI-generated clients in P6, but the API
currently returns anonymous result objects that do not produce a useful schema, and P7b
explicitly owns publishing `/openapi.json` plus an interactive reference. Generating from that
document then will give a better client than generating from today's untyped schema. This
deviation is recorded so the P6 acceptance wording is not silently reinterpreted later.

## D027 - nginx serves the dashboard and proxies the API same-origin

`web/tokengate-ui/nginx.conf` serves the built SPA with a history fallback and proxies `/admin/`,
`/v1/` and `/healthz` to `http://api:8080`. The compose `ui` service builds the Angular app in a
Node stage and copies `dist/tokengate-ui/browser` into `nginx:alpine`, publishing port `8081`.
In development the Angular dev server uses `proxy.conf.json` for the same routes, so the app
always calls relative URLs and no CORS configuration is needed.

## D028 - Demo traffic comes from a deterministic local script

`scripts/dashboard-seed.ps1` calls the idempotent seed endpoint, creates a tenant-wide soft
budget and an app-scoped hard budget when absent, then sends a fixed mix of Mock completions
across apps, features, aliases and streaming. Tags drive the `auto-v1` policy rules so both
cheap and premium deployments receive traffic. Repeated prompts use `temperature: 0`, so the
exact cache produces real hits and savings rather than fabricated numbers. Running it twice adds
traffic but does not duplicate budgets.

## D029 - Request payloads are not shown until the P7 redaction pipeline exists

The Requests explorer renders routing, cache, token, cost and status metadata. It deliberately
does not render prompt or response bodies: no payloads are persisted until P7 adds `IRedactor`,
per-key logging and retention. The drawer says so explicitly instead of implying a hidden field.

## D030 - Accessibility and theme are part of the dashboard baseline

The shell uses landmarks (`aside`, `header`, `main`), a skip link, labelled controls, `scope` on
table headers and focus-visible outlines. Light and dark themes share the same neutral token set,
and charts read their colors from CSS variables so theme changes repaint them. Page density is
compact for the data-heavy admin surfaces, and all tables scroll inside their own container
rather than forcing the page wide. Lighthouse on the Overview page reports Accessibility 100,
Best Practices 100 and SEO 100 in both light and dark themes; the only initial a11y finding was
the development-key badge contrast, fixed by using the secondary text token for its label.

## D031 - The dashboard signs in with a key, and OIDC is deferred to P10

P6b keeps the dashboard key-based rather than inventing a second identity system. A user pastes an
admin or viewer key into `/login`; the app verifies it with `GET /admin/v1/auth/whoami` before
storing it, so a wrong key never leaves the shell in a half-authenticated state. The key stays in
`localStorage`, is attached by `authInterceptor`, and a `401` clears it and redirects to `/login`.
The development admin key is still offered as a one-click convenience when
`Auth:DevAdminKey` is configured. An OIDC/Entra ID exchange cannot be verified locally without a
real tenant and callback URL, so it is deliberately deferred to the P10 hardening/deployment phase
instead of shipping an untested redirect flow. The setup wizard covers the no-key case: when no
non-revoked admin key exists in the database and `Auth:DevAdminKey` is empty, `/admin/v1/setup/status`
reports `required: true`, `/login` redirects to `/setup`, and `POST /admin/v1/setup` creates the first
tenant, optional team and admin key exactly once (a second call returns `409`).

## D032 - Roles are admin, viewer and gateway, enforced in middleware and reflected in the UI

`ApiKeyEntity` gains `IsViewer`, and `GatewayPrincipal.Role` derives `admin`, `viewer` or
`gateway`. Admin keys read and mutate the console. Viewer keys read `/admin` (`GET`/`HEAD`) but
are rejected on any mutation and on `/v1`. Gateway keys call `/v1` but are rejected by `/admin`.
The API enforces this in `GatewayAuthenticationMiddleware` before endpoints run, so hiding a
button is a courtesy, not the security boundary. `POST /admin/v1/keys` accepts `role` and keeps the
legacy `isAdmin` flag for older clients. `GET /admin/v1/keys` includes `role`, `isViewer` and
`lastUsedAt`; raw keys are returned only once from create and never from list.

## D033 - Every admin mutation writes an append-only audit row

`AuditLog` records actor key id, display prefix, role, tenant, action, target type/id, a compact
JSON detail and a UTC timestamp. `AuditRecorder` is called inside the same `SaveChangesAsync` as
the mutation, so the audit row and the change commit atomically or not at all. Covered actions:
key create/update/revoke, tenant and team create/update/delete, pricing create, budget
create/update, routing update, cache purge, demo seed and setup completion. The list endpoint
(`GET /admin/v1/audit`) is newest-first, capped at 500 rows, filters by action prefix, actor
prefix/id and target id, and scopes viewers to their own tenant. There is no update or delete
route: audit history is append-only by API design.

## D034 - Tenant and team deletes refuse to orphan keys, budgets or requests

Deleting a tenant returns `409 tenant_in_use` while it still has any keys (including revoked),
requests or budgets. Deleting a team returns `409 team_in_use` while it still has keys or budgets,
and team names are unique inside a tenant. Tenants and teams are renamed with `PATCH` rather than
recreated so ids and references stay stable. A tenant create request can also create its first
team in the same transaction, which the setup and dashboard flows use. Viewers can list tenants
and teams but only their own tenant; all writes remain admin-only.

## D035 - Payload capture is opt-in, sampled and fail-open

`PayloadLogging` controls capture globally and each key must also have `AllowLogging`. A request
is captured only when both are on and the `SampleRate` sampler selects it. Redacted payloads are
queued through a bounded channel and written by a background service; a full queue or a failing
database increments `dropped`/`failed` and never blocks or fails the gateway response. The writer
also redacts before enqueueing, so raw text never reaches persistence. Payloads carry an
`ExpiresAt` computed from `RetentionDays`, and `PayloadRetentionService` deletes expired rows on
an interval. The Requests drawer shows the redacted prompt, response, redaction count and
retention deadline, or an explicit "not retained" explanation.

## D036 - Redaction is best effort, checksum-validated and measured against a corpus

`IRedactor`/`RegexRedactor` detect emails, E.164 and North-American phones, Luhn-valid payment
cards, ISO 13616 IBANs, gateway/provider API key shapes, JWTs and operator-supplied custom
patterns. Card and IBAN candidates are validated before replacement so dates, order ids,
versions, UUIDs and non-Luhn digit strings survive. The 55-case corpus in
`tests/TokenGate.Evaluation.Tests/RedactionCorpusTests.cs` mixes 30 false-positive traps with
sensitive cases and scores case-level precision and recall independently; the suite asserts a
95% floor and currently reports 100% for both. The gaps (names, addresses, unchecksummed account
numbers, deliberate obfuscation) are documented in `docs/REDACTION.md`; redaction is a safety
net, not a guarantee.

## D037 - Judge calls reuse the gateway provider path and are excluded from savings

`EvalWorker` samples logged, successful, non-internal requests and calls `IProviderExecutor`
directly with the configured judge deployment (`Evaluation:JudgeDeployment`, default
`mock-large`). It does not route through the public HTTP endpoint, so it cannot recurse into
evaluation. Every judge call is recorded in `Requests` with `Internal = true`, `App =
"evaluation"` and `Feature = "judge"`; cost is recorded, but internal rows are excluded from
cache/token savings totals and surface as separate `internalRequests`/`internalCostUsd` summary
fields. Automatic sampling runs on `WorkerIntervalSeconds` at `SampleRate`; manual runs are
queued from `POST /admin/v1/evals/runs`.

## D038 - The judge rubric is versioned and strict JSON only

Rubric `v1` lives in `JudgeRubric` with a stable `Version`, a marker string used by the mock
provider to recognise judge calls, and an explicit schema
(`correctness`, `helpfulness`, `groundedness|null`, `reasoning`). Parsing is strict: one JSON
object, no markdown fences, no trailing commentary, no unknown keys, no fractional scores, and
1-5 bounds. A failed parse triggers exactly one retry; a second failure persists an
`EvalResults` row with `JudgeError` instead of inventing a score. Bumping the rubric requires a
new `Version` so historical rows stay explainable.

## D039 - Variant comparison reports mean, std dev, bootstrap CI, percentiles and feedback

`GET /admin/v1/evals/compare` groups non-internal requests by `variant` (falling back to the
served deployment), joins judge results and feedback, and returns per variant: request/judged
counts, mean of correctness and helpfulness, sample standard deviation, a deterministic 95%
bootstrap mean interval (1000 resamples, fixed seed), per-dimension averages, thumbs up/down and
ratio, total and per-1k cost, p50/p95 latency, a 1-5 score distribution and the five lowest-scoring
examples with redacted prompt excerpts. Request counts include unjudged traffic so cost and
latency remain representative; score metrics use only judged rows.

## D040 - Demo A/B data is explicit and deterministic

Fresh databases have no evaluation data, so the Evaluations page exposes an admin-only "Seed demo
A/B data" action backed by `POST /admin/v1/evals/demo-seed`. It writes 40 deterministic requests
for experiment `homepage` (20 `mock-small`, 20 `mock-large`) plus payloads, judge scores,
feedback and a completed run, and is idempotent per tenant. This avoids silently mixing synthetic
rows into normal seeding and keeps the numbers explainable: the mock judge scores `mock-large`
higher than `mock-small`.

## D041 - Evaluation configuration is ordinary appsettings

`PayloadLogging`, `Evaluation` and `Redaction` are bound from configuration and reported by
`GET /admin/v1/runtime`; no new config store was invented. Defaults are logging enabled, 30-day
retention, 5% automatic judge sampling, a 60-second worker interval and a 25-request batch. The
dashboard's Settings page shows the effective values and rubric version, and custom redaction
patterns are a simple name/regex list.

## D042 - Exports reuse the dashboard query path and only emit redacted payloads

`GET /admin/v1/export/usage` and `GET /admin/v1/export/requests` accept the same filters as the
dashboard endpoints and call the same `AdminQueryService`, so exported totals reconcile by
construction. Exports default to CSV (UTF-8 with BOM so Excel does not mangle redacted text) and
also support `format=json`. Request exports are capped at 10,000 rows, include the `internal`
flag so totals still reconcile, and include only `promptRedacted` / `responseRedacted` from
`RequestPayloads`. Raw prompt and response text is never exported. Text cells that begin with a
spreadsheet formula character (`=`, `+`, `-`, `@`) get a leading apostrophe in CSV so Excel cannot
evaluate attacker-controlled metadata; JSON keeps the original value. `view=timeseries` exports
the chart buckets instead of the summary row.

## D043 - OpenAPI is served by the built-in ASP.NET Core document and rendered with Scalar

`Microsoft.AspNetCore.OpenApi` publishes the document at `/openapi.json`, and `Scalar.AspNetCore`
renders an interactive reference at `/docs` with a bearer-token input. Both pages are public like
`/healthz`; the existing middleware still enforces keys on `/v1` and `/admin/v1`, so the docs can
describe admin APIs without exposing data. The document adds a bearer security scheme and groups
the existing minimal-API endpoints; no separate hand-maintained schema is kept.

## D044 - Semantic reuse is scoped by an exact hash and only the last user turn may vary

The exact cache stays the first lookup. A semantic candidate must first pass the existing exact
eligibility rules plus `SemanticEligibility`: at most `SemanticMaxTurns` messages, at least one
non-empty user turn, no tools when `SemanticExcludeTools` is set, no response format when
`SemanticExcludeResponseFormat` is set, and no cache bypass directive. The semantic scope is a
SHA-256 hash over the resolved deployment, the tool definitions, `tool_choice`, `response_format`
and every message except the last user turn; that includes system, developer, earlier user and
assistant history. Only the last user turn is embedded and compared. The tenant id, scope hash and
a numeric/ID signature are stored as hard filters in the index, so a different tenant, system
prompt, conversation history or route can never match even when the text is identical. The
numeric guard extracts numbers, dates, order ids and similar identifiers from the candidate and
request text and refuses reuse when the signatures differ, which catches high-similarity prompts
such as "cancel order 100" versus "cancel order 200".

## D045 - The deterministic embedder is a lexicon model, not a learned semantic model

`DeterministicEmbedder` is the default embedder for development, tests and offline tuning. It
lower-cases text, removes stop words, collapses a hand-maintained vocabulary into concepts,
normalizes a few phrase patterns, and feature-hashes unigrams plus bigrams into a fixed-size
vector with signed FNV-1a hashing. It is deterministic and dependency-free, which makes tests
repeatable, but it only understands paraphrases that share vocabulary or known concepts. The
tuning report labels every number as mock-only, and `EmbeddingOptions.Provider` selects
`OpenAICompat` (`OpenAiEmbedder`) for production, where the provider's embedding model replaces
it without changing the index or eligibility code.

## D046 - The semantic index is in-memory by default and Redis Stack is an opt-in fallback

`ISemanticIndex` has two implementations. `MemorySemanticIndex` is the default: a bounded,
TTL-aware list scanned by cosine similarity, safe for a single process and adequate for
development and tests. `RedisSemanticIndex` creates a Redis Stack HNSW index and stores one hash
per entry with tenant, scope, numeric signature and vector fields; it is selected only when
`Redis:Enabled` points at a Redis Stack instance. Vector operations are bounded by
`SemanticTimeoutMs`, and any index error (connection, schema, timeout) fails open: the request
proceeds to the provider, exact caching still works, and the index cools down briefly instead of
retrying on every call. A cache failure never fails the user request.

## D047 - Similarity is persisted and exposed on the response

A semantic hit returns the exact cache entry with status `HIT-SEMANTIC`, adds
`x-tg-similarity` with the cosine score rounded to four decimals, zero cost and the saved token
count. `RequestRecord.Similarity` and `CachedPromptTokens` persist the same data so the dashboard,
exports and benchmarks can audit why a response was reused. Providers that report
`prompt_tokens_details.cached_tokens` have that count copied into usage and priced at
`CachedInPer1MUsd`, falling back to the normal input price when a deployment does not define the
cached rate; the mock provider exposes `Providers:Mock:CachedPromptTokens` to exercise the path.

## D048 - Trimming runs before routing and every policy has a toggle

`PromptTrimmer` runs before routing, budget reservation, exact lookup and semantic lookup, so the
reduced prompt is what gets cached and billed. Policies are ordered: system-prompt stabilization
(move system/developer messages to the front and normalize whitespace), dedupe of repeated
non-system blocks, history window (keep system messages plus the newest
`HistoryWindowMessages` non-system messages), then the per-route `max_tokens` cap. Each policy has
its own `Trimming:*Enabled` flag, and `Trimming:Enabled=false` forwards the request unchanged.
History and dedupe are skipped when the request defines tools, because dropping turns can break
tool-call pairing. `docs/benchmark/trimming-eval.md` records the measured token reduction and
structural retention for each policy; that retention is a necessary but not sufficient proxy, and
the P9 harness owns the answer-quality comparison.

## D049 - The threshold tuner is offline, reproducible and reports honestly

`src/TokenGate.Benchmark` gains a `tune` action (also `trim` and `all`) driven by
`scripts/semantic-tune.ps1`. It reads `docs/benchmark/semantic-pairs.json` (240 labeled pairs:
120 same-answer and 120 different-answer across 12 support categories), scores every pair with
the deterministic embedder, sweeps thresholds from 0.50 to 0.99, and writes
`docs/benchmark/semantic-tuning.md`/`.csv` plus the trimming report. The chosen point maximizes
F1 subject to false reuse of at most 5%, falling back to the lowest false-reuse point when no
point qualifies. The tool reads the configured `Cache:SemanticThreshold` from `appsettings.json`
and compares the configured and chosen points in the report. The current generated run chooses
0.93 (precision 100%, recall 34.17%, false reuse 0%); the low recall is the honest cost of a
lexicon embedder and is documented rather than tuned away. README and docs quote only these
generated figures.
## D050 - n, vision and generation parameters are explicit compatibility surfaces

`n` accepts `1..8`. Values outside that range return `400 invalid_parameter` with `param=n`; the
mock provider returns one choice per `n`, and any request with `n > 1` bypasses both the exact and
semantic caches because the cache contract is one stored completion per key. Multi-part message
content is passed through unchanged, but any non-text part (`image_url`, future audio/file parts)
makes the request cache-ineligible, so vision answers are never replayed from a text cache. The
historian `CacheEligibility` rule is the single place that decides this. `stop`, `logprobs` and
`top_logprobs` are explicit request fields rather than extension data so trimming preserves them;
the mock honours `stop` and emits deterministic logprobs for both streaming and non-streaming
requests.

## D051 - Tool calls are first-class and the mock produces deterministic calls

The mock returns `tool_calls` with `finish_reason: tool_calls` whenever tools are present and
`tool_choice` is not `none`; `tool_choice: required` with several tools returns two parallel calls.
This lets contract tests and agents exercise the shape without a real model. The API, cache,
streaming replay and payload logging all preserve `tool_calls` and tool-call deltas. Tool-call
messages are storable under the existing `tool_calls` finish reason, while the semantic cache
continues to exclude tool requests by default (`SemanticExcludeTools`).

## D052 - Embeddings reuse the configured embedder and return an OpenAI envelope

`POST /v1/embeddings` accepts a string or an array of up to 64 strings, rejects token arrays with
`400 unsupported_parameter`, and returns `object: list` with per-index vectors and token usage.
The endpoint uses the same `IEmbedder` selected for the semantic cache, so the deterministic mock
and an OpenAI-compatible embedding provider share one code path. A requested `dimensions` value
truncates or zero-pads and renormalizes the configured vector, matching the OpenAI convenience
behaviour without pretending the model is different.

## D053 - Compatibility claims are limited to what the repository tests

The README compatibility matrix lists only behaviour covered by `CompatibilityTests` or
`ProviderCompatibilityTests`, plus the two sample clients that were actually executed against the
mock (OpenAI .NET 2.15.0 and OpenAI Python 3.67.0). Azure deployment paths and `api-version`
overrides are verified with a capturing HTTP handler, not a live Azure account. Provider-specific
extensions outside the matrix are not claimed; unsupported gateway shapes fail with an
OpenAI-format error rather than being ignored.
## D054 - The mock benchmark measures mechanics, not model quality

P9 replays the real pipeline classes (routing engine, prompt trimmer, exact and semantic cache
facades, pricing math) over seeded synthetic workloads with a deterministic simulated provider.
Cost, hit rate, trimming and cache-correctness results are therefore real measurements of gateway
mechanics, but they are not model-quality or production-bill claims. The report labels the run as
mock everywhere, records the price table it used, and states that provider latency is excluded
from the latency columns.

## D055 - Answer labels define false reuse, and equal prompts must have equal labels

Every benchmark request carries an `AnswerKey` embedded in the simulated response. A semantic hit
whose key differs from the current request is false reuse. W1 paraphrases of one intent share a
label because reuse there is correct; W2 and the W3 reasoning slice use unique labels so any reuse
is false. Identical prompts must always carry the same label, which a generator test enforces:
otherwise an exact cache hit would look like a quality failure when the workload is mislabeled.

## D056 - The real run is a capped probe and was not executed here

`./scripts/bench.ps1 -Mode real` replays a small subset against a running gateway and writes
`docs/benchmark/real-run.csv`. A `SpendCap` checks the worst-case request cost before sending, so
the configured cap cannot be exceeded even if the provider uses more tokens than expected. No real
run is recorded because this environment has no provider credentials; the report says so instead
of reusing mock numbers as real ones.

## D057 - README benchmark figures are copied from the generated report

The README table is taken from the latest `docs/benchmark/REPORT.md` and its aggregate CSV. The
generator owns the numbers; README wording only selects which measured rows to show. If a workload
or price changes, the report and README must be regenerated together. Benchmark files are
committed so the figures are auditable.
## D058 - Limits are applied by middleware, not only by Kestrel

Request size, timeout and rate-limit decisions are enforced in middleware that reads
`IOptions<LimitOptions>` / `IOptions<RateLimitOptions>` at request time. Kestrel still receives
the body ceiling at startup, but the middleware is what produces the OpenAI-format `413` and
`504` and what lets tests override the limits. The per-key limiter is a process-local token
bucket; with multiple replicas the effective limit scales with the replica count until a shared
limiter is added.

## D059 - Provider endpoints are allowlisted at startup and on admin updates

`Providers:AllowedHosts` is checked for the configured OpenAI-compatible, Azure OpenAI and
embedding endpoints at startup and for every deployment in an admin routing update. A loopback
HTTP endpoint is allowed for development; everything else must be HTTPS. An empty allowlist is
treated as "unrestricted" for backward compatibility, but the shipped configuration always sets
one.

## D060 - The load test is a loopback overhead check, not a capacity claim

`scripts/loadtest.ps1` publishes the API, disables rate limiting, uses the mock provider at 0 ms
and drives a closed-loop HTTP workload. It records throughput, percentiles and a sampled working
set in `docs/benchmark/load-test.md`. The committed run is useful for detecting pipeline
regressions on one machine; it is not a production capacity or provider-latency measurement.

## D061 - Azure is a demo topology with explicit caveats

The Bicep template provisions Container Apps, Azure SQL, Basic Redis, Key Vault, Log Analytics
and Application Insights. It uses public ingress, the Azure-services SQL firewall rule and
deployment-parameter secrets because a private production topology is out of scope for this
release. These choices are documented; the template is validated with `bicep build`, and the
deploy script supports a credential-free dry run. Basic Redis has no RediSearch module, so the
semantic cache falls back to the per-replica in-memory index.

## D062 - Telemetry is opt-in through the standard connection string

The API registers Azure Monitor OpenTelemetry only when
`APPLICATIONINSIGHTS_CONNECTION_STRING` is set. Tests and local runs stay offline and do not need
an exporter. The Bicep template supplies the connection string from Key Vault.
## D063 - Routing updates propagate through database version polling

Admin routing updates are written to `ConfigVersions` before they are applied. Every replica
polls the newest version (`Cluster:ConfigSyncSeconds`, default 5 s) and applies it, instead of
using Redis pub/sub. Polling works with SQLite and SQL Server, needs no extra infrastructure, and
degrades safely: a failed poll keeps the last good configuration. The cost is up to one poll
interval of cross-replica disagreement, which is recorded in `docs/LIMITATIONS.md`.

## D064 - Metering inserts are idempotent per request ULID

The request row primary key is the request ULID, which makes the insert naturally idempotent. If
a batch fails with a duplicate-key shape (SQLite unique constraint, SQL Server duplicate key, or
EF's duplicate-tracking error), the writer retries the rows individually and keeps the rest of
the batch. A genuine database outage still drops the batch without attempting one connection per
row, so an outage cannot stall the writer for minutes. Duplicate rows inside one batch are
collapsed by ULID before the insert.

## D065 - The Helm chart targets a single-node demo by default

The chart defaults to SQLite on a ReadWriteOnce volume plus a bundled plain Redis, because that
is the smallest self-contained topology that demonstrates cross-replica cache hits and routing
propagation. On a single-node kind cluster both replicas can mount the volume. On a multi-node
cluster the second pod cannot mount it, so the chart README requires SQL Server there. The
bundled Redis has no RediSearch, so the chart disables the semantic cache by default rather than
silently giving each replica its own index.

## D066 - The kind smoke test is documented, not claimed as executed

`deploy/kind/smoke.ps1` builds the images, installs the chart with 2 replicas and checks health,
a shared exact-cache hit and routing-version convergence on both pods. It could not run in the
development environment because no Docker daemon was available. CI validates the chart with
`helm lint` and `helm template`; the runtime smoke test remains a documented acceptance step and
is listed in `docs/LIMITATIONS.md`.
## D067 - SQL Server has a separate migration assembly

EF Core resolves column types when a migration is generated, so a SQLite migration cannot simply
be applied to SQL Server. `src/TokenGate.Persistence.SqlServer` holds the SQL Server design-time
factory, initial migration and model snapshot; the API selects it from `Database:Provider`.
`MigrationTests` asserts the selection and the generated SQL types. The cost is two snapshots to
keep in sync; the benefit is a migration that applies cleanly on both providers instead of a
hand-edited script.

## D068 - Backup and restore are API CLI modes

`--backup` and `--restore` run inside the API host, using `VACUUM INTO` for SQLite and
`BACKUP DATABASE ... WITH COPY_ONLY, CHECKSUM` for SQL Server. This avoids requiring `sqlite3` or
`sqlcmd` in the runtime image and keeps provider-specific safety checks in one place. Restores are
verified before the live database is replaced (`RESTORE HEADERONLY` for SQL Server, an open-and-read
check for SQLite) and require `--yes`. Managed Azure SQL does not permit `BACKUP DATABASE`; the
documented Azure path is point-in-time restore.

## D069 - The migration Job is opt-in and SQL Server only

The Helm chart keeps `database.autoMigrate=true` for the single-node SQLite demo: the API applies
the schema at startup and the data is on the pod's volume. The pre-install/pre-upgrade Job exists
for SQL Server and requires `api.existingSecret`, because Helm hooks run before chart-created
Secrets and ConfigMaps exist. The template fails fast when `migrations.enabled` is used with
SQLite, since the Job does not mount the SQLite volume and would migrate an empty database.

## D070 - Config bundles are additive and exclude secrets

`GET /admin/v1/config/export` and `POST /admin/v1/config/import` move routing, pricing and budget
scopes, not the database. The bundle excludes gateway keys, key hashes, provider credentials and
the user-hash secret. Import is idempotent and never deletes: routing applies only when it differs
from the newest persisted version, prices insert only when no identical effective-dated row
exists, budgets insert only for a new scope. `dryRun=true` reports the planned changes. A bundle is
not a backup; the database backup remains the full restore path.

## D071 - SLOs are operating targets and alerts are log-query rules

`docs/SLO.md` defines availability, latency, metering durability and readiness objectives with a
30-day error budget. The Bicep template creates four workspace-based scheduled-query alerts and
an action group over `AppRequests`, `AppTraces` and `ContainerAppSystemLogs_CL`. No production
traffic was observed, so these are targets and thresholds, not measured results. The live
dashboard uses the sanitized `/admin/v1/system/health` payload; the Azure panels use the same
definitions.

## D072 - The P10c runbook was rehearsed locally, not in production

`scripts/verify-operations.ps1` and `scripts/verify-sqlserver.ps1` execute the full SQLite and
SQL Server paths (migrate, seed, config export/import, backup, key rotation, restore, usage check).
The run and its timings are recorded in `docs/operations/2026-12-14-p10c-rehearsal.md`. Azure,
Docker/kind, live Redis and a real provider remain unverified and are listed in
`docs/LIMITATIONS.md`; the rehearsal is not a capacity or SLO claim.

## D073 - Release tags are SemVer; milestone tags are internal

Only `v<major>.<minor>.<patch>` tags are releases. They trigger image publication, a GitHub
Release and the Pages deploy. The `p*-done` tags are build milestones used during development
and do not publish artifacts. `docs/RELEASING.md` defines the version contract: API paths and
documented fields, configuration keys, additive database migrations and deployment values.
Deprecations get one minor release of notice before removal.

## D074 - Release images are multi-arch with SBOM and provenance

`.github/workflows/release.yml` builds `linux/amd64` and `linux/arm64` images with Buildx and
pushes them to GHCR as `ghcr.io/<owner>/tokengate-api` and `tokengate-ui`. Each build sets
`provenance: mode=max` and `sbom: true`; the digest is recorded in the GitHub Release. The
version is passed as a build arg to `dotnet publish`, so the assembly informational version,
`/healthz` and the dashboard footer agree. `latest` is published only for stable tags, not
pre-releases.

## D075 - The documentation site is MkDocs Material on GitHub Pages

`mkdocs.yml` builds the `docs/` tree with navigation, search and link rewriting, which plain
Jekyll does not do for `.md` links. `.github/workflows/docs.yml` builds with `--strict` on pushes
to `main`/`development` and on `v*` tags, then deploys through the Pages Actions artifact. The
workflow validates every pull request through the CI `docs` job. The repository's Pages site is
configured with build type `workflow`, so the same job publishes it without a `gh-pages` branch.
Its `github-pages` environment allows the `development` branch and a `v*` tag pattern; without
the tag policy a release tag builds the site but the deploy is rejected by environment
protection. Internal `docs/plan/` and raw benchmark CSVs are excluded from the site.

## D076 - The release tag is the version source of truth

The pipeline passes the tag's version to the image build and to `dotnet publish`; the
`Directory.Build.props` value is a local-build fallback. The dashboard does not embed a second
version: the shell reads the public `/healthz` response and renders its `version` in the footer,
so a stale image or a mixed rollout is visible. `/admin/v1/system/health` exposes the same value
for operators.

## D077 - The final v1.0.0 tag points at the P10d commit

`v1.0.0` was created during P10 as a milestone marker before the release workflow existed, so it
published no images, release notes or site. For the first real release the tag was re-pointed to
the P10d commit and pushed. That run failed in the release gate (a test that polled exports before
the payload writer landed, and a Trivy action ref that does not exist) before producing any image
or GitHub Release. Because no release object existed, the tag was re-pointed once more to the fix
commit; no artifact predates either rewrite. Once the release completes, tags are immutable.
`CHANGELOG.md` records 1.0.0 as the first stable release; from 1.0.1 onward tags cannot be
rewritten.

## D078 - The GitHub repository slug stays `code-amalps/Triagent`

The product is TokenGate but the existing remote and Pages site live at the `Triagent` repository
slug. Renaming the repository would break existing clones and URLs, so public links, the MkDocs
`site_url` and the Helm chart metadata point at `https://github.com/code-amalps/Triagent` and
`https://code-amalps.github.io/Triagent/`. Container package names remain `tokengate-api` and
`tokengate-ui` because GHCR package names are independent of the repository name.

## D079 - Release gating runs on the default branch and pins action refs

CI runs on pushes to `development` (the default branch) as well as `main` and the `v*`/`p*-done`
tags, so the release suite is exercised before a tag is moved. Failed test cases are parsed from
TRX files into GitHub error annotations because workflow logs require authentication. Third-party
actions are pinned to refs that exist and are immutable: Trivy is `v0.36.0` at `ed142fd`. An
unresolvable ref fails at "Set up job" with no container work and is a workflow bug, not a scan
result. The scanner gate is only meaningful once the ref resolves.

## D080 - Runtime images are patched and use the built-in non-root user

The API runtime uses the .NET 10 image's built-in `app` user (UID 1654) instead of creating one
with `adduser`, which is not present in the Ubuntu-based image. Both runtime stages apply package
updates at build time: `apt-get upgrade` for the API, and `apk upgrade` as root before returning
to UID 101 for the dashboard. The dashboard tracks the maintained
`nginx/nginx-unprivileged:1.30-alpine` image rather than the older `nginxinc` repository. CI
scans both images with Trivy and fails on fixed HIGH/CRITICAL findings, so a floating base tag
cannot silently ship a package the scanner already knows how to fix.

## D081 - Link checking is local, offline by default and online for repository URLs

`scripts/ci/check-links.ps1` is a PowerShell checker wired into the CI docs job with `-Online`.
It scans tracked Markdown/code files, rejects the old TokenGate repository slug except where
`tokengate-api`/`tokengate-ui` image names are followed by a package suffix, verifies
relative Markdown links and images resolve to real files, fails on unresolved README placeholder
markers, checks
repository blob links against local files, and with `-Online` verifies repository-owned GitHub
and Pages URLs over HTTP. It excludes `docs/plan`, generated artifacts and raw benchmark CSVs.
Assumption: link checking needs no network for local paths so contributors can run it offline.

## D082 - Real embeddings support OpenAI-compatible and Azure OpenAI endpoints, fail at startup on unknown providers

`Embeddings:Provider` accepts `Mock` (default), `OpenAICompat`/`OpenAI` and `AzureOpenAI`/`Azure`;
any other value throws at startup instead of silently falling back to mock. `OpenAiEmbedder`
uses bearer auth against `/embeddings` for OpenAI-compatible endpoints and the Azure deployment
URL with `api-key` and `api-version` for Azure. `Embeddings:Endpoint` was added to the SSRF
allowlist check alongside `BaseUrl`. Semantic cache failures remain fail-open through the facade.
The tuner uses the same embedder and writes mock output to `semantic-tuning.md`/`.csv` and real
output to `semantic-tuning-real.md`/`.csv` so a real sweep never overwrites committed mock
evidence.

## D083 - Real benchmark and real sweep are gated and projections precede spend

`scripts/bench.ps1 -Mode real` requires `BENCH_SPEND_CAP_USD` plus the `TOKENGATE_BENCH_*` base
URL, key, premium model, auto model and a judge model (distinct from premium/auto). It always runs
a worst-case cost projection using resolved pricing (deployment, alias or policy) and sends
requests only with `-Confirm`/`--execute`. It records judge scores, a 50-item spot-check sheet with
`-Mode spot-check` agreement analysis, and supports `-Resume` from `real-run.csv`. Assumption: no
provider credentials exist in this environment, so only the gated dry run and unit tests are
executed; any real run must be done by the user with the documented environment variables and
cap. Real report numbers remain absent until such a run exists.

## D084 - Local verification is explicit about PASS, SKIP and FAIL

`scripts/verify-local.ps1` runs build, tests, format, link check, strict docs build, dashboard
tests/build, Docker image build/run smoke, Redis Stack HNSW live test and kind 2-replica smoke.
Missing prerequisites (Docker daemon, npm/node_modules, kind, helm, kubectl, mkdocs) produce an
explicit SKIP reason; failing checks exit 1. Docker and kind checks are never simulated. Observed
results are recorded in `docs/operations/2026-12-17-verification.md`.

## D085 - Redis Stack HNSW live coverage uses opt-in Testcontainers

`tests/TokenGate.Cache.Tests/RedisSemanticIndexLiveTests.cs` starts
`redis/redis-stack-server:7.4.0-v8` through Testcontainers and performs an add/search/tenant+scope
isolation/purge round trip. It returns early unless `TOKENGATE_REDIS_STACK_TEST=1` so normal
offline test runs stay fast and do not require Docker; `verify-local.ps1` sets the variable only
when Docker is available. The live test was not executed on this machine because the Docker
daemon is unavailable, and that skip is recorded rather than reported as a pass.

## D086 - Evidence close-out docs and repo slug

`docs/CLAIMS.md` is the single register of public claims with evidence links, status (including
explicit `Mock-only` and `Dry-run only`) and allowed wording. `docs/PUBLICATION.md` holds the GIF
and screenshot checklist, CV bullets and LinkedIn draft tied to those claims. Mock benchmark and
semantic-tuning statements always say "deterministic mock harness, simulated provider"; no real
benchmark numbers are fabricated while credentials are absent. All repository links use the
actual slug `code-amalps/Triagent` per D078.

## D087 - Overhead regression bound widened after environment measurement

The P1 streaming TTFB probe uses a wall-clock p95 assertion in a shared test host. On the P12
verification machine unrelated indexing/sync processes kept p50 at 5.8-6.8 ms and p95 at
14.7-16.7 ms even when the test ran alone, while the gateway request path was unchanged from the
2026-12-05 run (p50 1.02 ms, p95 3.45 ms). Failing on machine noise would make CI flaky, so the
test method was renamed and its regression bound widened to p95 < 25 ms; the historical numbers
stay in `docs/benchmark/p1-overhead.md` annotated with the change. This is a timing-guard change,
not a benchmark result, and no committed benchmark figures were altered.

## D088 - Docker/Redis/kind verification is delegated to a dispatch and weekly CI workflow

`.github/workflows/verify-docker.yml` is manually dispatchable and runs weekly on Mondays. Its
three jobs run the Compose smoke (seed, 50 requests, assert dashboard totals and Redis cache
provider), the opt-in Redis Stack HNSW Testcontainers live test with
`TOKENGATE_REDIS_STACK_TEST=1`, and the kind 2-replica smoke with `kind` and `helm`, uploading logs
and markdown results as artifacts. `scripts/ci/compose-smoke.ps1` drives the compose stack and
writes the observed totals. `deploy/docker-compose.yml` now sets `Redis__Enabled=true` and
`Cache__Provider=Redis` so the smoke actually exercises the Redis cache instead of silently using
memory. Assumption: `gh` and the Docker daemon are unavailable in this environment, so the
workflow is committed and YAML/parser checked but not executed; no CI pass is claimed.

## D089 - Azure what-if workflow is read-only and gated on repository secrets

`.github/workflows/azure-whatif.yml` is manually triggered. It checks `AZURE_CREDENTIALS` and
`AZURE_SUBSCRIPTION_ID` secrets via step env vars; without both it prints a skipped message and
exits successfully without calling Azure. With both it runs `az bicep build` and
`az deployment group what-if` against an existing resource group only (no group creation, no
deployment). Assumption: no `gh`/Azure credentials exist here, so the workflow was not run and
`docs/LIMITATIONS.md` continues to say template-validated only.

## D090 - Engram joint-benchmark scaffold uses key default apps plus task/attempt request tags

P11 scaffolding keeps Engram standalone and offline. A task set JSON validates 10-20 tasks on one
repo/commit with categories `bug-fix`, `feature`, `refactor`, `explain-code`. The protocol assigns
condition attribution through gateway key default apps `engram-E0`/`engram-E1` and task/attempt
attribution through `x-tg-tags: engram,task=<id>,attempt=<n>` (attempt defaults to 1). Outcomes
are recorded separately in CSV (`taskId,condition,attempt,success,wallTimeSeconds,notes`).
`EngramBenchmark` joins outcomes to `/admin/v1/export/requests` rows and reports per-task and
paired reductions in billed prompt tokens and cost, plus percentile bootstrap 95% CIs (5000
resamples, fixed seed). The mock smoke test shortens E1 prompts only to exercise attribution and
reporting; its report is explicitly marked mock/scaffold and cannot fill the claim template. No
real agent or Engram run was performed; real execution remains a human step in
`bench/engram/README.md`.

## D091 - Real-provider calls remain blocked and no spend cap was changed

The autopilot approval rule requires `TOKENGATE_AUTOPILOT_APPROVE_REAL=1`, a spend cap in
`BENCH_SPEND_CAP_USD`, and provider/embedding environment variables, with a worst-case dry-run
projection under the cap. None of those variables were set in P13. `./scripts/bench.ps1 -Mode
real` refused with the missing-variable list (exit 1), and a fake-env dry run with cap $0.50
printed the $0.004514 projection and exited 0 without sending requests. No real benchmark or
embedding sweep was run, no cap was changed, and all real-run commands are recorded for the user.

## D092 - P13 publication audit leaves screenshots/GIF as human capture steps

No browser/dashboard session was available for fresh captures, so existing committed screenshots
remain untouched and `docs/img/demo.gif` stays unrecorded. `docs/PUBLICATION.md` now contains the
full demo script, exact seed/dashboard/GIF commands, CV bullets mapped to `docs/CLAIMS.md` rows
(only verified or clearly mock-only claims filled separately from human placeholders), and the
LinkedIn draft marked not posted. P13 is an internal `p13-done` marker, not a release tag.

## D093 - P14 external verification prerequisites were all unavailable or absent

P14 preflight (2026-12-18) checked tools and environment-variable names without reading or printing
secret values. `gh`, `kind`, `helm`, `az`, `ffmpeg` and Playwright were absent; the Docker client
was present but the daemon was unavailable; and `TOKENGATE_AUTOPILOT_APPROVE_REAL`,
`BENCH_SPEND_CAP_USD`, all `TOKENGATE_BENCH_*`, all `TOKENGATE_EMBEDDINGS_*` and
`AZURE_CREDENTIALS`/`AZURE_SUBSCRIPTION_ID` were absent. Under the hard rules, CI status checks,
`verify-docker` dispatch, the real embedding sweep, the real benchmark, the demo GIF and Azure
what-if were marked BLOCKED with exact human commands in
`docs/operations/2026-12-18-p14-preflight.md`; steps were not stopped, and the local documentation
audit and gate continued. The real Engram benchmark was intentionally left as a HUMAN step.

## D094 - P14 spend ledger records zero spend and no cap value

`docs/operations/spend-ledger.json` was added with `entries: []`, `totalRealProviderSpendUsd: 0`
and `capStatus: "absent"` because `BENCH_SPEND_CAP_USD` was not set. No cap was changed or invented.
Both real-provider entry points were exercised only as safe refusal checks: `./scripts/bench.ps1
-Mode real -MaxCost 0.50 -PerWorkload 25` exited 1 listing missing variables before any request,
and `./scripts/semantic-tune.ps1 -Provider OpenAICompat` exited 1 (tool exit 2) with the missing
`TOKENGATE_EMBEDDINGS_API_KEY` error before any request and wrote no `semantic-tuning-real.*`
files. No fake environment variables were set in P14 and no projection was produced because the
cap variable was absent.

## D095 - P14 docs audit preserves mock-only labels and adds no real-result tables

Because steps 3 and 4 produced no recorded real results, README, `docs/CLAIMS.md`,
`docs/LIMITATIONS.md` and `docs/PUBLICATION.md` were updated only to record the P14 blockers, the
zero-spend ledger, and the continued unverified status of CI workflows, Docker/Redis/kind, Azure
what-if, real benchmark/embedding runs and the demo GIF. The deterministic mock-harness label was
kept on every benchmark number, no real-result table was added, and the 50-item spot-check remains
a HUMAN step after a real run. P14 is an internal `p14-done` marker, not a release tag.
