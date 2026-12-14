# Roadmap

This is a direction, not a promise. Items move when there is a verified implementation, tests and
documentation. The phase history is in [README.md](README.md#progress).

## 1.0 — current

Shipped: OpenAI-compatible gateway, exact and semantic caching, routing/fallback/experiments,
pricing and attribution, budgets, payload logging and redaction, evaluation, Angular dashboard,
Docker/Compose/Helm/Azure deployment, benchmark harness, multi-replica support, operations
runbook, SLOs and release automation.

See [CHANGELOG.md](CHANGELOG.md) for the release contents.

## 1.1 — reliability and enterprise fit (candidate)

- **Shared rate limiting** — Redis-backed or an external limiter so the limit is global instead
  of per replica. The current limitation is documented in `docs/LIMITATIONS.md`.
- **Verified Redis Stack HNSW** — run the semantic cache against a live Redis Stack module and
  record cross-replica reuse, not only the in-memory fallback.
- **OIDC / Entra ID** — replace bootstrap keys for human operators with SSO and group-to-role
  mapping. Gateway keys remain for machine callers.
- **GenAI OpenTelemetry spans** — model, token and cost attributes following the OpenTelemetry
  GenAI semantic conventions, in addition to the current request/dependency telemetry.
- **Stronger budget reconciliation** — a scheduled job that reconciles Redis counters against
  request rows and reports drift.
- **Kubernetes acceptance** — execute the kind smoke test and a multi-node SQL Server run in CI.

## 1.2 — operations at scale (candidate)

- Multi-region routing and disaster-recovery guidance (currently explicitly out of scope).
- Partitioned/archived request rows and a documented retention job for large installations.
- Per-provider circuit and quota dashboards with automatic routing suggestions.
- Pluggable embedding providers for the semantic cache.

## Later / exploratory

- An MCP or agent-facing surface on top of the same attribution and budget core.
- A hosted demo with a real provider and a published, reproducible benchmark report.
- Native .NET Aspire orchestration for local development.

## Non-goals

- Replacing every OpenAI endpoint (audio, images, files, batches, assistants).
- Training or hosting models.
- A general-purpose API gateway or WAF.
- Billing-grade invoicing; costs remain an attribution aid.

## How to influence it

Open an issue with the use case, constraints and how you would verify the result. Security
reports follow [SECURITY.md](SECURITY.md). Contributions follow
[CONTRIBUTING.md](CONTRIBUTING.md).
