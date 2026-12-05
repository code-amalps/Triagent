# 08 - Testing and CI

## Test pyramid
- **Unit (fast, many)**: key canonicalization, pricing math, routing rules, budget math, redaction, trimming, statistics helpers.
- **Component**: cache stores against Testcontainers Redis; EF repositories against SQLite (and SQL Server in a CI job on schedule).
- **Integration**: `WebApplicationFactory` with Mock provider; full pipeline including streaming, cache, routing, budgets.
- **Contract**: recorded OpenAI-format JSON fixtures; OpenAI official SDK sample as a test (base URL swapped).
- **E2E smoke**: docker compose up, seed, run 50 requests, assert dashboard API numbers.
- **Resilience**: Mock error injection (429/500/timeout), Redis kill, DB kill.
- **Property tests** (FsCheck): cache key stability, cost non-negative and additive.
- **Load**: k6 or NBomber in P10; results documented, not gated.
- **Angular**: component tests for data mapping and filters; one Playwright flow (optional).

## Coverage and quality gates
- Core and Cache projects: 80%+ line coverage (Coverlet), reported in CI
- Analyzers on, warnings as errors, `dotnet format --verify-no-changes`
- Angular: lint and tests required
- Dependency review and `dotnet list package --vulnerable` in CI

## GitHub Actions (outline)
```
on: [push, pull_request]
jobs:
  build-test-dotnet:   matrix os [ubuntu-latest, windows-latest]; restore, build, test with coverage
  web:                 node LTS; npm ci, lint, test, build
  integration:         ubuntu-latest with redis service; run integration + e2e smoke
  images:              build api and ui images (no push on PR)
  codeql:              scheduled and on PR
  bench-smoke:         Mock-only mini benchmark (100 requests) to catch regressions
```
Release workflow on tag `v*`: build, push images to GHCR, attach benchmark report artifact.

## Definition of done (every task)
- Tests written first or alongside; all green
- No TODOs left without a tracker entry
- Docs or XML comments for any public type
- Conventional commit message
