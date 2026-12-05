# 03 - Tech Stack and Repository Layout

## Stack

| Concern | Choice | Notes |
|---|---|---|
| Runtime | .NET 10 LTS (8 LTS acceptable) | C#, nullable enabled, warnings as errors |
| API | ASP.NET Core minimal APIs | Custom pipeline, SSE streaming via `HttpCompletionOption.ResponseHeadersRead` |
| HTTP resilience | `Microsoft.Extensions.Http.Resilience` (Polly v8) | Timeout, retry, circuit breaker |
| Cache | Redis (Docker) via `StackExchange.Redis`; `IMemoryCache` fallback | Redis Stack image for vector search in P8 |
| Persistence | EF Core; SQLite (dev/test default), SQL Server or Azure SQL (prod) | Migrations per provider kept in sync |
| Background | `BackgroundService` + `System.Threading.Channels` | Async writer, eval worker, rollups |
| Tokenizer | `Microsoft.ML.Tokenizers` (tiktoken) | Estimates only when provider omits usage |
| Observability | OpenTelemetry + Serilog | OTLP exporter, console in dev |
| Dashboard | Angular (current stable), standalone components, signals | Charts: `ng2-charts` (Chart.js) |
| Tests | xUnit, FluentAssertions, NSubstitute, Testcontainers (Redis), `WebApplicationFactory`; Angular: Jest or Karma; optional Playwright | |
| Containers | Dockerfile (API), Dockerfile (UI via nginx), `docker-compose.yml` | |
| IaC | Bicep (Azure Container Apps, Azure SQL, Redis, App Insights, Key Vault) | P10 |
| CI/CD | GitHub Actions | build, test, lint, image build, benchmark smoke |

## Repository layout

```
TokenGate/
  docs/
    plan/                    <- this pack
    DECISIONS.md
    architecture.md          <- final, diagram-rich version
    benchmark/               <- results, charts, raw CSV
  src/
    TokenGate.Api/           <- minimal API host, endpoints, middleware
    TokenGate.Core/          <- domain: pipeline, routing, caching abstractions, pricing, budgets
    TokenGate.Providers/     <- AzureOpenAI, OpenAICompat, Mock adapters
    TokenGate.Cache/         <- Memory, Redis exact, Redis/InMemory semantic
    TokenGate.Persistence/   <- EF Core DbContext, migrations, repositories
    TokenGate.Workers/       <- writer, eval worker, rollup, alert dispatcher
    TokenGate.Evaluation/    <- judge prompts, scoring, comparison stats
    TokenGate.Benchmark/     <- workload generator + runner (console app)
  tests/
    TokenGate.Core.Tests/
    TokenGate.Api.Tests/     <- integration with WebApplicationFactory
    TokenGate.Providers.Tests/
    TokenGate.Cache.Tests/
    TokenGate.E2E/           <- compose-based smoke
  web/
    tokengate-ui/            <- Angular app
  samples/
    openai-dotnet-client/    <- sample using official SDK with base URL swapped
    python-openai-client/
  deploy/
    docker-compose.yml
    bicep/
  scripts/
    dev-up.ps1  dev-down.ps1  seed.ps1  bench.ps1
  .github/workflows/
  Directory.Build.props      <- nullable, analyzers, TreatWarningsAsErrors
  .editorconfig
  README.md
  LICENSE (MIT)
```

## Conventions
- Core has no dependency on ASP.NET, EF, Redis. Interfaces in Core, implementations elsewhere.
- Key interfaces: `IProvider`, `ICacheStore`, `ISemanticIndex`, `IRouter`, `IPricingService`, `IBudgetService`, `IUsageSink`, `IRedactor`, `IJudge`.
- Options pattern for all config; validate on start (`ValidateOnStart`).
- Never log prompt bodies at Information level; only the redacted copy goes to the DB, and only when logging is enabled for the tenant.
- Conventional Commits; one commit per task, one tag per phase (`p3-done`).
- Public API shapes are contract-tested against recorded OpenAI-format JSON fixtures.

## Local dev quick commands (PowerShell)
```powershell
./scripts/dev-up.ps1        # docker compose: redis (and optional sqlserver), builds, runs api + ui
dotnet test
cd web/tokengate-ui; npm ci; npm test; npm start
./scripts/seed.ps1          # creates demo tenant, keys, pricing, sample traffic via Mock provider
```
