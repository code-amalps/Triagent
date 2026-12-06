# Architecture decisions

Decisions made while building TokenGate. One short entry per decision, ADR style.

## D001 - Keep the working name TokenGate

No final name was supplied, so the plan's default is used. Product name, key prefix (`tg_`)
and header prefix (`x-tg-`) live in `ProductInfo` / `TokenGateHeaders` so a rename is a
small, mechanical change.

## D002 - Target .NET 10 and pin Microsoft.Extensions packages to 10.0.x

The machine has .NET SDK 10.0.401. Packages from the Microsoft.Extensions family are pinned
to 10.0.1 to stay on the same runtime band as ASP.NET Core. Microsoft.AspNetCore.Mvc.Testing
11.x only supports net11.0, so tests use 10.0.1.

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
