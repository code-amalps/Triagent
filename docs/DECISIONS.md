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
