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
